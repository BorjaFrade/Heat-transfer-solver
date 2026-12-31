//! Time-dependent boundary operators. Geometry and source weights are built
//! once. A change in the film coefficient affects only the diagonal.
use super::*;
use crate::{geometry::dist, mesh::Mesh};
use std::collections::BTreeMap;
#[derive(Deserialize)]
struct Law {
    name: String,
    kind: u8,
    value: f64,
    h: f64,
    q: f64,
    total: bool,
    temperature: Option<Profile>,
    film: Option<Profile>,
    flux: Option<Profile>,
}
#[derive(Deserialize)]
pub(crate) struct Spec {
    axes: BTreeMap<usize, [f64; 3]>,
    contacts: Vec<(usize, usize, f64)>,
    #[serde(skip)]
    joints: Vec<(usize, usize, f64, f64)>,
    laws: Vec<Law>,
    settings: fem::Integration,
    initial: f64,
    pub(crate) points: Vec<(usize, f64, Option<Profile>)>,
}
struct Wall {
    node: usize,
    law: usize,
    area: f64,
    resistance: f64,
}
struct Heat {
    node: usize,
    name: String,
    weight: f64,
    profile: Option<usize>,
}
pub(crate) struct System {
    spec: Spec,
    s: Session,
    walls: Vec<Wall>,
    heat: Vec<Heat>,
    profiles: Vec<Profile>,
    areas: Vec<f64>,
    capacity: Vec<f64>,
    diagonal: Vec<f64>,
    pins: Vec<Option<usize>>,
    balance: BTreeMap<String, f64>,
    steps: Vec<f64>,
    past: Vec<Vec<f64>>,
    next: f64,
}
impl Spec {
    fn k(&self, m: usize, d: usize, base: f64) -> f64 {
        self.axes.get(&m).map_or(base, |k| k[d])
    }
    fn rc(&self, a: usize, b: usize) -> f64 {
        self.contacts
            .iter()
            .find(|&&(x, y, _)| (x, y) == (a, b) || (x, y) == (b, a))
            .map_or(0., |t| t.2)
    }
    // Use the original edge incidence to assign each exposed edge to its
    // owning element. A vertex shared by three materials can have three copies.
    pub(crate) fn split(&mut self, m: &mut Mesh, p: &mut fem::Problem) {
        if self.contacts.is_empty() {
            return;
        }
        let mut edges: BTreeMap<[usize; 2], Vec<usize>> = BTreeMap::new();
        let mut copies: BTreeMap<usize, BTreeMap<Vec<Option<usize>>, usize>> = BTreeMap::new();
        let mut mapping = vec![];
        let mut columns = vec![];
        for (j, t) in m.triangles.iter_mut().enumerate() {
            let col: Vec<_> = (0..p.layers)
                .map(|z| {
                    p.slices
                        .get(z)
                        .map_or(Some(t.material), |l| l.cells[j].map(|x| x.1))
                })
                .collect();
            let original = t.nodes;
            for k in 0..3 {
                let mut e = [original[k], original[(k + 1) % 3]];
                e.sort();
                edges.entry(e).or_default().push(j);
                let i = original[k];
                let group = copies.entry(i).or_default();
                let id = if let Some(&v) = group.get(&col) {
                    v
                } else {
                    let v = if group.is_empty() {
                        i
                    } else {
                        m.points.push(m.points[i]);
                        m.points.len() - 1
                    };
                    group.insert(col.clone(), v);
                    v
                };
                t.nodes[k] = id;
            }
            mapping.push((original, t.nodes));
            columns.push(col);
        }
        let id =
            |j: usize, i: usize| mapping[j].1[mapping[j].0.iter().position(|&k| k == i).unwrap()];
        let remap = |edge: &mut [usize; 2], z: usize| {
            let mut key = *edge;
            key.sort();
            if let Some(&j) = edges
                .get(&key)
                .and_then(|js| js.iter().find(|&&j| columns[j][z].is_some()))
            {
                *edge = edge.map(|i| id(j, i));
            }
        };
        for (edge, _) in m.boundary.iter_mut().chain(&mut m.lines) {
            remap(edge, 0);
        }
        for (z, l) in p.slices.iter_mut().enumerate() {
            for (edge, _) in &mut l.boundary {
                remap(edge, z);
            }
        }
        let n = m.points.len();
        let dz = p.thickness / p.layers as f64;
        for ([a, b], js) in edges {
            let &[j, k] = js.as_slice() else { continue };
            for z in 0..p.layers {
                let (Some(x), Some(y)) = (columns[j][z], columns[k][z]) else {
                    continue;
                };
                let r = if x == y { 0. } else { self.rc(x, y) };
                for i in [a, b] {
                    let (u, v) = (id(j, i) + n * z, id(k, i) + n * z);
                    if u != v {
                        self.joints
                            .push((u, v, dist(m.points[a], m.points[b]) * dz / 2., r));
                    }
                }
            }
        }
    }
}
impl System {
    pub(crate) fn planar(
        spec: Spec,
        m: &Mesh,
        p: &fem::Problem,
        model: &fem::Model,
    ) -> Result<Self, String> {
        let n = m.points.len();
        let dz = p.thickness / p.layers as f64;
        let mut walls = vec![];
        for z in 0..p.layers {
            let layer = p.slices.get(z);
            for &([a, b], tag) in layer.map_or(&m.boundary, |s| &s.boundary) {
                for node in [a, b] {
                    walls.push(Wall {
                        node: node + n * z,
                        law: tag as usize,
                        area: dist(m.points[a], m.points[b]) * dz / 2.,
                        resistance: 0.,
                    });
                }
            }
            for (index, t) in m.triangles.iter().enumerate() {
                let Some((_, mat)) = layer.map_or(Some((t.region, t.material)), |l| l.cells[index])
                else {
                    continue;
                };
                let area = fem::element(t.nodes.map(|i| m.points[i]), 1.).0 / 3.;
                for f in 0..2 {
                    if (f == 0 && z == 0) || (f == 1 && z + 1 == p.layers) {
                        for i in t.nodes {
                            walls.push(Wall {
                                node: i + n * z,
                                law: spec.laws.len() - 2 + f,
                                area,
                                resistance: if p.layers == 1
                                    && spec.laws[spec.laws.len() - 2 + f].kind != 1
                                {
                                    0.
                                } else {
                                    dz / (2. * spec.k(mat, 2, p.materials[mat].0) * area)
                                },
                            });
                        }
                    }
                }
            }
        }
        let mut heat: Vec<_> = model
            .loads
            .iter()
            .map(|(port, i, q, _)| Heat {
                node: *i,
                name: format!("{port:?}"),
                weight: *q,
                profile: None,
            })
            .collect();
        heat.extend(model.driven.iter().map(|(port, i, q, j)| Heat {
            node: *i,
            name: format!("{port:?}"),
            weight: *q,
            profile: Some(*j),
        }));
        let mut spec = spec;
        for (&i, &v) in &p.fixed {
            if !spec.points.iter().any(|pt| pt.0 == i) {
                spec.points.push((i, v, None));
            }
        }
        // §5. Scatter the two directional contributions separately.
        let mut rows = model.rows.clone();
        for r in &mut rows {
            r.neighbors.clear();
            r.sum = 0.;
        }
        for z in 0..p.layers {
            for (j, t) in m.triangles.iter().enumerate() {
                let material = |z: usize| {
                    p.slices
                        .get(z)
                        .map_or(Some(t.material), |l| l.cells[j].map(|x| x.1))
                };
                let Some(mat) = material(z) else { continue };
                let xy = t.nodes.map(|i| m.points[i]);
                let area = fem::element(xy, 1.).0;
                let nodes = t.nodes.map(|i| i + n * z);
                let k = |m: usize, d| spec.k(m, d, p.materials[m].0);
                let b = |i: usize| xy[(i + 1) % 3][1] - xy[(i + 2) % 3][1];
                let c = |i: usize| xy[(i + 2) % 3][0] - xy[(i + 1) % 3][0];
                for u in 0..3 {
                    let v = (u + 1) % 3;
                    let g = -dz * (k(mat, 0) * b(u) * b(v) + k(mat, 1) * c(u) * c(v)) / (4. * area);
                    fem::connect(&mut rows, nodes[u], nodes[v], g);
                    if z > 0
                        && let Some(other) = material(z - 1)
                    {
                        let r = dz / 2. * (1. / k(mat, 2) + 1. / k(other, 2))
                            + if mat == other {
                                0.
                            } else {
                                spec.rc(mat, other)
                            };
                        fem::connect(&mut rows, nodes[u], nodes[u] - n, area / (3. * r));
                    }
                }
            }
        }
        for &(i, j, area, r) in &spec.joints {
            fem::connect(&mut rows, i, j, area / r.max(1e-12));
        }
        Self::new(
            spec,
            rows,
            walls,
            heat,
            p.profiles.clone(),
            [n, 1, p.layers],
        )
    }
    fn new(
        mut spec: Spec,
        rows: Vec<Cell>,
        walls: Vec<Wall>,
        heat: Vec<Heat>,
        mut profiles: Vec<Profile>,
        dims: [usize; 3],
    ) -> Result<Self, String> {
        let n = rows.len();
        let mut pins = vec![None; n];
        let mut areas = vec![0.; spec.laws.len()];
        for w in &walls {
            areas[w.law] += w.area;
            if spec.laws[w.law].kind == 1 && w.resistance == 0. {
                pins[w.node] = Some(w.law);
            }
        }
        for (i, value, temperature) in spec.points.drain(..) {
            pins[i] = Some(spec.laws.len());
            spec.laws.push(Law {
                name: format!("FixedPoint({i})"),
                kind: 1,
                value,
                h: 0.,
                q: 0.,
                total: false,
                temperature,
                film: None,
                flux: None,
            });
        }
        let mut initial = vec![spec.initial; n];
        for (i, pin) in pins.iter().enumerate() {
            if let Some(j) = pin {
                let l = &spec.laws[*j];
                initial[i] = l.temperature.as_ref().map_or(l.value, |p| p.at(0., false));
            }
        }
        for l in &spec.laws {
            profiles.extend(
                [&l.temperature, &l.film, &l.flux]
                    .into_iter()
                    .flatten()
                    .cloned(),
            );
        }
        if !profiles.iter().all(Profile::valid) {
            return Err("Invalid time table".into());
        }
        let capacity = rows.iter().map(|r| r.mass).collect();
        let diagonal = rows.iter().map(|r| r.sum).collect();
        let mut config = spec.settings.clone();
        config.order = 1;
        if config.method == "Automatic" && spec.laws.iter().any(|l| l.film.is_some()) {
            config.method = "CG".into();
        }
        let s = config
            .start(
                rows,
                initial,
                vec![],
                f64::INFINITY,
                dims,
                Drives::default(),
            )
            .ok_or("Invalid solver settings")?;
        let mut sys = Self {
            spec,
            s,
            walls,
            heat,
            profiles,
            areas,
            capacity,
            diagonal,
            pins,
            balance: Default::default(),
            steps: vec![],
            past: vec![],
            next: 0.,
        };
        sys.assemble(0., false);
        let limit = sys
            .s
            .rows
            .iter()
            .enumerate()
            .filter(|(i, r)| sys.pins[*i].is_none() && r.sum > 0.)
            .map(|(i, r)| sys.capacity[i] / r.sum)
            .fold(f64::INFINITY, f64::min);
        sys.next = if sys.spec.settings.dt > 0. {
            sys.spec.settings.dt
        } else if limit.is_finite() {
            0.5 * limit
        } else {
            0.01
        };
        Ok(sys)
    }
    fn assemble(&mut self, time: f64, before: bool) {
        let values: Vec<_> = self.profiles.iter().map(|p| p.at(time, before)).collect();
        for (i, r) in self.s.rows.iter_mut().enumerate() {
            r.source = 0.;
            r.sum = self.diagonal[i];
        }
        self.balance.clear();
        for h in &self.heat {
            let q = h.weight * h.profile.map_or(1., |j| values[j]);
            self.s.rows[h.node].source += q;
            *self.balance.entry(h.name.clone()).or_default() += q;
        }
        for w in &self.walls {
            let l = &self.spec.laws[w.law];
            let r = &mut self.s.rows[w.node];
            let v = l
                .temperature
                .as_ref()
                .map_or(l.value, |p| p.at(time, before));
            let h = l.film.as_ref().map_or(l.h, |p| p.at(time, before));
            let g = match l.kind {
                1 if w.resistance > 0. => 1. / w.resistance,
                2 if h * w.area > 0. => 1. / (w.resistance + 1. / (h * w.area)),
                _ => 0.,
            };
            let q = l.flux.as_ref().map_or(l.q, |p| p.at(time, before)) * w.area
                / if l.total { self.areas[w.law] } else { 1. };
            r.sum += g;
            r.source += g * v + q;
        }
    }
    // Differentiate the interpolation polynomial at its newest node (§6).
    fn weights(&self, h: f64) -> Vec<f64> {
        let mut x = vec![0., -h];
        for d in self
            .steps
            .iter()
            .take(self.spec.settings.order.min(3).saturating_sub(1) as usize)
        {
            x.push(x.last().unwrap() - d);
        }
        let mut a = vec![0.; x.len()];
        for i in 1..x.len() {
            a[i] = 1. / x[i];
            for j in 1..x.len() {
                if i != j {
                    a[i] *= -x[j] / (x[i] - x[j]);
                }
            }
            a[0] -= a[i];
        }
        a
    }
    fn advance(&mut self, instant: Option<f64>) -> bool {
        let steady = instant.is_some();
        let explicit = !steady && self.spec.settings.order == 0;
        let mut h = self.next;
        let start = self.s.time;
        if self.s.end > 0. {
            h = h.min(self.s.end - start);
        }
        for p in &self.profiles {
            h = h.min(p.next(start) - start);
        }
        if !steady && start + h <= start {
            return false;
        }
        let end = instant.unwrap_or(start + h);
        let time = if explicit { start } else { end };
        let before = !explicit && !steady;
        let a = if steady { vec![0.] } else { self.weights(h) };
        self.assemble(time, before);
        let s = &mut self.s;
        let mut t = s.t.clone();
        for (i, pin) in self.pins.iter().enumerate() {
            if let Some(j) = pin {
                let l = &self.spec.laws[*j];
                t[i] = l
                    .temperature
                    .as_ref()
                    .map_or(l.value, |p| p.at(time, before));
            }
        }
        let mut removed = vec![];
        let mut anchored = false;
        for (i, r) in s.rows.iter_mut().enumerate() {
            r.pinned = self.capacity[i] == 0. || self.pins[i].is_some();
            anchored |= self.pins[i].is_some() || r.sum > self.diagonal[i];
            r.mass = self.capacity[i] * a[0];
            let history: f64 = (2..a.len())
                .map(|j| a[j] * (self.past[j - 2][i] - s.t[i]))
                .sum();
            s.rhs[i] = if r.pinned {
                0.
            } else {
                r.source + r.off(&t) - r.sum * t[i] - self.capacity[i] * history
            };
            if !explicit {
                r.neighbors.retain(|&(j, g)| {
                    if r.pinned || self.pins[j].is_some() {
                        removed.push((i, j, g));
                        false
                    } else {
                        true
                    }
                });
            }
        }
        if steady && !anchored {
            return false;
        }
        if explicit {
            for (i, d) in s.work.iter_mut().enumerate() {
                *d = if s.rows[i].pinned {
                    0.
                } else {
                    s.rhs[i] / s.rows[i].mass
                };
            }
        } else {
            extern "C" fn ignore(_: usize) {}
            let flag = s.cancel.clone();
            let ok = if s.method == "CG" {
                s.conjugate_gradient(
                    1.,
                    Some(&Control {
                        flag: &flag,
                        report_fn: ignore,
                    }),
                )
            } else {
                if self.spec.laws.iter().any(|l| l.film.is_some()) || s.weights.0 != a[0] {
                    s.factor = Default::default();
                }
                s.weights.0 = a[0];
                s.work.copy_from_slice(&s.rhs);
                s.factor
                    .solve(&s.rows, 1., &s.method, &mut s.work)
                    .is_some()
            };
            for (i, j, g) in removed {
                s.rows[i].neighbors.push((j, g));
            }
            if !ok {
                return false;
            }
        }
        let mut stored = 0.;
        s.rate = 0.;
        for (i, d) in s.work.iter().enumerate() {
            if !d.is_finite() {
                return false;
            }
            if !s.rows[i].pinned {
                stored += self.capacity[i]
                    * (a[0] * d
                        + (2..a.len())
                            .map(|j| a[j] * (self.past[j - 2][i] - s.t[i]))
                            .sum::<f64>());
                s.rate = s.rate.max(d.abs() / h);
                if !explicit {
                    t[i] += d;
                }
            }
        }
        for w in &self.walls {
            let l = &self.spec.laws[w.law];
            let v = l
                .temperature
                .as_ref()
                .map_or(l.value, |p| p.at(time, before));
            let h = l.film.as_ref().map_or(l.h, |p| p.at(time, before));
            let g = match l.kind {
                1 if w.resistance > 0. => 1. / w.resistance,
                2 if h * w.area > 0. => 1. / (w.resistance + 1. / (h * w.area)),
                _ => 0.,
            };
            let q = l.flux.as_ref().map_or(l.q, |p| p.at(time, before)) * w.area
                / if l.total { self.areas[w.law] } else { 1. };
            *self.balance.entry(l.name.clone()).or_default() += q + g * (v - t[w.node]);
        }
        for (i, pin) in self.pins.iter().enumerate() {
            if let Some(j) = pin {
                let r = &s.rows[i];
                *self
                    .balance
                    .entry(self.spec.laws[*j].name.clone())
                    .or_default() += r.sum * t[i] - r.off(&t) - r.source;
            }
        }
        self.balance.insert("Stored".into(), stored);
        if explicit {
            for (i, d) in s.work.iter().enumerate() {
                t[i] += d;
            }
        }
        if t.iter().any(|v| !v.is_finite()) {
            return false;
        }
        self.past.insert(0, std::mem::replace(&mut s.t, t));
        self.past.truncate(2);
        self.steps.insert(0, h);
        self.steps.truncate(2);
        s.time = end;
        if self.spec.settings.dt == 0. && !explicit {
            self.next = (h * 1.35).min(1e6);
        } else if self.spec.settings.dt > 0. {
            self.next = (h * 1.5).min(self.spec.settings.dt);
        }
        if self.profiles.iter().any(|p| p.jumps(end)) {
            self.next = h / 4.;
            self.past.clear();
            self.steps.clear();
        }
        true
    }
}
#[derive(Deserialize)]
struct Cells {
    spec: Spec,
    input: Input,
    projection: Option<Vec<(usize, usize, f64)>>,
    ids: Vec<usize>,
    regions: Vec<i32>,
    materials: Vec<(f64, f64)>,
    sources: Vec<(i32, f64, bool, Option<Profile>)>,
}
impl Cells {
    fn build(self) -> Option<System> {
        let projection: BTreeMap<_, _> = self
            .projection
            .unwrap_or_default()
            .into_iter()
            .map(|(i, d, f)| ((i, d), f))
            .collect();
        let d = self.input;
        let [nx, ny, nz] = d.dims;
        let n = nx.checked_mul(ny)?.checked_mul(nz)?;
        if n != self.ids.len() {
            return None;
        }
        let mut rows = vec![Cell::default(); n];
        let mut walls = vec![];
        let mut heat = vec![];
        let mut profiles = vec![];
        for i in 0..n {
            let (k, c) = self.materials[self.ids[i]];
            if k == 0. {
                continue;
            }
            let (v, areas) = d.metric(i % nx);
            rows[i].mass = c * v;
            for (dir, area) in areas.into_iter().enumerate() {
                if area == 0. {
                    continue;
                }
                let axis = dir / 2;
                let k = self.spec.k(self.ids[i], axis, k);
                let stride = [1, nx, nx * ny][axis];
                let pos = i / stride % d.dims[axis];
                let low = dir % 2 == 0;
                let face = d.radius + (pos + usize::from(!low)) as f64 * d.dx;
                let half = |k: f64, inside: bool| {
                    let center = face + if inside { -0.5 * d.dx } else { 0.5 * d.dx };
                    match d.geometry.as_str() {
                        "Cylinder" => (0.5 * d.dx / face.min(center)).ln_1p() / (2. * PI * k),
                        "Sphere" => 0.5 * d.dx / (4. * PI * k * face * center),
                        _ => 0.5 * d.spacing.map_or(d.dx, |s| s[axis]) / (k * area),
                    }
                };
                if (low && pos == 0) || (!low && pos + 1 == d.dims[axis]) {
                    if d.surface.is_none() {
                        walls.push(Wall {
                            node: i,
                            law: dir,
                            area,
                            resistance: half(k, !low),
                        });
                    }
                } else if !low {
                    let j = i + stride;
                    let other = self
                        .spec
                        .k(self.ids[j], axis, self.materials[self.ids[j]].0);
                    if other > 0. {
                        let rc = if d.surface.is_some() {
                            if self.regions[i] == self.regions[j] {
                                0.
                            } else {
                                self.spec
                                    .rc(self.regions[i] as usize, self.regions[j] as usize)
                            }
                        } else if self.ids[i] != self.ids[j] {
                            self.spec.rc(self.ids[i], self.ids[j])
                        } else {
                            0.
                        };
                        let f = projection.get(&(i, dir)).copied().unwrap_or(1.);
                        if rc == 0. || f > 0. {
                            let r = if rc == 0. { 0. } else { rc / (f * area) };
                            fem::connect(
                                &mut rows,
                                i,
                                j,
                                1. / (half(k, true) + r + half(other, false)),
                            );
                        }
                    }
                }
            }
        }
        if let Some(surface) = &d.surface {
            for &(i, dir, law, f) in &surface.faces {
                let area = d.metric(i % nx).1[dir];
                walls.push(Wall {
                    node: i,
                    law,
                    area: area * f,
                    resistance: d.dx
                        / (2.
                            * self
                                .spec
                                .k(self.ids[i], dir / 2, self.materials[self.ids[i]].0)
                            * area),
                });
            }
            for &(p, watts) in &surface.points {
                let h = d.dx;
                let x = p.map(|a| a / h - 0.5);
                let mut weights = Vec::new();
                for mask in 0..8 {
                    let mut w = 1.;
                    let mut index = 0;
                    for a in 0..3 {
                        let j = x[a].floor() + ((mask >> a) & 1) as f64;
                        if j < 0. || j >= d.dims[a] as f64 {
                            w = 0.;
                            break;
                        }
                        index += j as usize * [1, nx, nx * ny][a];
                        w *= 1. - (x[a] - j).abs();
                    }
                    if w > 0. && self.materials[self.ids[index]].0 > 0. {
                        weights.push((index, w));
                    }
                }
                let sum: f64 = weights.iter().map(|p| p.1).sum();
                if sum <= 0. {
                    return None;
                }
                for (i, w) in weights {
                    heat.push(Heat {
                        node: i,
                        name: "Point".into(),
                        weight: watts * w / sum,
                        profile: None,
                    });
                }
            }
        }
        for (region, power, total, law) in self.sources {
            let active = |i: usize| self.ids[i] != 3 && (region < 0 || self.regions[i] == region);
            let volume: f64 = (0..n)
                .filter(|&i| active(i))
                .map(|i| d.metric(i % nx).0)
                .sum();
            let profile = law.map(|p| {
                profiles.push(p);
                profiles.len() - 1
            });
            for i in (0..n).filter(|&i| active(i)) {
                heat.push(Heat {
                    node: i,
                    name: format!("Region({region})"),
                    weight: d.metric(i % nx).0 * if profile.is_some() { 1. } else { power }
                        / if total { volume } else { 1. },
                    profile,
                });
            }
        }
        System::new(self.spec, rows, walls, heat, profiles, d.dims).ok()
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_system(data: *const u8, len: usize) -> *mut System {
    std::panic::catch_unwind(|| {
        let c: Cells =
            serde_json::from_slice(unsafe { std::slice::from_raw_parts(data, len) }).ok()?;
        c.build().map(|s| Box::into_raw(Box::new(s)))
    })
    .ok()
    .flatten()
    .unwrap_or_default()
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_advance(
    ptr: *mut System,
    flag: *const AtomicBool,
    instant: f64,
    state: *mut f64,
) -> bool {
    std::panic::catch_unwind(|| unsafe {
        let x = &mut *ptr;
        x.s.cancel = share_flag(flag);
        if !x.advance((instant >= 0.).then_some(instant)) {
            return false;
        }
        *state = x.s.time;
        *state.add(1) = x.s.rate;
        *state.add(2) = x.next;
        true
    })
    .unwrap_or(false)
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_result(
    ptr: *const System,
    t: *mut f64,
    n: usize,
    out: *mut u8,
    len: usize,
) -> usize {
    std::panic::catch_unwind(|| unsafe {
        let x = &*ptr;
        if x.s.t.len() != n {
            return 0;
        }
        let data = serde_json::to_vec(&x.balance).unwrap();
        if len >= data.len() {
            std::ptr::copy_nonoverlapping(data.as_ptr(), out, data.len());
            std::ptr::copy_nonoverlapping(x.s.t.as_ptr(), t, n);
        }
        data.len()
    })
    .unwrap_or(0)
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_drop_system(ptr: *mut System) {
    unsafe { drop(Box::from_raw(ptr)) }
}
