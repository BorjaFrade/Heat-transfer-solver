//! HeatSim session ABI. All lengths are SI, with x varying fastest.
//! The client supplies cell-centred material properties and prescribed cells.
#[path = "advanced.rs"]
pub(crate) mod advanced;
#[path = "fem.rs"]
pub mod fem;
#[path = "profile.rs"]
pub mod profile;
#[path = "sparse.rs"]
mod sparse;
use profile::{Drives, Profile};
use rayon::prelude::*;
use serde::Deserialize;
use std::sync::Arc;
const PARALLEL: usize = 32768;
const BLOCK: usize = 2048;

// Indexed collection fixes the addition order across all worker counts.
fn block_sum(n: usize, term: impl Fn(usize) -> f64 + Sync) -> f64 {
    let partial = |b: usize| (b * BLOCK..n.min((b + 1) * BLOCK)).map(&term).sum::<f64>();
    let blocks = 0..n.div_ceil(BLOCK);
    if n < PARALLEL {
        blocks.map(partial).sum()
    } else {
        blocks
            .into_par_iter()
            .map(partial)
            .collect::<Vec<_>>()
            .into_iter()
            .sum()
    }
}
fn update(dst: &mut [f64], op: impl Fn(usize, f64) -> f64 + Sync) {
    let set = |(i, v): (usize, &mut f64)| *v = op(i, *v);
    if dst.len() < PARALLEL {
        dst.iter_mut().enumerate().for_each(set)
    } else {
        dst.par_iter_mut()
            .with_min_len(BLOCK)
            .enumerate()
            .for_each(set)
    }
}
use std::f64::consts::PI;

#[derive(Deserialize)]
struct Input {
    #[serde(default)]
    loads: Option<CellLoads>,
    #[serde(default)]
    surface: Option<SurfaceLoads>,
    dims: [usize; 3],
    dx: f64,
    spacing: Option<[f64; 3]>,
    geometry: String,
    radius: f64,
    // type (0 insulated, 1 prescribed, 2 convection), temperature, h
    edges: Vec<(usize, f64, f64)>,
    #[serde(default)]
    k: Vec<f64>,
    #[serde(default)]
    capacity: Vec<f64>,
    #[serde(default)]
    initial: Vec<f64>,
    #[serde(default)]
    fixed: Vec<bool>,
    dt: f64,
    end: f64,
    order: u8,
    accuracy: f64,
    method: String,
}

#[derive(Deserialize)]
struct CellLoads {
    #[serde(default)]
    regions: Vec<usize>,
    // region, power, total and optional variation in time
    zones: Vec<(usize, f64, bool, Option<Profile>)>,
    ends: [(f64, bool); 2],
}
#[derive(Deserialize, Default)]
struct SurfaceLoads {
    // Cell, outward direction, condition index and projected area ratio.
    faces: Vec<(usize, usize, usize, f64)>,
    // Kind, temperature, film coefficient, inward W/m².
    laws: Vec<(usize, f64, f64, f64)>,
    #[serde(default)]
    generation: Vec<(usize, f64)>,
    #[serde(default)]
    points: Vec<([f64; 3], f64)>,
}
#[derive(Default, Clone)]
struct Cell {
    // See heat-conduction.tex §2. Before scaling, mass is rho*c_p*V,
    // sum is D_P and source is S_P. Each free neighbour contributes G_PN.
    mass: f64,
    sum: f64,
    source: f64,
    neighbors: Vec<(usize, f64)>,
    pinned: bool,
    reference: bool,
}

pub(super) struct Session {
    rows: Vec<Cell>,
    faces: Vec<(usize, usize, f64, f64)>,
    pub(super) t: Vec<f64>,
    work: Vec<f64>,
    rhs: Vec<f64>,
    dt: f64,
    end: f64,
    time: f64,
    rate: f64,
    order: u8,
    accuracy: f64,
    adaptive: bool,
    weights: (f64, f64, f64),
    extrapolated: bool,
    max_dt: f64,
    // Last two accepted increments and step lengths. Rejected trials never
    // change this history, which also makes retries safe after CG failure.
    prev: Vec<f64>,
    older: Vec<f64>,
    h1: f64,
    h2: f64,
    h3: f64,
    third: Vec<f64>,
    interval: f64,
    next_output: f64,
    method: String,
    tolerance: f64,
    iterations: usize,
    cancel: Arc<AtomicBool>,
    extrema: [f64; 2],
    peak_error: f64,
    factor: sparse::Cache,
    cg: Vec<f64>,
    // Loads that change with time. `base` keeps the constant part of the
    // sources and `applied` the powers used by the last accepted step.
    drives: Drives,
    base: Vec<f64>,
    applied: Vec<f64>,
    first_dt: f64,
    pace: f64,
    restart: bool,
}

impl Input {
    // Radial models use complete concentric shells. For a cylinder use
    // one metre of axial length, for a sphere use the full solid angle.
    fn metric(&self, x: usize) -> (f64, [f64; 6]) {
        if let Some([dx, dy, dz]) = self.spacing {
            if self.geometry == "Bar" {
                return (dx * dy * dz, [dy * dz, dy * dz, 0., 0., 0., 0.]);
            }
            let z = if self.geometry == "Plate" {
                0.
            } else {
                dx * dy
            };
            return (dx * dy * dz, [dy * dz, dy * dz, dx * dz, dx * dz, z, z]);
        }
        let d = self.dx;
        let a = self.radius + x as f64 * d;
        let b = a + d;
        match self.geometry.as_str() {
            "Cylinder" => (PI * d * (a + b), [2. * PI * a, 2. * PI * b, 0., 0., 0., 0.]),
            "Sphere" => (
                4. * PI * d * (a * a + a * b + b * b) / 3.,
                [4. * PI * a * a, 4. * PI * b * b, 0., 0., 0., 0.],
            ),
            "Bar" => (d, [1., 1., 0., 0., 0., 0.]),
            "Block" => (d * d * d, [d * d; 6]),
            _ => (d * d, [d, d, d, d, 0., 0.]),
        }
    }

    #[cfg(test)]
    fn build(self) -> Option<Session> {
        self.build_checked(&AtomicBool::new(false))
    }
    fn build_checked(self, cancel: &AtomicBool) -> Option<Session> {
        let [nx, ny, nz] = self.dims;
        let plane = nx.checked_mul(ny)?;
        let n = plane.checked_mul(nz)?;
        if !(1..=1000000).contains(&n)
            || self.edges.len() != 6
            || [
                self.k.len(),
                self.capacity.len(),
                self.fixed.len(),
                self.initial.len(),
            ]
            .iter()
            .any(|&v| v != n)
            || self.dx <= 0.
            || self.dt < 0.
            || self.end < 0.
            || self.order > 3
            || self.accuracy <= 0.
            || !matches!(
                self.method.as_str(),
                "Automatic" | "LU" | "QR" | "Cholesky" | "CG"
            )
        {
            return None;
        }
        let mut generation = vec![0.; n];
        let mut drives = Drives::default();
        if let Some(loads) = &self.loads {
            if loads.regions.len() != n || ny * nz != 1 {
                return None;
            }
            for &(region, power, total, ref profile) in &loads.zones {
                let active =
                    |i: usize| (region == 0 || loads.regions[i] == region) && self.k[i] > 0.;
                let volume: f64 = (0..n)
                    .filter(|&i| active(i))
                    .map(|i| self.metric(i).0)
                    .sum();
                if volume <= 0. {
                    return None;
                }
                if let Some(p) = profile {
                    for i in (0..n).filter(|&i| active(i) && !self.fixed[i]) {
                        let share = self.metric(i).0 / if total { volume } else { 1. };
                        drives.loads.push((i, share, drives.profiles.len()));
                    }
                    drives.profiles.push(p.clone());
                    continue;
                }
                for (i, q) in generation.iter_mut().enumerate() {
                    if active(i) {
                        *q += if total { power / volume } else { power };
                    }
                }
            }
        }
        let mut patches = std::collections::HashMap::new();
        if let Some(surface) = &self.surface {
            for &(i, d, z, f) in &surface.faces {
                if i >= n
                    || self.k[i] <= 0.
                    || d >= 6
                    || z >= surface.laws.len()
                    || !(0. ..=1.).contains(&f)
                    || patches.insert(i * 6 + d, (z, f)).is_some()
                {
                    return None;
                }
            }
            for &(i, q) in &surface.generation {
                if *self.k.get(i)? <= 0. {
                    return None;
                }
                generation[i] += q;
            }
            for &(p, watts) in &surface.points {
                let h = self.dx;
                let x = p.map(|a| a / h - 0.5);
                let mut weights = Vec::new();
                for mask in 0..8 {
                    let mut w = 1.;
                    let mut index = 0;
                    for a in 0..3 {
                        let j = x[a].floor() + ((mask >> a) & 1) as f64;
                        if j < 0. || j >= self.dims[a] as f64 {
                            w = 0.;
                            break;
                        }
                        index += j as usize * [1, nx, plane][a];
                        w *= 1. - (x[a] - j).abs();
                    }
                    if w > 0. && self.k[index] > 0. {
                        weights.push((index, w));
                    }
                }
                let sum: f64 = weights.iter().map(|p| p.1).sum();
                if sum <= 0. {
                    return None;
                }
                for (i, w) in weights {
                    generation[i] += watts * w / (sum * self.metric(i % nx).0);
                }
            }
        }
        let mut rows = vec![Cell::default(); n];
        let mut faces = Vec::new();
        let mut limit = f64::INFINITY;
        for (i, row) in rows.iter_mut().enumerate() {
            if i % 1024 == 0 && cancel.load(Ordering::Relaxed) {
                return None;
            }
            let k = self.k[i];
            row.pinned = self.fixed[i] || k == 0.;
            if k == 0. {
                continue;
            }
            let (volume, area) = self.metric(i % nx);
            row.mass = self.capacity[i] * volume;
            row.source = generation[i] * volume;
            if self.surface.is_some() && row.source != 0. {
                faces.push((usize::MAX, i, 0., row.source));
            }
            if k < 0. || row.mass <= 0. || !row.mass.is_finite() {
                return None;
            }
            for (s, &a) in area.iter().enumerate() {
                if a == 0. {
                    continue;
                }
                // §3: p = i + nx*(j + ny*k). A single-cell direction
                // has two exterior faces, each with its own boundary law.
                let axis = s / 2;
                let stride = [1, nx, plane][axis];
                let pos = i / stride % self.dims[axis];
                let low = s % 2 == 0;
                // Integrate dr/(k A(r)) across each half-shell. Using only
                // the face area here would bias the resistance near the centre.
                let face = self.radius + (pos + usize::from(!low)) as f64 * self.dx;
                let half = |conductivity: f64, inside: bool| {
                    let center = face
                        + if inside {
                            -0.5 * self.dx
                        } else {
                            0.5 * self.dx
                        };
                    match self.geometry.as_str() {
                        "Cylinder" => {
                            (0.5 * self.dx / face.min(center)).ln_1p() / (2. * PI * conductivity)
                        }
                        "Sphere" => 0.5 * self.dx / (4. * PI * conductivity * face * center),
                        _ => 0.5 * self.spacing.map_or(self.dx, |d| d[axis]) / (conductivity * a),
                    }
                };
                if let Some(&(zone, factor)) = patches.get(&(i * 6 + s)) {
                    let boundary = if low {
                        pos == 0
                    } else {
                        pos + 1 == self.dims[axis]
                    };
                    if !boundary && self.k[if low { i - stride } else { i + stride }] > 0. {
                        return None;
                    }
                    let (kind, t, h, q) = self.surface.as_ref()?.laws[zone];
                    // §2: positive into the material. Projection changes film
                    // and flux area only. The half-cell uses the whole face.
                    let area = a * factor;
                    let g = match kind {
                        1 => 1. / half(k, !low),
                        2 if h > 0. && area > 0. => 1. / (half(k, !low) + 1. / (h * area)),
                        0 | 2 => 0.,
                        _ => return None,
                    };
                    if g > 0. {
                        row.reference = true;
                        row.sum += g;
                        row.source += g * t;
                        faces.push((6 + zone, i, g, t));
                    }
                    if q != 0. {
                        row.source += q * area;
                        faces.push((6 + zone, i, 0., q * area));
                    }
                    continue;
                }
                if if low {
                    pos == 0
                } else {
                    pos + 1 == self.dims[axis]
                } {
                    let (kind, v, h) = self.edges[s];
                    // Boundary faces (§2): the distance to the wall is half
                    // a cell. Add the film resistance in series for convection.
                    let g = match kind {
                        1 => 1. / half(k, !low),
                        2 => 1. / (half(k, !low) + 1. / (a * h)),
                        _ => 0.,
                    };
                    if let Some(loads) = &self.loads
                        && s < 2
                        && kind != 1
                    {
                        let (heat, total) = loads.ends[s];
                        let applied = if total { heat } else { heat * a };
                        // A film and a heater share the same exterior surface.
                        let inward = if kind == 2 {
                            applied * g / (a * h)
                        } else {
                            applied
                        };
                        if inward != 0. {
                            row.source += inward;
                            faces.push((s, i, 0., inward));
                        }
                    }
                    if g > 0. {
                        row.reference = true;
                        faces.push((s, i, g, v));
                        row.sum += g;
                        row.source += g * v;
                    }
                } else if !row.pinned {
                    let j = if low { i - stride } else { i + stride };
                    let other = self.k[j];
                    if other == 0. {
                        continue;
                    }
                    let g = 1. / (half(k, !low) + half(other, low));
                    row.sum += g;
                    if self.fixed[j] {
                        row.reference = true;
                        row.source += g * self.initial[j];
                        if self.surface.is_some() {
                            faces.push((usize::MAX - 1, i, g, self.initial[j]));
                        }
                    } else {
                        row.neighbors.push((j, g));
                    }
                }
            }
            if row.pinned {
                if self.surface.is_some() {
                    faces.push((
                        usize::MAX - 1,
                        i,
                        0.,
                        row.sum * self.initial[i] - row.source,
                    ));
                }
                row.sum = 0.;
                row.source = 0.;
            } else if row.sum > 0. {
                limit = limit.min(row.mass / row.sum);
            }
        }
        fem::Integration {
            order: self.order,
            dt: self.dt,
            end: self.end,
            accuracy: self.accuracy,
            method: if self.surface.is_some() && self.method == "Automatic" {
                "CG".into()
            } else {
                self.method
            },
        }
        .start(rows, self.initial, faces, limit, self.dims, drives)
    }
}
impl fem::Integration {
    fn start(
        self,
        mut rows: Vec<Cell>,
        initial: Vec<f64>,
        faces: Vec<(usize, usize, f64, f64)>,
        limit: f64,
        dims: [usize; 3],
        mut drives: Drives,
    ) -> Option<Session> {
        let n = rows.len();
        if !drives.profiles.iter().all(Profile::valid)
            || self.order > 3
            || !self.dt.is_finite()
            || self.dt < 0.
            || !self.end.is_finite()
            || self.end < 0.
            || !self.accuracy.is_finite()
            || self.accuracy <= 0.
            || !matches!(
                self.method.as_str(),
                "Automatic" | "LU" | "QR" | "Cholesky" | "CG"
            )
        {
            return None;
        }
        let stable = if limit.is_finite() { 0.9 * limit } else { 0.01 };
        let adaptive = self.order != 0 && self.dt == 0.;
        let dt = if adaptive && limit.is_finite() {
            0.5 * limit
        } else if self.dt == 0. {
            stable
        } else if self.order == 0 && limit.is_finite() {
            stable.min(self.dt)
        } else {
            self.dt
        };
        if !dt.is_finite() || dt <= 0. {
            return None;
        }
        let method = sparse::select(dims, self.method, adaptive);
        if self.order != 0 && !sparse::fits(dims, &method) {
            return None;
        }
        // Store explicit weights directly, avoiding a division on each step.
        if self.order == 0 {
            for (i, share, _) in &mut drives.loads {
                *share *= dt / rows[*i].mass;
            }
            for row in &mut rows {
                if row.pinned {
                    continue;
                }
                let scale = dt / row.mass;
                row.source *= scale;
                row.sum *= scale;
                for (_, g) in &mut row.neighbors {
                    *g *= scale;
                }
            }
        }
        let base = if drives.loads.is_empty() {
            Vec::new()
        } else {
            rows.iter().map(|r| r.source).collect()
        };
        let applied = drives.profiles.iter().map(|p| p.at(0., false)).collect();
        Some(Session {
            rows,
            faces,
            t: initial,
            work: vec![0.; n],
            rhs: vec![0.; n],
            dt,
            end: self.end,
            time: 0.,
            rate: f64::INFINITY,
            order: self.order,
            accuracy: self.accuracy,
            adaptive,
            weights: (1., 0., 0.),
            extrapolated: false,
            max_dt: dt * 131072.,
            prev: vec![0.; n],
            older: vec![0.; n],
            h1: 0.,
            h2: 0.,
            h3: 0.,
            third: if adaptive && self.order == 3 {
                vec![0.; n]
            } else {
                Vec::new()
            },
            interval: self.dt,
            next_output: self.dt,
            method,
            tolerance: (self.accuracy * 1e-9).min(1e-11),
            iterations: 10000,
            cancel: Default::default(),
            extrema: [f64::INFINITY, f64::NEG_INFINITY],
            peak_error: 0.,
            factor: Default::default(),
            cg: vec![0.; 3 * n],
            drives,
            base,
            applied,
            first_dt: dt,
            pace: dt,
            restart: false,
        })
    }
}

impl Cell {
    fn diag(&self, alpha: f64) -> f64 {
        if self.pinned {
            1.
        } else {
            self.mass + alpha * self.sum
        }
    }
    fn off(&self, v: &[f64]) -> f64 {
        self.neighbors.iter().map(|&(j, g)| g * v[j]).sum()
    }
}

impl Session {
    #[cfg(test)]
    pub(super) fn from_case(case: &super::Case, spacing: [f64; 3], n: usize) -> Option<Self> {
        Input {
            loads: None,
            surface: None,
            dims: case.cells,
            dx: spacing[0],
            spacing: Some(spacing),
            geometry: "Block".into(),
            radius: 0.,
            edges: case
                .faces_c
                .iter()
                .map(|t| t.map_or((0, 0., 0.), |v| (1, v, 0.)))
                .collect(),
            k: vec![case.conductivity; n],
            capacity: vec![case.density * case.specific_heat; n],
            initial: vec![case.initial_c; n],
            fixed: vec![false; n],
            dt: case.dt,
            end: 0.,
            order: 1,
            accuracy: 0.1,
            method: "Cholesky".into(),
        }
        .build()
    }

    #[cfg(test)]
    pub(super) fn neighbor_count(&self, i: usize) -> usize {
        self.rows[i].neighbors.len()
    }

    fn load(&mut self, power: impl Fn(&Profile) -> f64) {
        for &(i, _, _) in &self.drives.loads {
            self.rows[i].source = self.base[i];
        }
        let values: Vec<_> = self.drives.profiles.iter().map(power).collect();
        for &(i, share, p) in &self.drives.loads {
            self.rows[i].source += share * values[p];
        }
    }

    // §6 written for increments x = T^(n+1) - T^n. This lets all methods
    // share the same face conductances and preserves the old field on failure.
    fn implicit(&mut self, dt: f64, order: u8) -> bool {
        // Divide the BDF equation by gamma. In the increment form the
        // history term is a*last_delta + b*previous_delta (§6).
        let (gamma, a, b) = match order {
            2 => {
                let w = dt / self.h1;
                ((1. + 2. * w) / (1. + w), w * w / (1. + w), 0.)
            }
            3 if self.adaptive => {
                // Differentiate the cubic through times 0, -dt, -x, -y
                // at the new endpoint, then collect accepted increments.
                let x = dt + self.h1;
                let y = x + self.h2;
                let b = -dt * dt * x / (y * (self.h1 + self.h2) * self.h2);
                (
                    1. + dt / x + dt / y,
                    dt * dt * y / (x * self.h1 * self.h2) + b,
                    b,
                )
            }
            3 => (11. / 6., 7. / 6., -1. / 3.),
            _ => (1., 0., 0.),
        };
        self.weights = (gamma, a, b);
        let alpha = dt / gamma;
        let x = &mut self.work;
        update(&mut self.rhs, |i, _| {
            let r = &self.rows[i];
            alpha * (r.source - r.sum * self.t[i] + r.off(&self.t))
                + r.mass * (a * self.prev[i] + b * self.older[i]) / gamma
        });
        if self.method != "CG" {
            x.copy_from_slice(&self.rhs);
            return self
                .factor
                .solve(&self.rows, alpha, &self.method, x)
                .is_some();
        }
        self.conjugate_gradient(alpha, None)
    }

    fn conjugate_gradient(&mut self, alpha: f64, steady: Option<&Control>) -> bool {
        let x = &mut self.work;
        x.fill(0.);
        let scale = self.rhs.iter().fold(0.0_f64, |v, r| v.max(r.abs()));
        let small = |i: usize, v: f64| {
            self.rows[i].pinned
                || v.abs()
                    <= self.tolerance
                        * if steady.is_some() {
                            scale
                        } else {
                            self.rows[i].mass
                        }
        };
        let (res, rest) = self.cg.split_at_mut(x.len());
        let (dir, ad) = rest.split_at_mut(x.len());
        res.copy_from_slice(&self.rhs);
        let mut prev = 0.;
        for k in 0..=self.iterations {
            if self.cancel.load(Ordering::Relaxed) {
                return false;
            }
            if let Some(ctrl) = steady {
                if ctrl.cancelled() {
                    return false;
                }
                ctrl.report(2 + k);
            }
            if res.iter().enumerate().all(|(i, &r)| small(i, r)) {
                return true;
            }
            if k == self.iterations {
                break;
            }
            let norm = block_sum(x.len(), |i| res[i] * res[i] / self.rows[i].diag(alpha));
            update(dir, |i, v| {
                res[i] / self.rows[i].diag(alpha) + if k == 0 { 0. } else { norm / prev * v }
            });
            update(ad, |i, _| {
                self.rows[i].diag(alpha) * dir[i] - alpha * self.rows[i].off(dir)
            });
            let denom = block_sum(x.len(), |i| dir[i] * ad[i]);
            if denom <= 0. {
                return false;
            }
            let step = norm / denom;
            update(x, |i, v| v + step * dir[i]);
            update(res, |i, v| v - step * ad[i]);
            prev = norm;
        }
        false
    }

    // Two extrapolated BE levels preserve third-order accuracy at startup.
    fn trial(&mut self, h: f64) -> bool {
        self.extrapolated = false;
        let end = self.time + h;
        if self.order == 0 {
            let start = self.time;
            self.load(|p| p.at(start, false));
            for (i, r) in self.rows.iter().enumerate() {
                self.work[i] = (h / self.dt) * (r.source - r.sum * self.t[i] + r.off(&self.t));
            }
            return true;
        }
        if self.order == 3 && self.h2 == 0. && (self.adaptive || h == self.dt) {
            self.load(|p| p.at(end, true));
            if !self.implicit(h, 1) {
                return false;
            }
            let full = self.work.clone();
            self.load(|p| p.at(end - h / 2., true));
            if !self.implicit(h / 2., 1) {
                return false;
            }
            let half = self.work.clone();
            let original = self.t.clone();
            for (v, d) in self.t.iter_mut().zip(&half) {
                *v += d;
                self.extrema[0] = self.extrema[0].min(*v);
                self.extrema[1] = self.extrema[1].max(*v);
            }
            self.load(|p| p.at(end, true));
            let ok = self.implicit(h / 2., 1);
            self.t = original;
            // Preserve the second half increment for the extrapolated heat balance.
            self.extrapolated = true;
            self.rhs.copy_from_slice(&self.work);
            for i in 0..self.work.len() {
                self.work[i] = 2. * (half[i] + self.work[i]) - full[i];
            }
            return ok;
        }
        let order = match self.order {
            2 if self.h1 > 0. && (!self.adaptive || self.h2 > 0.) => 2,
            3 if self.adaptive => 3,
            3 if h == self.dt && self.h1 == h && self.h2 == h => 3,
            _ => 1,
        };
        self.load(|p| p.at(end, true));
        self.implicit(h, order)
    }

    fn third_difference(&self, i: usize, h: f64) -> f64 {
        let new = (self.work[i] / h - self.prev[i] / self.h1) / (h + self.h1);
        let old = (self.prev[i] / self.h1 - self.older[i] / self.h2) / (self.h1 + self.h2);
        (new - old) / (h + self.h1 + self.h2)
    }

    fn local_error(&self, h: f64) -> f64 {
        if self.order == 0 && self.h1 > 0. {
            // Half the change in slope since the last step.
            let ratio = h / self.h1;
            return self
                .work
                .iter()
                .zip(&self.prev)
                .map(|(new, old)| 0.5 * (new - ratio * old).abs())
                .fold(0., f64::max);
        }
        if self.order < 2 || self.h2 == 0. {
            // Half the step times the change in slope. The first two steps of
            // BDF2 and BDF3 have no history either.
            let mut change = vec![0.; self.base.len()];
            let powers: Vec<_> = self
                .drives
                .profiles
                .iter()
                .map(|p| p.at(self.time + h, true) - p.at(self.time, false))
                .collect();
            for &(i, share, p) in &self.drives.loads {
                change[i] += share * powers[p];
            }
            return self
                .rows
                .iter()
                .enumerate()
                .filter(|(_, r)| !r.pinned)
                .map(|(i, r)| {
                    let load = change.get(i).unwrap_or(&0.);
                    let scale = if self.order == 0 {
                        h / self.dt
                    } else {
                        h / r.mass
                    };
                    0.5 * scale * (r.off(&self.work) - r.sum * self.work[i] + load).abs()
                })
                .fold(0., f64::max);
        }
        if self.order == 3 && self.h3 > 0. {
            // Fourth divided difference, retaining only accepted history.
            let x = h + self.h1;
            let y = x + self.h2;
            let gamma = 1. + h / x + h / y;
            let peak = self
                .third
                .iter()
                .enumerate()
                .map(|(i, old)| (self.third_difference(i, h) - old).abs())
                .fold(0., f64::max);
            return peak * h * h * x * y / (gamma * (y + self.h3));
        }
        // Third divided difference at the four most recent times (§6).
        let gamma = (self.h1 + 2. * h) / (self.h1 + h);
        let mut largest: f64 = 0.;
        for i in 0..self.work.len() {
            let new = (self.work[i] / h - self.prev[i] / self.h1) / (h + self.h1);
            let old = (self.prev[i] / self.h1 - self.older[i] / self.h2) / (self.h1 + self.h2);
            largest = largest.max((new - old).abs());
        }
        largest * h * h * (h + self.h1) / (gamma * (h + self.h1 + self.h2))
    }

    pub(super) fn step(&mut self) -> bool {
        let mut stop = if self.end > 0. {
            self.end
        } else {
            f64::INFINITY
        };
        if self.order == 0 && self.interval > self.dt {
            if self.time >= self.next_output {
                self.next_output += self.interval;
            }
            stop = stop.min(self.next_output);
        }
        if self.time >= stop {
            return true;
        }
        // End a step at every corner of the variable loads. A jump also
        // discards the history, since no polynomial fits both of its sides.
        for p in &self.drives.profiles {
            stop = stop.min(p.next(self.time));
            if self.adaptive {
                self.dt = self.dt.min(p.stride(self.time));
            }
        }
        if std::mem::take(&mut self.restart) {
            self.h1 = 0.;
            self.h2 = 0.;
            self.h3 = 0.;
            if self.adaptive {
                self.dt = self.dt.min(self.first_dt);
            }
        }
        // The explicit weights hold dt, so its current step is kept apart.
        let paced = self.order == 0 && self.interval == 0.;
        let mut h = self.dt.min(stop - self.time);
        if paced {
            h = h.min(self.pace);
        }
        if self.dt - h <= self.dt * 1e-12 {
            h = self.dt;
        }
        // Share the last stretch before a corner instead of leaving a sliver,
        // which would hold back the steps after it.
        let left = stop - self.time;
        if self.adaptive && stop != self.end && left > h && left < 2. * h {
            h = left / 2.;
        }
        loop {
            if self.time + h <= self.time || !h.is_finite() {
                return false;
            }
            if self.cancel.load(Ordering::Relaxed) {
                return false;
            }
            if !self.trial(h) {
                if self.method != "CG" || self.time + h / 2. <= self.time || !self.trial(h / 2.) {
                    return false;
                }
                h /= 2.;
                self.dt = h;
            }
            if self.adaptive || paced {
                let error = self.local_error(h);
                let scale = self.accuracy / error;
                let growth = match self.order {
                    0 | 1 => scale.sqrt(),
                    _ if self.h2 == 0. => scale.sqrt(),
                    3 if self.h3 > 0. => scale.sqrt().sqrt(),
                    _ => scale.cbrt(),
                };
                let cap = if self.order == 3 { 1.4 } else { 2. };
                let ratio = (0.9 * growth).clamp(0.2, cap);
                if error > self.accuracy {
                    h *= ratio;
                    continue;
                }
                self.peak_error = self.peak_error.max(error);
                let next = if ratio >= cap {
                    (cap * h).min(self.max_dt)
                } else {
                    h * ratio.min(1.)
                };
                if paced {
                    self.pace = next.min(self.dt);
                } else {
                    self.dt = next;
                }
            }
            break;
        }
        if !self.third.is_empty() && self.h2 > 0. {
            for i in 0..self.third.len() {
                self.third[i] = self.third_difference(i, h);
            }
        }
        self.h3 = self.h2;
        let mut max: f64 = 0.;
        for (v, &d) in self.t.iter_mut().zip(&self.work) {
            if !d.is_finite() {
                return false;
            }
            *v += d;
            self.extrema[0] = self.extrema[0].min(*v);
            self.extrema[1] = self.extrema[1].max(*v);
            max = max.max(d.abs());
        }
        std::mem::swap(&mut self.older, &mut self.prev);
        std::mem::swap(&mut self.prev, &mut self.work);
        self.h2 = self.h1;
        self.h1 = h;
        self.time += h;
        if stop.is_finite() && stop - self.time <= stop * 1e-13 {
            self.time = stop;
        }
        self.rate = max / h;
        if !self.drives.profiles.is_empty() {
            // Startup extrapolation cancels the full step and leaves the
            // midpoint load. The explicit method uses the initial one.
            let (used, before) = match (self.order, self.extrapolated) {
                (0, _) => (self.time - h, false),
                (_, true) => (self.time - h / 2., true),
                _ => (self.time, true),
            };
            for (v, p) in self.applied.iter_mut().zip(&self.drives.profiles) {
                *v = p.at(used, before);
            }
            let now = self.time;
            self.restart = self.drives.profiles.iter().any(|p| p.jumps(now));
            self.load(|p| p.at(now, false));
        }
        // Large adaptive steps can hide a nonzero endpoint heat imbalance.
        // Require both the observed increment and the physical rate to settle.
        if self.adaptive {
            for (i, r) in self.rows.iter().enumerate() {
                if !r.pinned {
                    self.rate = self
                        .rate
                        .max((r.source - r.sum * self.t[i] + r.off(&self.t)).abs() / r.mass);
                }
            }
        }
        self.rate.is_finite()
    }
}

// Return the same conservative estimate used at assembly, before allocating.
#[unsafe(no_mangle)]
extern "C" fn hs_memory(nx: u32, ny: u32, nz: u32, qr: bool) -> f64 {
    let dims = [nx as usize, ny as usize, nz as usize];
    if dims.iter().any(|&v| v > 1000000) {
        return f64::INFINITY;
    }
    sparse::estimate(dims, if qr { "QR" } else { "LU" })
}

// The caller owns a single session handle. All buffers must remain valid for
// the call. Never retain a pointer into managed memory.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_step(
    handle: *mut Session,
    time: *mut f64,
    rate: *mut f64,
    actual: *mut f64,
) -> bool {
    std::panic::catch_unwind(|| {
        let s = unsafe { &mut *handle };
        if !s.step() {
            return false;
        }
        unsafe {
            *time = s.time;
            *rate = s.rate;
            *actual = s.h1;
        }
        true
    })
    .unwrap_or(false)
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_snapshot(handle: *const Session, t: *mut f64, flux: *mut f64) {
    let s = unsafe { &*handle };
    unsafe { std::ptr::copy_nonoverlapping(s.t.as_ptr(), t, s.t.len()) };
    for &(side, i, g, v) in &s.faces {
        if side >= 6 {
            continue;
        }
        unsafe {
            *flux.add(side) += if g == 0. { v } else { g * (v - s.t[i]) };
        }
    }
}
// One slot per zone, followed by storage, fixed reactions and internal loads.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_zone_flux(handle: *const Session, out: *mut f64, n: usize) {
    if n == 0 {
        return;
    }
    let s = unsafe { &*handle };
    if s.h1 > 0. && n >= 3 {
        let (gamma, a, b) = s.weights;
        let stored = block_sum(s.t.len(), |i| {
            let delta = gamma * s.prev[i] - a * s.older[i] - b * s.work[i];
            s.rows[i].mass * delta / s.h1
        });
        unsafe {
            *out.add(n - 3) = stored;
        }
    }
    for &(side, i, g, v) in &s.faces {
        let j = if side == usize::MAX {
            n - 1
        } else if side == usize::MAX - 1 && n >= 2 {
            n - 2
        } else if side >= 6 {
            side - 6
        } else {
            continue;
        };
        if j < n {
            unsafe {
                let t = s.t[i]
                    - if s.order == 0 && s.h1 > 0. {
                        s.prev[i]
                    } else if s.extrapolated {
                        s.rhs[i]
                    } else {
                        0.
                    };
                *out.add(j) += if g == 0. { v } else { g * (v - t) };
            }
        }
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_free(handle: *mut Session) {
    if !handle.is_null() {
        drop(unsafe { Box::from_raw(handle) });
    }
}

#[cfg(test)]
#[path = "time_tests.rs"]
mod time_tests;

use std::sync::atomic::{AtomicBool, Ordering};
pub(crate) struct Control<'a> {
    pub flag: &'a AtomicBool,
    pub report_fn: extern "C" fn(usize),
}
impl Control<'_> {
    fn cancelled(&self) -> bool {
        self.flag.load(Ordering::Relaxed)
    }
    fn report(&self, n: usize) {
        (self.report_fn)(n);
    }
}

impl Session {
    // §7. A dedicated session retains the stiffness matrix with no mass term.
    fn equilibrium(&mut self, ctrl: &Control) -> Result<(), i32> {
        ctrl.report(1);
        let mut seen = vec![false; self.rows.len()];
        for seed in 0..seen.len() {
            if seen[seed] || self.rows[seed].pinned {
                continue;
            }
            let mut queue = vec![seed];
            let mut anchored = false;
            while let Some(i) = queue.pop() {
                if ctrl.cancelled() {
                    return Err(-2);
                }
                if seen[i] {
                    continue;
                }
                seen[i] = true;
                let r = &self.rows[i];
                anchored |= r.reference;
                queue.extend(r.neighbors.iter().filter(|v| v.1 != 0.).map(|v| v.0));
            }
            if !anchored {
                return Err(seed as i32 + 1);
            }
        }
        ctrl.report(2);
        self.load(Profile::settled);
        self.applied = self.drives.profiles.iter().map(Profile::settled).collect();
        for (i, r) in self.rows.iter_mut().enumerate() {
            r.mass = 0.;
            self.rhs[i] = if r.pinned { self.t[i] } else { r.source };
        }
        if self.method == "CG" {
            if !self.conjugate_gradient(1., Some(ctrl)) {
                return Err(-1);
            }
        } else {
            self.work.copy_from_slice(&self.rhs);
            self.factor
                .solve(&self.rows, 1., &self.method, &mut self.work)
                .ok_or(-1)?;
        }
        if ctrl.cancelled() {
            return Err(-2);
        }
        if self.work.iter().any(|v| !v.is_finite()) {
            return Err(-1);
        }
        self.t.copy_from_slice(&self.work);
        Ok(())
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_steady(
    s: *mut Session,
    flag: *const AtomicBool,
    report_fn: extern "C" fn(usize),
) -> i32 {
    std::panic::catch_unwind(|| unsafe {
        (*s).equilibrium(&Control {
            flag: &*flag,
            report_fn,
        })
        .err()
        .unwrap_or(0)
    })
    .unwrap_or(-1)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_extrema(s: *const Session, out: *mut f64) {
    unsafe { std::ptr::copy_nonoverlapping((*s).extrema.as_ptr(), out, 2) }
}

// Current power of each variable load, in input order.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_applied(s: *const Session, out: *mut f64, n: usize) -> bool {
    let v = unsafe { &(*s).applied };
    if v.len() != n {
        return false;
    }
    unsafe { std::ptr::copy_nonoverlapping(v.as_ptr(), out, n) };
    true
}

// The opaque flag originates in hs_flag. The session owns a separate Arc.
pub(crate) unsafe fn share_flag(flag: *const AtomicBool) -> Arc<AtomicBool> {
    unsafe {
        Arc::increment_strong_count(flag);
        Arc::from_raw(flag)
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_cells(
    bytes: *const u8,
    len: usize,
    step: *mut f64,
    n: usize,
    k: *const f64,
    c: *const f64,
    t: *const f64,
    fixed: *const u8,
    region: *const i32,
    flag: *const AtomicBool,
) -> *mut Session {
    std::panic::catch_unwind(|| unsafe {
        if !(1..=1000000).contains(&n) {
            return None;
        }
        let mut input: Input =
            serde_json::from_slice(std::slice::from_raw_parts(bytes, len)).ok()?;
        input.k = std::slice::from_raw_parts(k, n).to_vec();
        input.capacity = std::slice::from_raw_parts(c, n).to_vec();
        input.initial = std::slice::from_raw_parts(t, n).to_vec();
        input.fixed = std::slice::from_raw_parts(fixed, n)
            .iter()
            .map(|&v| v != 0)
            .collect();
        if let Some(loads) = &mut input.loads {
            loads.regions = std::slice::from_raw_parts(region, n)
                .iter()
                .map(|&v| v as usize)
                .collect();
        }
        let mut s = input.build_checked(&*flag)?;
        s.cancel = share_flag(flag);
        *step = s.dt;
        Some(Box::into_raw(Box::new(s)))
    })
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}

#[cfg(test)]
pub(crate) fn shell_test(grid: crate::solid::Grid, inner: usize) -> f64 {
    extern "C" fn ignore(_: usize) {}
    let n = grid.cells.len();
    let mut laws = vec![(2, 20., 10., 0.); 2];
    laws[inner] = (2, 100., 20., 0.);
    let mut solver = Input {
        surface: Some(SurfaceLoads {
            faces: grid.faces,
            laws,
            ..Default::default()
        }),
        loads: None,
        dims: grid.dims,
        dx: 0.001,
        spacing: None,
        geometry: "Block".into(),
        radius: 0.,
        edges: vec![(0, 0., 0.); 6],
        k: grid
            .cells
            .iter()
            .map(|&i| if i < 0 { 0. } else { 45. })
            .collect(),
        capacity: vec![3.75e6; n],
        initial: vec![20.; n],
        fixed: vec![false; n],
        dt: 0.,
        end: 0.,
        order: 1,
        accuracy: 0.1,
        method: "Automatic".into(),
    }
    .build()
    .unwrap();
    solver
        .equilibrium(&Control {
            flag: &AtomicBool::new(false),
            report_fn: ignore,
        })
        .unwrap();
    let mut q = [0.; 4];
    unsafe {
        hs_zone_flux(&solver, q.as_mut_ptr(), 4);
    }
    assert!((q[0] + q[1]).abs() < 1e-7);
    q[inner]
}
