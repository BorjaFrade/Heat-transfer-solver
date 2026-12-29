//! HeatSim session ABI. All lengths are SI, with x varying fastest.
//! The client supplies cell-centred material properties and prescribed cells.
use serde::Deserialize;
use std::f64::consts::PI;

#[derive(Deserialize)]
struct Input {
    dims: [usize; 3],
    dx: f64,
    #[serde(skip)]
    spacing: Option<[f64; 3]>,
    geometry: String,
    radius: f64,
    // type (0 insulated, 1 prescribed, 2 convection), temperature, h
    edges: Vec<(usize, f64, f64)>,
    k: Vec<f64>,
    capacity: Vec<f64>,
    initial: Vec<f64>,
    fixed: Vec<bool>,
    dt: f64,
    end: f64,
    order: u8,
    accuracy: f64,
    method: String,
    tolerance: f64,
    iterations: usize,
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
    // Last two accepted increments and step lengths. Rejected trials never
    // change this history, which also makes retries safe after CG failure.
    prev: Vec<f64>,
    older: Vec<f64>,
    h1: f64,
    h2: f64,
    interval: f64,
    next_output: f64,
    method: String,
    tolerance: f64,
    iterations: usize,
    factor: Option<(f64, Factor)>,
    band: usize,
    cg: Vec<f64>,
}

impl Input {
    // Radial models use complete concentric shells. For a cylinder use
    // one metre of axial length, for a sphere use the full solid angle.
    fn metric(&self, x: usize) -> (f64, [f64; 6]) {
        if let Some([dx, dy, dz]) = self.spacing {
            return (
                dx * dy * dz,
                [dy * dz, dy * dz, dx * dz, dx * dz, dx * dy, dx * dy],
            );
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

    fn build(self) -> Option<Session> {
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
            || self.tolerance <= 0.
            || self.order > 3
            || self.accuracy <= 0.
            || !matches!(self.method.as_str(), "LU" | "QR" | "GaussSeidel" | "CG")
        {
            return None;
        }
        let mut rows = vec![Cell::default(); n];
        let mut faces = Vec::new();
        let mut limit = f64::INFINITY;
        let mut band = 0;
        for (i, row) in rows.iter_mut().enumerate() {
            let k = self.k[i];
            row.pinned = self.fixed[i] || k == 0.;
            if k == 0. {
                continue;
            }
            let (volume, area) = self.metric(i % nx);
            row.mass = self.capacity[i] * volume;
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
                    if g > 0. {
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
                        row.source += g * self.initial[j];
                    } else {
                        row.neighbors.push((j, g));
                        band = band.max(stride);
                    }
                }
            }
            if row.pinned {
                row.sum = 0.;
                row.source = 0.;
            } else if row.sum > 0. {
                limit = limit.min(row.mass / row.sum);
            }
        }
        let stable = if limit.is_finite() { 0.9 * limit } else { 0.01 };
        let adaptive = self.order == 2 && self.dt == 0.;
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
        if self.order != 0
            && ((self.method == "LU"
                && (n * (2 * band + 1) > 6000000 || n * band * band > 200000000))
                || (self.method == "QR" && n > 400))
        {
            return None;
        }
        // Store explicit weights directly, avoiding a division on each step.
        if self.order == 0 {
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
        Some(Session {
            rows,
            faces,
            t: self.initial,
            work: vec![0.; n],
            rhs: vec![0.; n],
            dt,
            end: self.end,
            time: 0.,
            rate: f64::INFINITY,
            order: self.order,
            accuracy: self.accuracy,
            adaptive,
            prev: vec![0.; n],
            older: vec![0.; n],
            h1: 0.,
            h2: 0.,
            interval: self.dt,
            next_output: self.dt,
            method: self.method,
            tolerance: self.tolerance,
            iterations: self.iterations,
            band,
            factor: None,
            cg: vec![0.; 3 * n],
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

// Solve for increments. Eliminating fixed cells leaves a symmetric positive
// definite matrix M + (dt/gamma)*K. Reuse factors for equal time steps.
enum Factor {
    Lu { a: Vec<f64>, b: usize },
    Qr { a: Vec<f64>, tau: Vec<f64> },
}

impl Factor {
    fn new(rows: &[Cell], alpha: f64, b: usize, qr: bool) -> Self {
        let n = rows.len();
        if qr {
            let mut a = vec![0.; n * n];
            let mut tau = vec![0.; n];
            for (i, r) in rows.iter().enumerate() {
                a[i * n + i] = r.diag(alpha);
                for &(j, g) in &r.neighbors {
                    a[i * n + j] = -alpha * g;
                }
            }
            // Compact Householder vectors below the diagonal.
            for k in 0..n {
                let x = a[k * n + k];
                let beta = -(k..n)
                    .map(|i| a[i * n + k].powi(2))
                    .sum::<f64>()
                    .sqrt()
                    .copysign(x);
                tau[k] = (beta - x) / beta;
                for i in k + 1..n {
                    a[i * n + k] /= x - beta;
                }
                a[k * n + k] = beta;
                for j in k + 1..n {
                    let d = tau[k]
                        * (a[k * n + j]
                            + (k + 1..n).map(|i| a[i * n + k] * a[i * n + j]).sum::<f64>());
                    a[k * n + j] -= d;
                    for i in k + 1..n {
                        a[i * n + j] -= d * a[i * n + k];
                    }
                }
            }
            Self::Qr { a, tau }
        } else {
            let w = 2 * b + 1;
            let mut a = vec![0.; w * n];
            for (i, r) in rows.iter().enumerate() {
                a[i * w + b] = r.diag(alpha);
                for &(j, g) in &r.neighbors {
                    a[i * w + b + j - i] = -alpha * g;
                }
            }
            for k in 0..n {
                let end = n.min(k + b + 1);
                for i in k + 1..end {
                    let ix = i * w + b + k - i;
                    if a[ix] == 0. {
                        continue;
                    }
                    a[ix] /= a[k * w + b];
                    for j in k + 1..end {
                        a[i * w + b + j - i] -= a[ix] * a[k * w + b + j - k];
                    }
                }
            }
            Self::Lu { a, b }
        }
    }
    fn solve(&self, v: &mut [f64]) {
        let n = v.len();
        match self {
            Self::Lu { a, b } => {
                let w = 2 * b + 1;
                for i in 0..n {
                    for j in i.saturating_sub(*b)..i {
                        v[i] -= a[i * w + b + j - i] * v[j];
                    }
                }
                for i in (0..n).rev() {
                    for j in i + 1..n.min(i + b + 1) {
                        v[i] -= a[i * w + b + j - i] * v[j];
                    }
                    v[i] /= a[i * w + b];
                }
            }
            Self::Qr { a, tau } => {
                for k in 0..n {
                    let d = tau[k] * (v[k] + (k + 1..n).map(|i| a[i * n + k] * v[i]).sum::<f64>());
                    v[k] -= d;
                    for i in k + 1..n {
                        v[i] -= d * a[i * n + k];
                    }
                }
                for i in (0..n).rev() {
                    for j in i + 1..n {
                        v[i] -= a[i * n + j] * v[j];
                    }
                    v[i] /= a[i * n + i];
                }
            }
        }
    }
}

impl Session {
    pub(super) fn from_case(case: &super::Case, spacing: [f64; 3], n: usize) -> Option<Self> {
        Input {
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
            method: "GaussSeidel".into(),
            tolerance: 1e-9,
            iterations: 10000,
        }
        .build()
    }

    #[cfg(test)]
    pub(super) fn neighbor_count(&self, i: usize) -> usize {
        self.rows[i].neighbors.len()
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
            3 => (11. / 6., 7. / 6., -1. / 3.),
            _ => (1., 0., 0.),
        };
        let alpha = dt / gamma;
        let x = &mut self.work;
        for (i, r) in self.rows.iter().enumerate() {
            self.rhs[i] = alpha * (r.source - r.sum * self.t[i] + r.off(&self.t))
                + r.mass * (a * self.prev[i] + b * self.older[i]) / gamma;
        }
        if self.method == "LU" || self.method == "QR" {
            if self.factor.as_ref().is_none_or(|(step, _)| *step != alpha) {
                self.factor = Some((
                    alpha,
                    Factor::new(&self.rows, alpha, self.band, self.method == "QR"),
                ));
            }
            x.copy_from_slice(&self.rhs);
            self.factor.as_ref().unwrap().1.solve(x);
            return true;
        }
        x.fill(0.);
        // Residual divided by cell mass bounds the temperature error.
        let small =
            |i: usize, v: f64| self.rows[i].pinned || v.abs() <= self.tolerance * self.rows[i].mass;
        if self.method == "GaussSeidel" {
            // In-place sweeps use each new neighbour immediately. In §8 the
            // first row gives 200/4 = 50 °C initially and converges to 55 °C.
            for _ in 0..self.iterations {
                for (i, r) in self.rows.iter().enumerate() {
                    x[i] = (self.rhs[i] + alpha * r.off(x)) / r.diag(alpha);
                }
                if self
                    .rows
                    .iter()
                    .enumerate()
                    .all(|(i, r)| small(i, self.rhs[i] + alpha * r.off(x) - r.diag(alpha) * x[i]))
                {
                    return true;
                }
            }
            return false;
        }
        let (res, rest) = self.cg.split_at_mut(x.len());
        let (dir, ad) = rest.split_at_mut(x.len());
        res.copy_from_slice(&self.rhs);
        let mut prev = 0.;
        for k in 0..=self.iterations {
            if res.iter().enumerate().all(|(i, &r)| small(i, r)) {
                return true;
            }
            if k == self.iterations {
                break;
            }
            let norm: f64 = res
                .iter()
                .enumerate()
                .map(|(i, r)| r * r / self.rows[i].diag(alpha))
                .sum();
            for (i, r) in self.rows.iter().enumerate() {
                dir[i] = res[i] / r.diag(alpha) + if k == 0 { 0. } else { norm / prev * dir[i] };
            }
            let mut denom = 0.;
            for (i, r) in self.rows.iter().enumerate() {
                ad[i] = r.diag(alpha) * dir[i] - alpha * r.off(dir);
                denom += dir[i] * ad[i];
            }
            if denom <= 0. {
                return false;
            }
            let step = norm / denom;
            for i in 0..x.len() {
                x[i] += step * dir[i];
                res[i] -= step * ad[i];
            }
            prev = norm;
        }
        false
    }

    // Two extrapolated BE levels preserve third-order accuracy at startup.
    fn trial(&mut self, h: f64) -> bool {
        if self.order == 0 {
            for (i, r) in self.rows.iter().enumerate() {
                self.work[i] = (h / self.dt) * (r.source - r.sum * self.t[i] + r.off(&self.t));
            }
            return true;
        }
        if self.order == 3 && self.h2 == 0. && h == self.dt {
            if !self.implicit(h, 1) {
                return false;
            }
            let full = self.work.clone();
            if !self.implicit(h / 2., 1) {
                return false;
            }
            let half = self.work.clone();
            let original = self.t.clone();
            for (v, d) in self.t.iter_mut().zip(&half) {
                *v += d;
            }
            let ok = self.implicit(h / 2., 1);
            self.t = original;
            for i in 0..self.work.len() {
                self.work[i] = 2. * (half[i] + self.work[i]) - full[i];
            }
            return ok;
        }
        let order = match self.order {
            2 if self.h1 > 0. && (!self.adaptive || self.h2 > 0.) => 2,
            3 if h == self.dt && self.h1 == h && self.h2 == h => 3,
            _ => 1,
        };
        self.implicit(h, order)
    }

    fn local_error(&self, h: f64) -> f64 {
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
        let mut h = self.dt.min(stop - self.time);
        if self.dt - h <= self.dt * 1e-12 {
            h = self.dt;
        }
        loop {
            if self.time + h <= self.time || !h.is_finite() || !self.trial(h) {
                return false;
            }
            if self.adaptive && self.h2 > 0. {
                let error = self.local_error(h);
                let ratio = (0.9 * (self.accuracy / error).cbrt()).clamp(0.2, 2.);
                if error > self.accuracy {
                    h *= ratio;
                    continue;
                }
                self.dt = if ratio >= 2. {
                    2. * h
                } else {
                    h * ratio.min(1.)
                };
            }
            break;
        }
        let mut max: f64 = 0.;
        for (v, &d) in self.t.iter_mut().zip(&self.work) {
            if !d.is_finite() {
                return false;
            }
            *v += d;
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
        self.rate.is_finite()
    }
}

// The caller owns a single session handle. All buffers must remain valid for
// the call. Never retain a pointer into managed memory.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_new(bytes: *const u8, len: usize, step: *mut f64) -> *mut Session {
    if bytes.is_null() || step.is_null() {
        return std::ptr::null_mut();
    }
    std::panic::catch_unwind(|| {
        let input: Input =
            serde_json::from_slice(unsafe { std::slice::from_raw_parts(bytes, len) }).ok()?;
        let s = input.build()?;
        unsafe { *step = s.dt };
        Some(Box::into_raw(Box::new(s)))
    })
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}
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
        unsafe {
            *flux.add(side) += g * (v - s.t[i]);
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
