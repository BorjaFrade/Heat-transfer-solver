//! §5 nodal triangles and extruded layers. Lengths are metres, rates
//! are watts into the solid. Only free unknowns enter the shared session.
use super::{
    Cell, Session,
    profile::{Drives, Profile},
};
use crate::{geometry::*, mesh::Mesh};
use rayon::prelude::*;
use std::collections::BTreeMap;
#[derive(Clone, Debug, serde::Deserialize)]
pub struct Integration {
    pub order: u8,
    pub dt: f64,
    pub end: f64,
    pub accuracy: f64,
    pub method: String,
}
impl Default for Integration {
    fn default() -> Self {
        Self {
            order: 2,
            dt: 0.,
            end: 0.,
            accuracy: 0.1,
            method: "Automatic".into(),
        }
    }
}
#[derive(Clone, Copy, Debug, Default, serde::Deserialize)]
pub struct Boundary {
    pub fixed: Option<f64>,
    pub h: f64,
    pub air: f64,
    pub flux: f64,
}
impl Boundary {
    pub fn fixed(t: f64) -> Self {
        Self {
            fixed: Some(t),
            ..Self::default()
        }
    }
    pub fn air(h: f64, air: f64) -> Self {
        Self {
            h,
            air,
            ..Self::default()
        }
    }
    pub fn flux(flux: f64) -> Self {
        Self {
            flux,
            ..Self::default()
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum Port {
    Side(Tag),
    Face(usize),
    FixedPoint(usize),
    Region(usize),
    Line(Tag),
    Point(usize),
}
#[derive(Clone, Debug)]
pub struct Slice {
    pub cells: Vec<Option<(usize, usize)>>, // region, material in mesh order
    pub boundary: Vec<([usize; 2], Tag)>,
}
#[derive(Clone, Debug)]
pub struct Problem {
    pub slices: Vec<Slice>,
    /// Total thickness. The legacy unit-depth plate is one metre thick.
    pub thickness: f64,
    pub layers: usize,
    pub initial: f64,
    /// Conductivity and volumetric heat capacity for each material.
    pub materials: Vec<(f64, f64)>,
    pub sides: BTreeMap<Tag, Boundary>,
    pub faces: [Boundary; 2],
    /// Volumetric load by region, surface flux by line, watts by layer node.
    pub volume: BTreeMap<usize, f64>,
    pub lines: BTreeMap<Tag, f64>,
    pub layer_lines: BTreeMap<(Tag, usize), f64>,
    pub watts: BTreeMap<usize, f64>,
    pub fixed: BTreeMap<usize, f64>,
    /// Loads that follow a profile, given per unit of power: volumetric load
    /// by region, lines whose `layer_lines` entries are unit loads, and nodes.
    pub profiles: Vec<Profile>,
    pub driven_volume: Vec<(usize, f64, usize)>,
    pub driven_lines: BTreeMap<Tag, usize>,
    pub driven_watts: Vec<(usize, f64, usize)>,
}
impl Default for Problem {
    fn default() -> Self {
        Self {
            slices: vec![],
            thickness: 1.,
            layers: 1,
            initial: 20.,
            materials: vec![(45., 3.75e6)],
            sides: Default::default(),
            faces: Default::default(),
            volume: Default::default(),
            lines: Default::default(),
            layer_lines: Default::default(),
            watts: Default::default(),
            fixed: Default::default(),
            profiles: vec![],
            driven_volume: vec![],
            driven_lines: Default::default(),
            driven_watts: vec![],
        }
    }
}
#[derive(Default, Debug)]
pub struct Balance {
    pub stored: f64,
    pub inward: BTreeMap<Port, f64>,
}
pub struct Model {
    pub(super) rows: Vec<Cell>,
    fixed: BTreeMap<usize, BTreeMap<Port, f64>>,
    pub(super) loads: Vec<(Port, usize, f64, f64)>,
    // Port, node, load per unit of power and profile.
    pub(super) driven: Vec<(Port, usize, f64, usize)>,
    free: Vec<usize>,
    temperature: Vec<f64>,
    session: Session,
    pub explicit_limit: f64,
}
pub(super) fn connect(rows: &mut [Cell], a: usize, b: usize, g: f64) {
    for (i, j) in [(a, b), (b, a)] {
        rows[i].sum += g;
        if let Some(pair) = rows[i].neighbors.iter_mut().find(|p| p.0 == j) {
            pair.1 += g
        } else {
            rows[i].neighbors.push((j, g))
        }
    }
}
// Off-diagonal conductances opposite each local vertex.
pub(super) fn element(p: [Point; 3], ke: f64) -> (f64, [f64; 3]) {
    let area = cross(p[0], p[1], p[2]).abs() / 2.;
    let g = std::array::from_fn(|i| {
        let j = (i + 1) % 3;
        let k = (i + 2) % 3;
        let b = |j: usize| p[(j + 1) % 3][1] - p[(j + 2) % 3][1];
        let c = |j: usize| p[(j + 2) % 3][0] - p[(j + 1) % 3][0];
        -ke * (b(j) * b(k) + c(j) * c(k)) / (4. * area)
    });
    (area, g)
}
impl Problem {
    pub fn assemble(&self, m: &Mesh, settings: Integration) -> Result<Model, String> {
        let n = m.points.len();
        let count = n.checked_mul(self.layers).ok_or("Too many nodes")?;
        if count == 0
            || count > 1000000
            || !self.thickness.is_finite()
            || self.thickness <= 0.
            || !self.initial.is_finite()
        {
            return Err("Invalid thickness, initial temperature or layer count".into());
        }
        for bc in self.sides.values().chain(self.faces.iter()) {
            if !bc.h.is_finite()
                || bc.h < 0.
                || !bc.air.is_finite()
                || !bc.flux.is_finite()
                || bc
                    .fixed
                    .is_some_and(|t| !t.is_finite() || bc.h != 0. || bc.flux != 0.)
            {
                return Err("Invalid or conflicting boundary data".into());
            }
        }
        let dz = self.thickness / self.layers as f64;
        let mut rows = vec![Cell::default(); count];
        let mut temp = vec![self.initial; count];
        let mut fixed: BTreeMap<usize, BTreeMap<Port, f64>> = BTreeMap::new();
        let mut loads = vec![];
        let mut driven: Vec<_> = self
            .driven_watts
            .iter()
            .map(|&(i, q, p)| (Port::Point(i), i, q, p))
            .collect();
        for (&i, &q) in &self.watts {
            loads.push((Port::Point(i), i, q, 0.))
        }
        for (&i, &t) in &self.fixed {
            fixed.entry(i).or_default().insert(Port::FixedPoint(i), t);
        }
        // Compute independent element matrices concurrently. Scatter them
        // in mesh order to preserve rounding at shared vertices.
        let evaluate = |tri: &crate::mesh::Triangle| -> Result<_, String> {
            let &(k, cap) = self.materials.get(tri.material).ok_or("Missing material")?;
            if tri.nodes.iter().any(|&i| i >= n)
                || !k.is_finite()
                || !cap.is_finite()
                || k <= 0.
                || cap <= 0.
            {
                return Err("Invalid element or material".into());
            }
            let (area, g) = element(tri.nodes.map(|i| m.points[i]), k * dz);
            if !area.is_finite() || area <= 0. {
                return Err("Degenerate triangle".into());
            }
            let share = area / 3.;
            Ok((share, g, k, cap))
        };
        let elements: Vec<_> = if m.triangles.len() >= super::PARALLEL {
            m.triangles
                .par_iter()
                .map(evaluate)
                .collect::<Result<_, _>>()?
        } else {
            m.triangles.iter().map(evaluate).collect::<Result<_, _>>()?
        };
        for z in 0..self.layers {
            let off = n * z;
            let slice = self.slices.get(z);
            for (index, (tri, &(share, mut g, mut k, mut cap))) in
                m.triangles.iter().zip(&elements).enumerate()
            {
                let mut region = tri.region;
                let mut vertical = k;
                if let Some(layer) = slice {
                    let Some((r, material)) = layer.cells[index] else {
                        continue;
                    };
                    region = r;
                    let &(new_k, new_cap) = self
                        .materials
                        .get(material)
                        .ok_or("Missing layer material")?;
                    if !(new_k > 0. && new_cap > 0.) {
                        return Err("Invalid layer material".into());
                    }
                    g = g.map(|v| v * new_k / k);
                    k = new_k;
                    cap = new_cap;
                    if z > 0 {
                        vertical = match self.slices[z - 1].cells[index] {
                            None => 0.,
                            Some((_, below)) => 2. / (1. / k + 1. / self.materials[below].0),
                        }
                    }
                }
                let nodes = tri.nodes.map(|i| i + off);
                for a in 0..3 {
                    let i = nodes[a];
                    rows[i].mass += cap * share * dz;
                    connect(&mut rows, nodes[(a + 1) % 3], nodes[(a + 2) % 3], g[a]);
                    if z > 0 && vertical > 0. {
                        connect(&mut rows, i, i - n, vertical * share / dz)
                    }
                    if let Some(q) = self.volume.get(&region) {
                        loads.push((Port::Region(region), i, q * share * dz, 0.))
                    }
                    for &(_, q, p) in self.driven_volume.iter().filter(|v| v.0 == region) {
                        driven.push((Port::Region(region), i, q * share * dz, p))
                    }
                    for (face, b) in self.faces.iter().enumerate() {
                        if (face == 0 && z == 0) || (face == 1 && z + 1 == self.layers) {
                            // Layer centres are half a spacing from each exterior face.
                            let (h, t) = if let Some(t) = b.fixed {
                                (2. * k / dz, t)
                            } else if self.layers > 1 && b.h > 0. {
                                (1. / (1. / b.h + 0.5 * dz / k), b.air)
                            } else {
                                (b.h, b.air)
                            };
                            if h != 0. || b.flux != 0. {
                                loads.push((
                                    Port::Face(face),
                                    i,
                                    share * (b.flux + h * t),
                                    share * h,
                                ))
                            }
                        }
                    }
                }
            }
            for &(edge, _) in m.boundary.iter().chain(&m.lines) {
                if edge.iter().any(|&i| i >= n) {
                    return Err("Invalid edge".into());
                }
            }
            for &([a, b], tag) in slice.map_or(&m.boundary, |s| &s.boundary) {
                let bc = self.sides.get(&tag).copied().unwrap_or_default();
                let area = dist(m.points[a], m.points[b]) * dz / 2.;
                for i in [a + off, b + off] {
                    let port = Port::Side(tag);
                    if let Some(t) = bc.fixed {
                        fixed.entry(i).or_default().insert(port, t);
                    } else {
                        loads.push((port, i, area * (bc.flux + bc.h * bc.air), area * bc.h))
                    }
                }
            }
            for &([a, b], tag) in &m.lines {
                if let Some(q) = self
                    .layer_lines
                    .get(&(tag, z))
                    .or_else(|| self.lines.get(&tag))
                {
                    let load = q * dist(m.points[a], m.points[b]) * dz / 2.;
                    for i in [a + off, b + off] {
                        match self.driven_lines.get(&tag) {
                            Some(&p) => driven.push((Port::Line(tag), i, load, p)),
                            None => loads.push((Port::Line(tag), i, load, 0.)),
                        }
                    }
                }
            }
        }
        for &(_, i, q, h) in &loads {
            if i >= count || h < 0. || !q.is_finite() || !h.is_finite() {
                return Err("Invalid thermal load".into());
            }
            rows[i].source += q;
            rows[i].reference |= h > 0.;
            rows[i].sum += h;
        }
        if driven
            .iter()
            .any(|&(_, i, q, p)| i >= count || !q.is_finite() || p >= self.profiles.len())
        {
            return Err("Invalid thermal load".into());
        }
        if !self.profiles.iter().all(Profile::valid) {
            return Err("Invalid variation of a heat source".into());
        }
        for (&i, ports) in &fixed {
            if i >= count || ports.values().any(|t| !t.is_finite()) {
                return Err("Invalid prescribed node".into());
            }
            temp[i] = ports.values().sum::<f64>() / ports.len() as f64;
        }
        // Eliminate Dirichlet columns as well as rows. faer's sparse symbolic
        // Cholesky applies fill-reducing AMD ordering to this reduced graph.
        if !self.slices.is_empty()
            && loads
                .iter()
                .map(|&(_, i, q, _)| (i, q))
                .chain(driven.iter().map(|&(_, i, q, _)| (i, q)))
                .any(|(i, q)| q != 0. && rows[i].mass == 0.)
        {
            return Err(
                "A source falls inside an inactive layer. Adjust the depth interval.".into(),
            );
        }
        let free: Vec<_> = (0..count)
            .filter(|i| !fixed.contains_key(i) && (self.slices.is_empty() || rows[*i].mass > 0.))
            .collect();
        let mut map = vec![usize::MAX; count];
        for (j, &i) in free.iter().enumerate() {
            map[i] = j
        }
        let mut limit = f64::INFINITY;
        let mut reduced = vec![];
        for &i in &free {
            let mut r = rows[i].clone();
            if !r.sum.is_finite() || !r.mass.is_finite() || r.mass <= 0. {
                return Err(format!("Invalid element at node {i}"));
            }
            if r.sum > 0. {
                limit = limit.min(r.mass / r.sum)
            }
            r.neighbors.retain_mut(|(j, g)| {
                if map[*j] == usize::MAX {
                    r.reference |= *g != 0.;
                    r.source += *g * temp[*j];
                    false
                } else {
                    *j = map[*j];
                    true
                }
            });
            reduced.push(r)
        }
        // Only the dimension count and total size enter the fill estimate.
        let dims = [n.div_ceil(2), 2, self.layers];
        if free.is_empty() {
            return Err("All mesh nodes have prescribed temperatures".into());
        }
        if settings.order != 0 && !super::sparse::fits(dims, &settings.method) {
            return Err(format!(
                "{} needs too much memory for this mesh. Choose the Automatic or Conjugate gradient linear solver.",
                settings.method
            ));
        }
        let session = settings
            .start(
                reduced,
                free.iter().map(|&i| temp[i]).collect(),
                vec![],
                limit,
                dims,
                Drives {
                    profiles: self.profiles.clone(),
                    loads: driven
                        .iter()
                        .filter(|d| map[d.1] != usize::MAX)
                        .map(|&(_, i, q, p)| (map[i], q, p))
                        .collect(),
                },
            )
            .ok_or("Invalid integration settings")?;
        Ok(Model {
            rows,
            fixed,
            loads,
            driven,
            free,
            temperature: temp,
            session,
            explicit_limit: 0.9 * limit,
        })
    }
}
impl Model {
    /// In-plane mesh order, followed by successive depth layers.
    pub fn temperatures(&self) -> &[f64] {
        &self.temperature
    }

    /// The proposed step can shrink on rejection or at the final time.
    pub fn proposed_step(&self) -> f64 {
        self.session.dt
    }

    pub fn time(&self) -> f64 {
        self.session.time
    }
    pub fn rate(&self) -> f64 {
        self.session.rate
    }
    pub fn step(&mut self) -> Result<Balance, String> {
        let s = &mut self.session;
        if s.end > 0. && s.time >= s.end {
            return Err("Final time reached".into());
        }
        if !s.step() {
            return Err("Time integration failed".into());
        }
        // After the accepted history rotation, work holds the third oldest increment.
        let (gamma, a, b) = s.weights;
        let mut stored = 0.;
        let mut field = self.temperature.clone();
        for (j, &i) in self.free.iter().enumerate() {
            let delta = gamma * s.prev[j] - a * s.older[j] - b * s.work[j];
            stored += self.rows[i].mass * delta / s.h1;
            self.temperature[i] = s.t[j];
            // Explicit loads use the old field. Richardson startup combines
            // two half-step loads minus the full-step load for affine systems.
            if s.order != 0 {
                field[i] = s.t[j] - if s.extrapolated { s.rhs[j] } else { 0. }
            }
        }
        Ok(self.balance(&field, stored))
    }
    fn balance(&self, t: &[f64], stored: f64) -> Balance {
        let mut inward = BTreeMap::new();
        for &(port, i, q, h) in &self.loads {
            *inward.entry(port).or_default() += q - h * t[i]
        }
        // Heat released at a prescribed node leaves through its support.
        let mut released: BTreeMap<usize, f64> = BTreeMap::new();
        for &(port, i, q, p) in &self.driven {
            let heat = q * self.session.applied[p];
            *inward.entry(port).or_default() += heat;
            if self.fixed.contains_key(&i) {
                *released.entry(i).or_default() += heat;
            }
        }
        for (&i, ports) in &self.fixed {
            let r = &self.rows[i];
            let residual = r.sum * t[i] - r.off(t) - r.source - released.get(&i).unwrap_or(&0.);
            for &port in ports.keys() {
                *inward.entry(port).or_default() += residual / ports.len() as f64
            }
        }
        Balance { stored, inward }
    }
}
impl Mesh {
    pub fn sample(&self, t: &[f64], p: Point) -> Option<f64> {
        if t.len() != self.points.len() {
            return None;
        }
        for tri in &self.triangles {
            let [a, b, c] = tri.nodes.map(|i| self.points[i]);
            let area = cross(a, b, c);
            let weights = [
                cross(p, b, c) / area,
                cross(p, c, a) / area,
                cross(p, a, b) / area,
            ];
            if weights.iter().all(|&w| w >= -1e-10) {
                return Some(weights.iter().zip(tri.nodes).map(|(w, i)| w * t[i]).sum());
            }
        }
        None
    }
}
#[cfg(test)]
#[path = "fem_tests.rs"]
mod tests;

impl Mesh {
    /// Measure exposed portions only. Interfaces and covered sides have
    /// no external load, even if the original contour was much longer.
    pub fn lengths(&self) -> BTreeMap<Tag, f64> {
        let mut lengths = BTreeMap::new();
        for &([a, b], tag) in &self.boundary {
            *lengths.entry(tag).or_default() += dist(self.points[a], self.points[b]);
        }
        lengths
    }
}
impl Problem {
    pub fn apply_sides(&mut self, mesh: &Mesh, sides: &[(Boundary, bool)]) -> Result<(), String> {
        for (tag, length) in mesh.lengths() {
            let &(mut bc, total) = sides.get(tag as usize).ok_or("Missing side condition")?;
            if total {
                bc.flux /= length * self.thickness;
            }
            self.sides.insert(tag, bc);
        }
        Ok(())
    }
}

impl Model {
    /// Detect insulated components with a nonzero net source. Keep running
    /// transient cases even when no equilibrium exists.
    pub fn unbounded(&self) -> bool {
        let mut sources: Vec<_> = self.rows.iter().map(|r| r.source).collect();
        for &(_, i, q, p) in &self.driven {
            sources[i] += q * self.session.drives.profiles[p].settled();
        }
        let mut seen = vec![false; self.rows.len()];
        for seed in 0..seen.len() {
            if seen[seed] {
                continue;
            }
            let mut queue = vec![seed];
            let mut power = 0.;
            let mut sink = false;
            while let Some(i) = queue.pop() {
                if seen[i] {
                    continue;
                }
                seen[i] = true;
                let r = &self.rows[i];
                let conductance: f64 = r.neighbors.iter().map(|v| v.1).sum();
                sink |= self.fixed.contains_key(&i) || r.sum - conductance > 1e-12 * r.sum.abs();
                power += sources[i];
                queue.extend(r.neighbors.iter().filter(|v| v.1 != 0.).map(|v| v.0));
            }
            if !sink && power.abs() > 1e-12 {
                return true;
            }
        }
        false
    }
}

impl Model {
    pub(crate) fn equilibrium(&mut self, ctrl: &super::Control) -> Result<Balance, i32> {
        self.session.equilibrium(ctrl).map_err(|code| {
            if code > 0 {
                self.free[code as usize - 1] as i32 + 1
            } else {
                code
            }
        })?;
        for (&i, &t) in self.free.iter().zip(&self.session.t) {
            self.temperature[i] = t;
        }
        Ok(self.balance(&self.temperature, 0.))
    }
}

impl Model {
    pub(crate) fn stats(&self) -> [f64; 4] {
        let s = &self.session;
        [
            s.extrema[0],
            s.extrema[1],
            s.factor.builds as f64,
            s.peak_error,
        ]
    }
}

impl Model {
    pub(crate) fn set_cancel(&mut self, flag: std::sync::Arc<std::sync::atomic::AtomicBool>) {
        self.session.cancel = flag;
    }
}
