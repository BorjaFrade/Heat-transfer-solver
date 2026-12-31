//! Time-dependent boundary operators. Geometry and source weights are built
//! once. A change in the film coefficient affects only the diagonal.
use super::*;
use crate::{geometry::dist, mesh::Mesh};
use std::collections::BTreeMap;
#[derive(Deserialize)]
struct Law {
    epsilon: f64,
    env: f64,
    surroundings: Option<Profile>,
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
    properties: BTreeMap<usize, Property>,
    tol: f64,
    limit: usize,
    #[serde(skip)]
    variable: Variable,
    axes: BTreeMap<usize, [f64; 3]>,
    contacts: Vec<(usize, usize, f64)>,
    #[serde(skip)]
    copies: Vec<(usize, usize)>,
    #[serde(skip)]
    joints: Vec<(usize, usize, f64, f64)>,
    laws: Vec<Law>,
    settings: fem::Integration,
    initial: f64,
    pub(crate) points: Vec<(usize, f64, Option<Profile>)>,
}
#[derive(Deserialize)]
struct Property {
    k: Option<Vec<[f64; 2]>>,
    c: Option<Vec<[f64; 2]>>,
    base: f64,
    rho: f64,
    capacity: f64,
}
// Exact integral of a piecewise linear table, including constant tails.
fn curve(rows: &[[f64; 2]], t: f64) -> (f64, f64) {
    let [mut x, mut y] = rows[0];
    let mut area = 0.;
    if t <= x {
        return (y, (t - x) * y);
    }
    for &[b, v] in &rows[1..] {
        if t <= b {
            let q = y + (v - y) * (t - x) / (b - x);
            return (q, area + (q + y) * (t - x) / 2.);
        }
        area += (b - x) * (v + y) / 2.;
        x = b;
        y = v;
    }
    (y, area + (t - x) * y)
}
enum Link {
    Triangle([usize; 3], usize, usize, f64),
    Series(usize, usize, usize, usize, f64, f64, f64),
}
#[derive(Default)]
struct Variable {
    parts: Vec<Vec<(usize, f64)>>,
    links: Vec<(Link, f64)>,
}
impl Variable {
    fn add(&mut self, s: &Spec, i: usize, m: usize, v: f64) {
        if s.properties.contains_key(&m) {
            self.parts[i].push((m, v));
        }
    }
    fn storage(&self, s: &Spec, i: usize, base: f64, t: f64, old: f64) -> (f64, f64) {
        let mut mass = base;
        let mut delta = base * (t - old);
        for &(m, v) in &self.parts[i] {
            let p = &s.properties[&m];
            if let Some(c) = &p.c {
                let (cp, h) = curve(c, t);
                mass += v * (p.rho * cp - p.capacity);
                delta += v * (p.rho * (h - curve(c, old).1) - p.capacity * (t - old));
            }
        }
        (mass, delta)
    }
}
impl Spec {
    fn scale(&self, m: usize, t: f64) -> f64 {
        self.properties
            .get(&m)
            .and_then(|p| p.k.as_ref().map(|k| curve(k, t).0 / p.base))
            .unwrap_or(1.)
    }
    fn nonlinear(&self) -> bool {
        !self.properties.is_empty() || self.laws.iter().any(|l| l.epsilon > 0.)
    }
}
// A small grey surface exchanges with a large isothermal environment.
// Positive rates enter the body. The half cell carries the sum of all rates.
#[derive(Default)]
struct Film {
    air: f64,
    h: f64,
    flux: f64,
    intercept: f64,
    slope: f64,
}
impl Film {
    fn linear(&self, r: f64) -> (f64, f64) {
        let scale = 1. + r * (self.h + self.slope);
        (
            (self.flux + self.h * self.air + self.intercept) / scale,
            (self.h + self.slope) / scale,
        )
    }
}
impl Law {
    fn boundary(&self, w: &Wall, total: f64, t: f64, time: f64, before: bool, semi: bool) -> Film {
        let air = self
            .temperature
            .as_ref()
            .map_or(self.value, |p| p.at(time, before));
        let h = if self.kind == 2 {
            w.area * self.film.as_ref().map_or(self.h, |p| p.at(time, before))
        } else {
            0.
        };
        let flux = self.flux.as_ref().map_or(self.q, |p| p.at(time, before)) * w.area
            / if self.total { total } else { 1. };
        let mut f = Film {
            air,
            h,
            flux,
            ..Default::default()
        };
        if self.kind == 1 {
            if w.resistance > 0. {
                f.h = 1. / w.resistance;
            }
            return f;
        }
        let env = self
            .surroundings
            .as_ref()
            .map_or(self.env, |p| p.at(time, before));
        let a = self.epsilon * 5.670374419e-8 * w.area;
        if a == 0. {
            return f;
        }
        let kelvin = env + 273.15;
        let radiation = |ts: f64| a * (kelvin.powi(4) - (ts + 273.15).powi(4));
        let mut ts = t;
        if w.resistance > 0. {
            let mut lo = -273.15;
            let mut hi = t.max(env).max(air).max(0.) + w.resistance * flux.max(0.);
            for _ in 0..64 {
                ts = (hi + lo) / 2.;
                if ts - t > w.resistance * (flux + h * (air - ts) + radiation(ts)) {
                    hi = ts;
                } else {
                    lo = ts;
                }
            }
        }
        let k = ts + 273.15;
        f.slope = if semi {
            a * (k * k + kelvin * kelvin) * (k + kelvin)
        } else {
            4. * a * k.powi(3)
        };
        f.intercept = radiation(ts) + f.slope * ts;
        f
    }
}
struct Wall {
    mat: usize,
    base_r: f64,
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
    films: Vec<Film>,
    balance: BTreeMap<String, f64>,
    steps: Vec<f64>,
    past: Vec<Vec<f64>>,
    next: f64,
    iterations: usize,
    outside: bool,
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
                        mat: usize::MAX,
                        base_r: 0.,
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
                                mat,
                                base_r: 0.,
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
        // A layered mesh shares its XY indexing across slices. Identify
        // duplicate unknowns exactly in slices with perfect contact.
        let mut alias: Vec<_> = (0..rows.len()).collect();
        fn root(a: &[usize], mut i: usize) -> usize {
            while a[i] != i {
                i = a[i];
            }
            i
        }
        for &(i, j, _, r) in &spec.joints {
            if r == 0. {
                let (u, v) = (root(&alias, i), root(&alias, j));
                alias[u.max(v)] = u.min(v);
            }
        }
        for i in 0..rows.len() {
            let j = root(&alias, i);
            alias[i] = j;
            if i != j {
                rows[j].mass += rows[i].mass;
                rows[i].mass = 0.;
            }
        }
        for w in &mut walls {
            w.node = alias[w.node];
        }
        for h in &mut heat {
            h.node = alias[h.node];
        }
        for pt in &mut spec.points {
            pt.0 = alias[pt.0];
        }
        spec.copies = alias
            .iter()
            .enumerate()
            .filter_map(|(i, &j)| (i != j).then_some((i, j)))
            .collect();

        let mut variable = Variable {
            parts: vec![vec![]; rows.len()],
            ..Default::default()
        };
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
                let nodes = t.nodes.map(|i| alias[i + n * z]);
                let k = |m: usize, d| spec.k(m, d, p.materials[m].0);
                let b = |i: usize| xy[(i + 1) % 3][1] - xy[(i + 2) % 3][1];
                let c = |i: usize| xy[(i + 2) % 3][0] - xy[(i + 1) % 3][0];
                for u in 0..3 {
                    let v = (u + 1) % 3;
                    let g = -dz * (k(mat, 0) * b(u) * b(v) + k(mat, 1) * c(u) * c(v)) / (4. * area);
                    variable.add(&spec, nodes[u], mat, area * dz / 3.);
                    if spec.properties.contains_key(&mat) {
                        variable.links.push((Link::Triangle(nodes, u, mat, g), g));
                    }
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
                        if spec.properties.contains_key(&mat)
                            || spec.properties.contains_key(&other)
                        {
                            variable.links.push((
                                Link::Series(
                                    nodes[u],
                                    alias[t.nodes[u] + n * (z - 1)],
                                    mat,
                                    other,
                                    1.5 * dz / (area * k(mat, 2)),
                                    1.5 * dz / (area * k(other, 2)),
                                    3. * spec.rc(mat, other) / area,
                                ),
                                area / (3. * r),
                            ));
                        }
                        fem::connect(
                            &mut rows,
                            nodes[u],
                            alias[t.nodes[u] + n * (z - 1)],
                            area / (3. * r),
                        );
                    }
                }
            }
        }
        for &(i, j, area, r) in &spec.joints {
            if r > 0. && alias[i] != alias[j] {
                fem::connect(&mut rows, alias[i], alias[j], area / r);
            }
        }
        spec.variable = variable;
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
                epsilon: 0.,
                env: 20.,
                surroundings: None,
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
                [&l.temperature, &l.film, &l.flux, &l.surroundings]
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
            films: vec![],
            balance: Default::default(),
            steps: vec![],
            past: vec![],
            next: 0.,
            iterations: 0,
            outside: false,
        };
        for w in &mut sys.walls {
            w.base_r = w.resistance;
        }
        sys.assemble(0., false, &sys.s.t.clone());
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
    pub(crate) fn proposed(&self) -> f64 {
        self.next
    }
    pub(crate) fn anchored(&self) -> bool {
        self.pins.iter().any(Option::is_some)
            || self.walls.iter().any(|w| {
                let l = &self.spec.laws[w.law];
                w.area > 0. && (l.kind != 0 || l.epsilon > 0.)
            })
    }
    fn assemble(&mut self, time: f64, before: bool, t: &[f64]) {
        let variable = std::mem::take(&mut self.spec.variable.links);
        let mut links = variable;
        for (link, prev) in &mut links {
            let (i, j, g) = match *link {
                Link::Triangle(nodes, u, m, g) => (
                    nodes[u],
                    nodes[(u + 1) % 3],
                    g * self
                        .spec
                        .scale(m, nodes.iter().map(|&i| t[i]).sum::<f64>() / 3.),
                ),
                Link::Series(i, j, a, b, x, y, r) => (
                    i,
                    j,
                    1. / (x / self.spec.scale(a, t[i]) + y / self.spec.scale(b, t[j]) + r),
                ),
            };
            let delta = g - *prev;
            *prev = g;
            fem::connect(&mut self.s.rows, i, j, delta);
            self.diagonal[i] += delta;
            self.diagonal[j] += delta;
        }
        self.spec.variable.links = links;
        for w in &mut self.walls {
            w.resistance = w.base_r / self.spec.scale(w.mat, t[w.node]);
        }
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
        self.films.clear();
        for w in &self.walls {
            let l = &self.spec.laws[w.law];
            let f = l.boundary(
                w,
                self.areas[w.law],
                t[w.node],
                time,
                before,
                self.spec.settings.order == 4,
            );
            let (q, g) = f.linear(if l.kind == 1 { 0. } else { w.resistance });
            let row = &mut self.s.rows[w.node];
            row.sum += g;
            row.source += q;
            self.films.push(f);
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
    // §6. Two extrapolated Euler levels start BDF3. Combine enthalpies
    // and their corresponding integrated rates with identical weights.
    fn startup(&mut self, h: f64) -> bool {
        let start = self.s.time;
        let old = self.s.t.clone();
        let past = self.past.clone();
        let steps = self.steps.clone();
        self.spec.settings.order = 1;
        let result = (|| {
            self.next = h;
            if !self.trial(None) {
                return false;
            }
            let full = self.s.t.clone();
            let full_rates = self.balance.clone();
            self.s.t.clone_from(&old);
            self.s.time = start;
            self.next = h / 2.;
            if !self.trial(None) {
                return false;
            }
            let half_rates = self.balance.clone();
            self.next = h / 2.;
            if !self.trial(None) {
                return false;
            }
            for (name, q) in half_rates {
                *self.balance.entry(name).or_default() += q;
            }
            for (name, q) in full_rates {
                *self.balance.entry(name).or_default() -= q;
            }
            self.s.rate = 0.;
            for (i, t) in self.s.t.iter_mut().enumerate() {
                if self.capacity[i] == 0. || self.pins[i].is_some() {
                    continue;
                }
                let energy = |v| {
                    self.spec
                        .variable
                        .storage(&self.spec, i, self.capacity[i], v, old[i])
                };
                let target = 2. * energy(*t).1 - energy(full[i]).1;
                for _ in 0..32 {
                    let (mass, dh) = energy(*t);
                    let fix = (target - dh) / mass;
                    *t += fix;
                    if fix.abs() < self.spec.tol {
                        break;
                    }
                }
                if !t.is_finite() || *t < -273.15 {
                    return false;
                }
                self.s.rate = self.s.rate.max((*t - old[i]).abs() / h);
            }
            true
        })();
        self.spec.settings.order = 3;
        self.steps = steps;
        self.past = past;
        self.next = h;
        if !result {
            self.s.time = start;
            self.s.t = old;
            return false;
        }
        self.s.time = start + h;
        for &(i, j) in &self.spec.copies {
            self.s.t[i] = self.s.t[j];
        }
        self.past.insert(0, old);
        self.steps.insert(0, h);
        self.adjust(h);
        true
    }
    // Rate of each free unknown on the current field.
    fn slope(&mut self) -> Vec<f64> {
        let t = self.s.t.clone();
        self.assemble(self.s.time, false, &t);
        let slope = |(i, r): (usize, &Cell)| {
            if self.pins[i].is_some() || self.capacity[i] == 0. {
                return 0.;
            }
            let mass = self
                .spec
                .variable
                .storage(&self.spec, i, self.capacity[i], t[i], t[i])
                .0;
            (r.source + r.off(&t) - r.sum * t[i]) / mass
        };
        self.s.rows.iter().enumerate().map(slope).collect()
    }
    // Automatic steps measure the error of each trial and repeat it with a
    // shorter step when it is too large.
    fn advance(&mut self, instant: Option<f64>) -> bool {
        if instant.is_some() || self.spec.settings.dt > 0. {
            return self.attempt(instant);
        }
        let explicit = self.spec.settings.order == 0;
        let old = self.s.t.clone();
        let time = self.s.time;
        let past = self.past.clone();
        let steps = self.steps.clone();
        let outside = self.outside;
        // Without history, compare with the rate at the start of the step.
        let before = if let Some(last) = past.first() {
            let h = steps[0];
            old.iter().zip(last).map(|(a, b)| (a - b) / h).collect()
        } else {
            self.slope()
        };
        let accuracy = self.spec.settings.accuracy;
        if explicit && steps.is_empty() {
            // The first explicit step follows that rate exactly, so it can
            // only be bounded beforehand.
            let peak = before.iter().fold(0., |m: f64, r| m.max(r.abs()));
            if peak > 0. {
                self.next = self.next.min(10. * accuracy / peak);
            }
        }
        loop {
            if !self.attempt(None) {
                return false;
            }
            let h = self.steps.first().copied().unwrap_or(self.s.time - time);
            // Prescribed temperatures follow their own law.
            let error = (0..old.len())
                .filter(|&i| self.pins[i].is_none() && self.capacity[i] > 0.)
                .map(|i| 0.5 * (self.s.t[i] - old[i] - h * before[i]).abs())
                .fold(0., f64::max);
            let ratio = 0.9 * (accuracy / error).sqrt();
            if error > accuracy && time + 0.2 * h > time {
                self.s.t.clone_from(&old);
                self.s.time = time;
                self.past.clone_from(&past);
                self.steps.clone_from(&steps);
                self.outside = outside;
                self.next = h * ratio.max(0.1);
                continue;
            }
            if !self.steps.is_empty() {
                self.next = (h * ratio.min(1.35)).min(1e6);
            }
            return true;
        }
    }
    fn attempt(&mut self, instant: Option<f64>) -> bool {
        for _ in 0..=8 {
            if self.trial(instant) {
                return true;
            }
            if instant.is_some() || self.s.cancel.load(Ordering::Relaxed) {
                break;
            }
            self.next *= 0.5;
        }
        false
    }
    fn trial(&mut self, instant: Option<f64>) -> bool {
        let steady = instant.is_some();
        let explicit = !steady && self.spec.settings.order == 0;
        let mut h = self.next;
        if explicit {
            self.assemble(self.s.time, false, &self.s.t.clone());
            for (i, r) in self.s.rows.iter().enumerate() {
                if self.pins[i].is_none() && r.sum > 0. {
                    let v = self.s.t[i];
                    let mass = self
                        .spec
                        .variable
                        .storage(&self.spec, i, self.capacity[i], v, v)
                        .0;
                    h = h.min(0.9 * mass / r.sum);
                }
            }
        }
        let start = self.s.time;
        if steady {
            h = 1.;
        }
        if self.s.end > 0. && !steady {
            h = h.min(self.s.end - start);
        }
        for p in &self.profiles {
            if steady {
                break;
            }
            h = h.min(p.next(start) - start);
            if self.spec.settings.dt == 0. {
                h = h.min(p.stride(start));
            }
        }
        // Rounding can leave a sliver before the end or a corner of a table.
        // Take it with this step and arrive at the exact time.
        let mut stop = None;
        if !steady {
            let corners = self.profiles.iter().map(|p| p.next(start));
            let last = (self.s.end > 0.).then_some(self.s.end);
            stop = corners
                .chain(last)
                .find(|s| (s - start - h).abs() <= 1e-9 * h.max(1e-6 * s.min(1e10)));
            if let Some(s) = stop {
                h = s - start;
            }
        }
        if !steady && start + h <= start {
            return false;
        }
        if !steady && self.spec.settings.order == 3 && self.steps.len() < 2 {
            return self.startup(h);
        }
        let end = instant.or(stop).unwrap_or(start + h);
        let time = if explicit { start } else { end };
        let before = !explicit && !steady;
        let semi = !steady && self.spec.settings.order == 4;
        let a = if steady {
            vec![0.]
        } else if semi {
            vec![1. / h, -1. / h]
        } else {
            self.weights(h)
        };
        let mut t = self.s.t.clone();
        let nonlinear = self.spec.nonlinear();
        let mut last = f64::INFINITY;
        self.iterations = 0;
        loop {
            self.iterations += 1;
            if self.iterations > self.spec.limit || self.s.cancel.load(Ordering::Relaxed) {
                return false;
            }
            self.assemble(time, before, &t);
            let spec = &self.spec;
            let energy = |i: usize, v: f64, old: f64| {
                spec.variable.storage(spec, i, self.capacity[i], v, old)
            };
            let s = &mut self.s;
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
            if steady {
                // Every disconnected component needs its own reference.
                let mut seen = vec![false; s.rows.len()];
                for seed in 0..s.rows.len() {
                    if seen[seed] || self.capacity[seed] == 0. {
                        continue;
                    }
                    let mut todo = vec![seed];
                    let mut anchored = false;
                    while let Some(i) = todo.pop() {
                        if std::mem::replace(&mut seen[i], true) {
                            continue;
                        }
                        let r = &s.rows[i];
                        anchored |= self.pins[i].is_some() || r.sum > self.diagonal[i];
                        for &(j, g) in &r.neighbors {
                            if g != 0. && !seen[j] {
                                todo.push(j);
                            }
                        }
                    }
                    if !anchored {
                        return false;
                    }
                }
            }
            for (i, r) in s.rows.iter_mut().enumerate() {
                r.pinned = self.capacity[i] == 0. || self.pins[i].is_some();

                let (mass, delta) = energy(i, t[i], s.t[i]);
                r.mass = mass * a[0];
                let history: f64 = (2..a.len())
                    .map(|j| a[j] * energy(i, self.past[j - 2][i], s.t[i]).1)
                    .sum();
                s.rhs[i] = if r.pinned {
                    0.
                } else {
                    r.source + r.off(&t) - r.sum * t[i] - history - a[0] * delta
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

            if explicit {
                for (i, d) in s.work.iter_mut().enumerate() {
                    *d = if s.rows[i].pinned {
                        0.
                    } else {
                        let mut delta = s.rhs[i] / s.rows[i].mass;
                        for _ in 0..32 {
                            let (mass, dh) = energy(i, s.t[i] + delta, s.t[i]);
                            let fix = (h * s.rhs[i] - dh) / mass;
                            delta += fix;
                            if fix.abs() < spec.tol {
                                break;
                            }
                        }
                        delta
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
                    if nonlinear
                        || self.spec.laws.iter().any(|l| l.film.is_some())
                        || s.weights.0 != a[0]
                    {
                        s.factor.invalidate_numeric();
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
            let norm = s.work.iter().fold(0.0_f64, |m, d| m.max(d.abs()));
            let iterate = nonlinear && !semi && !explicit && norm > spec.tol;
            let relax = if norm > last * 0.9 { 0.5 } else { 1. };
            last = norm;
            let mut stored = 0.;
            s.rate = 0.;
            for (i, &d) in s.work.iter().enumerate() {
                if !d.is_finite() {
                    return false;
                }
                if s.rows[i].pinned {
                    continue;
                }
                let new = t[i] + if iterate { relax * d } else { d };
                if !explicit {
                    t[i] = new;
                }
                if iterate {
                    continue;
                }
                stored += a[0] * energy(i, new, s.t[i]).1
                    + (2..a.len())
                        .map(|j| a[j] * energy(i, self.past[j - 2][i], s.t[i]).1)
                        .sum::<f64>();
                s.rate = s.rate.max((new - s.t[i]).abs() / h);
            }
            if iterate {
                continue;
            }
            for (w, f) in self.walls.iter().zip(&self.films) {
                let l = &spec.laws[w.law];
                let r = if l.kind == 1 { 0. } else { w.resistance };
                let (q, g) = f.linear(r);
                let ts = t[w.node] + r * (q - g * t[w.node]);
                let name = if l.kind == 2 {
                    format!("Convection {}", l.name)
                } else {
                    l.name.clone()
                };
                *self.balance.entry(name).or_default() += f.h * (f.air - ts);
                if f.flux != 0. {
                    *self.balance.entry(l.name.clone()).or_default() += f.flux;
                }
                if l.epsilon > 0. {
                    *self
                        .balance
                        .entry(format!("Radiation {}", l.name))
                        .or_default() += f.intercept - f.slope * ts;
                }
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
            if t.iter().any(|v| !v.is_finite() || *v < -273.15) {
                return false;
            }
            for (i, parts) in spec.variable.parts.iter().enumerate() {
                for &(m, _) in parts {
                    let p = &spec.properties[&m];
                    for rows in [&p.k, &p.c].into_iter().flatten() {
                        self.outside |= t[i] < rows[0][0] || t[i] > rows.last().unwrap()[0];
                    }
                }
            }
            break;
        }
        let s = &mut self.s;
        for &(i, j) in &self.spec.copies {
            t[i] = t[j];
        }
        self.past.insert(0, std::mem::replace(&mut s.t, t));
        self.past.truncate(2);
        self.steps.insert(0, h);
        self.steps.truncate(2);
        s.time = end;
        self.adjust(h);
        true
    }
    fn adjust(&mut self, h: f64) {
        let end = self.s.time;
        if self.spec.settings.dt > 0. {
            self.next = (h * 1.5).min(self.spec.settings.dt);
        }
        if self.profiles.iter().any(|p| p.jumps(end)) {
            self.next = h / 4.;
            self.past.clear();
            self.steps.clear();
        }
    }
}
#[derive(Deserialize)]
struct Cells {
    point_profiles: Vec<Option<Profile>>,
    spec: Spec,
    input: Input,
    projection: Option<Vec<(usize, usize, f64)>>,
    ids: Vec<usize>,
    regions: Vec<i32>,
    materials: Vec<(f64, f64)>,
    sources: Vec<(i32, f64, bool, Option<Profile>)>,
}
impl Cells {
    fn build(mut self, cancel: &AtomicBool) -> Option<System> {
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
        let mut variable = Variable {
            parts: vec![vec![]; n],
            ..Default::default()
        };
        let mut rows = vec![Cell::default(); n];
        let mut walls = vec![];
        let mut heat = vec![];
        let mut profiles = vec![];
        for i in 0..n {
            if i % 1024 == 0 && cancel.load(Ordering::Relaxed) {
                return None;
            }
            let (k, c) = self.materials[self.ids[i]];
            if k == 0. {
                continue;
            }
            let (v, areas) = d.metric(i % nx);
            variable.add(&self.spec, i, self.ids[i], v);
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
                            mat: self.ids[i],
                            base_r: 0.,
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
                            if self.spec.nonlinear() {
                                variable.links.push((
                                    Link::Series(
                                        i,
                                        j,
                                        self.ids[i],
                                        self.ids[j],
                                        half(k, true),
                                        half(other, false),
                                        r,
                                    ),
                                    1. / (half(k, true) + r + half(other, false)),
                                ));
                            }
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
                    mat: self.ids[i],
                    base_r: 0.,
                    resistance: d.dx
                        / (2.
                            * self
                                .spec
                                .k(self.ids[i], dir / 2, self.materials[self.ids[i]].0)
                            * area),
                });
            }
            for (&(p, watts), profile) in surface.points.iter().zip(self.point_profiles) {
                let profile = profile.map(|p| {
                    profiles.push(p);
                    profiles.len() - 1
                });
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
                        weight: if profile.is_some() { 1. } else { watts } * w / sum,
                        profile,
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
        self.spec.variable = variable;
        System::new(self.spec, rows, walls, heat, profiles, d.dims).ok()
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_system(
    data: *const u8,
    len: usize,
    flag: *const AtomicBool,
) -> *mut System {
    std::panic::catch_unwind(|| {
        let c: Cells =
            serde_json::from_slice(unsafe { std::slice::from_raw_parts(data, len) }).ok()?;
        c.build(unsafe { &*flag })
            .map(|s| Box::into_raw(Box::new(s)))
    })
    .ok()
    .flatten()
    .unwrap_or_default()
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_proposed(ptr: *const System) -> f64 {
    unsafe { (*ptr).proposed() }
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
        *state.add(3) = x.iterations as f64;
        *state.add(4) = x.outside as i32 as f64;
        *state.add(5) = x.s.factor.builds as f64;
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
