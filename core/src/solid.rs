//! Triangle soup import. All geometry below the input transform is in metres.
use serde::Serialize;
use std::{
    collections::HashMap,
    sync::atomic::{AtomicBool, Ordering},
};
pub type V = [f64; 3];
type Result<T> = std::result::Result<T, String>;
const LIMIT: usize = 500_000;
fn check(stop: &AtomicBool) -> Result<()> {
    if stop.load(Ordering::Relaxed) {
        Err("Cancelled".into())
    } else {
        Ok(())
    }
}
fn sub(a: V, b: V) -> V {
    std::array::from_fn(|i| a[i] - b[i])
}
fn add(a: V, b: V) -> V {
    std::array::from_fn(|i| a[i] + b[i])
}
fn mul(a: V, t: f64) -> V {
    a.map(|x| x * t)
}
fn dot(a: V, b: V) -> f64 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}
fn cross(a: V, b: V) -> V {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}
fn length(a: V) -> f64 {
    dot(a, a).sqrt()
}
#[derive(Clone, Copy, Debug)]
struct Bounds {
    lo: V,
    hi: V,
}
impl Bounds {
    fn empty() -> Self {
        Self {
            lo: [f64::INFINITY; 3],
            hi: [f64::NEG_INFINITY; 3],
        }
    }
    fn include(&mut self, v: V) {
        for (i, x) in v.into_iter().enumerate() {
            self.lo[i] = self.lo[i].min(x);
            self.hi[i] = self.hi[i].max(x);
        }
    }
}
#[derive(Default, Debug, Serialize)]
pub struct Audit {
    pub open: usize,
    pub multiple: usize,
    pub mixed: usize,
    pub degenerate: usize,
    pub shells: usize,
    pub area: f64,
    pub volume: f64,
    pub size: V,
    pub names: Vec<String>,
    pub triangles: usize,
}
#[derive(Debug)]
pub struct Mesh {
    pub info: Audit,
    vertices: Vec<V>,
    tri: Vec<[usize; 3]>,
    body: Vec<usize>,
    group: Vec<usize>,
    normals: Vec<V>,
    adj: Vec<(usize, usize)>,
}
#[derive(Default)]
struct Soup {
    v: Vec<V>,
    f: Vec<([usize; 3], usize, usize)>,
    names: Vec<String>,
}
impl Soup {
    fn push(&mut self, t: [usize; 3], o: usize, g: usize) -> Result<()> {
        if self.f.len() >= LIMIT {
            return Err("Triangle limit exceeded".into());
        }
        self.f.push((t, o, g));
        Ok(())
    }
}
fn point(mut parts: std::str::SplitWhitespace) -> Result<V> {
    let mut p = [0.; 3];
    for x in &mut p {
        *x = parts
            .next()
            .ok_or("Missing coordinate")?
            .parse()
            .map_err(|_| "Invalid coordinate")?;
    }
    Ok(p)
}
fn stl(data: &[u8], stop: &AtomicBool) -> Result<Soup> {
    let mut s = Soup {
        names: vec!["STL".into()],
        ..Default::default()
    };
    if data.len() >= 84 {
        let n = u32::from_le_bytes(data[80..84].try_into().unwrap()) as usize;
        if 84 + n * 50 == data.len() {
            if n > LIMIT {
                return Err("Triangle limit exceeded".into());
            }
            for record in data[84..].chunks_exact(50) {
                check(stop)?;
                let j = s.v.len();
                for v in record[12..48].chunks_exact(12) {
                    s.v.push(std::array::from_fn(|i| {
                        f32::from_le_bytes(v[i * 4..i * 4 + 4].try_into().unwrap()) as f64
                    }));
                }
                s.push([j, j + 1, j + 2], 0, 0)?;
            }
            return Ok(s);
        }
    }
    let text =
        std::str::from_utf8(data).map_err(|_| "Truncated binary STL or invalid triangle count")?;
    if !text.trim_start().starts_with("solid") || text.contains('\0') {
        return Err("Truncated STL or invalid triangle count".into());
    }
    let mut count = None;
    let mut ended = false;
    for line in text.lines() {
        check(stop)?;
        let mut w = line.split_whitespace();
        match w.next() {
            Some("solid") => ended = false,
            Some("facet") if count.is_none() => count = Some(0),
            Some("vertex") if count.is_some_and(|x| x < 3) => {
                s.v.push(point(w)?);
                count = count.map(|x| x + 1);
            }
            Some("endfacet") if count == Some(3) => {
                let i = s.v.len();
                s.push([i - 3, i - 2, i - 1], 0, 0)?;
                count = None;
            }
            Some("endsolid") => ended = true,
            Some("outer" | "endloop") | None => (),
            _ => return Err("Invalid ASCII STL facet".into()),
        }
    }
    if count.is_some() || !ended {
        return Err("Truncated ASCII STL".into());
    }
    Ok(s)
}
// Clip convex ears in the dominant projection. Reject non-simple polygons.
fn polygon(s: &mut Soup, mut f: Vec<usize>, o: usize, g: usize, stop: &AtomicBool) -> Result<()> {
    if !(3..=4096).contains(&f.len()) {
        return Err("Invalid OBJ polygon length".into());
    }
    let normal = (0..f.len()).fold([0.; 3], |n, i| {
        add(n, cross(s.v[f[i]], s.v[f[(i + 1) % f.len()]]))
    });
    let turn =
        |a: usize, b: usize, c: usize| dot(normal, cross(sub(s.v[b], s.v[a]), sub(s.v[c], s.v[a])));
    while f.len() > 3 {
        check(stop)?;
        let n = f.len();
        let i = (0..n)
            .find(|&i| {
                let [a, b, c] = [f[(i + n - 1) % n], f[i], f[(i + 1) % n]];
                turn(a, b, c) > 0.
                    && !f.iter().any(|&p| {
                        p != a
                            && p != b
                            && p != c
                            && turn(a, b, p) >= 0.
                            && turn(b, c, p) >= 0.
                            && turn(c, a, p) >= 0.
                    })
            })
            .ok_or("Invalid OBJ polygon")?;
        let t = [f[(i + n - 1) % n], f[i], f[(i + 1) % n]];
        f.remove(i);
        if s.f.len() >= LIMIT {
            return Err("Triangle limit exceeded".into());
        }
        s.f.push((t, o, g));
    }
    s.push([f[0], f[1], f[2]], o, g)
}
fn obj(data: &[u8], stop: &AtomicBool) -> Result<Soup> {
    let mut s = Soup {
        names: vec!["OBJ".into()],
        ..Default::default()
    };
    let (mut o, mut g) = (0, 0);
    for line in std::str::from_utf8(data)
        .map_err(|_| "Invalid OBJ text")?
        .lines()
    {
        check(stop)?;
        if line.len() > 131072 {
            return Err("Excessive OBJ line length".into());
        }
        let mut w = line.split('#').next().unwrap().split_whitespace();
        match w.next() {
            Some("v") => {
                if s.v.len() >= LIMIT * 3 {
                    return Err("Vertex limit exceeded".into());
                }
                s.v.push(point(w)?);
            }
            Some("o") => {
                o = s.names.len();
                if o > 4096 {
                    return Err("Object limit exceeded".into());
                }
                s.names
                    .push(w.next().unwrap_or("OBJ").chars().take(80).collect());
            }
            Some("g") => {
                g += 1;
                if o == 0 && s.f.is_empty() {
                    s.names[0] = w.next().unwrap_or("OBJ").chars().take(80).collect();
                }
            }
            Some("f") => {
                let mut f = vec![];
                for token in w {
                    let id = token
                        .split('/')
                        .next()
                        .unwrap()
                        .parse::<i64>()
                        .map_err(|_| "Invalid OBJ index")?;
                    let index = if id < 0 {
                        s.v.len() as i64 + id
                    } else {
                        id - 1
                    };
                    if index < 0 || index >= s.v.len() as i64 {
                        return Err("OBJ index outside vertex list".into());
                    }
                    f.push(index as usize);
                }
                polygon(&mut s, f, o, g, stop)?;
            }
            _ => (),
        }
    }
    Ok(s)
}
struct Sets(Vec<usize>);
impl Sets {
    fn new(n: usize) -> Self {
        Self((0..n).collect())
    }
    fn root(&mut self, mut i: usize) -> usize {
        while self.0[i] != i {
            self.0[i] = self.0[self.0[i]];
            i = self.0[i];
        }
        i
    }
    fn join(&mut self, a: usize, b: usize) {
        let a = self.root(a);
        let b = self.root(b);
        self.0[a.max(b)] = a.min(b);
    }
}
pub fn read(
    data: &[u8],
    is_obj: bool,
    unit: f64,
    y_up: bool,
    weld: f64,
    stop: &AtomicBool,
) -> Result<Mesh> {
    if data.len() > 64 * 1024 * 1024
        || !(1e-12..=1.).contains(&weld)
        || !(1e-9..=1000.).contains(&unit)
    {
        return Err("Invalid transform or file size".into());
    }
    let s = if is_obj {
        obj(data, stop)?
    } else {
        stl(data, stop)?
    };
    let mut m = Mesh {
        info: Default::default(),
        vertices: vec![],
        tri: vec![],
        body: vec![],
        group: vec![],
        normals: vec![],
        adj: vec![],
    };
    let mut bins: HashMap<[i64; 3], Vec<usize>> = HashMap::new();
    let mut bounds = Bounds::empty();
    for (face, o, g) in s.f {
        check(stop)?;
        let mut ids = [0; 3];
        for (id, j) in ids.iter_mut().zip(face) {
            let [x, y, z] = mul(s.v[j], unit);
            let p = if y_up { [x, -z, y] } else { [x, y, z] };
            if p.iter().any(|x| !x.is_finite() || x.abs() > 1e6) {
                return Err("Invalid mesh vertex".into());
            }
            let key = p.map(|x| (x / weld).floor() as i64);
            let mut found = None;
            'near: for i in -1..=1 {
                for j in -1..=1 {
                    for k in -1..=1 {
                        if let Some(list) = bins.get(&[key[0] + i, key[1] + j, key[2] + k]) {
                            for &v in list {
                                if length(sub(p, m.vertices[v])) <= weld {
                                    found = Some(v);
                                    break 'near;
                                }
                            }
                        }
                    }
                }
            }
            *id = found.unwrap_or_else(|| {
                let i = m.vertices.len();
                m.vertices.push(p);
                bins.entry(key).or_default().push(i);
                i
            });
        }
        let [a, b, c] = ids.map(|j| m.vertices[j]);
        let n = cross(sub(b, a), sub(c, a));
        let area = length(n);
        if area <= weld * weld * 1e-6 {
            m.info.degenerate += 1;
            continue;
        }
        for p in [a, b, c] {
            bounds.include(p);
        }
        m.normals.push(mul(n, 1. / area));
        m.tri.push(ids);
        m.body.push(o);
        m.group.push(g);
        m.info.area += area / 2.;
    }
    drop(bins);
    if m.tri.is_empty() {
        return Err("No non-degenerate triangles".into());
    }
    m.info.triangles = m.tri.len();
    m.info.size = sub(bounds.hi, bounds.lo);
    for v in &mut m.vertices {
        *v = sub(*v, bounds.lo);
    }
    let mut edges = HashMap::new();
    let mut sets = Sets::new(m.tri.len());
    for (i, &t) in m.tri.iter().enumerate() {
        check(stop)?;
        for k in 0..3 {
            let (a, b) = (t[k], t[(k + 1) % 3]);
            let e = edges
                .entry((m.body[i], a.min(b), a.max(b)))
                .or_insert((i, a, 0));
            e.2 += 1;
            if e.2 > 1 {
                sets.join(e.0, i);
            }
            if e.2 == 2 {
                if e.1 == a {
                    m.info.mixed += 1;
                }
                m.adj.push((e.0, i));
            }
        }
    }
    m.info.open = edges.values().filter(|e| e.2 == 1).count();
    m.info.multiple = edges.values().filter(|e| e.2 > 2).count();
    let mut shells = std::collections::BTreeMap::new();
    for (i, t) in m.tri.iter().enumerate() {
        let e = shells.entry(sets.root(i)).or_insert((Bounds::empty(), 0.));
        let [a, b, c] = t.map(|v| m.vertices[v]);
        for p in [a, b, c] {
            e.0.include(p);
        }
        e.1 += dot(a, cross(b, c)) / 6.;
    }
    m.info.shells = shells.len();
    if shells.len() > 4096 {
        return Err("Too many disconnected shells".into());
    }
    // Keep a nested cavity in the same parity test as its enclosing shell.
    let mut order: Vec<_> = shells.keys().copied().collect();
    order.sort_by(|a, b| {
        m.body[*a]
            .cmp(&m.body[*b])
            .then_with(|| shells[b].1.abs().total_cmp(&shells[a].1.abs()))
            .then_with(|| shells[a].0.lo.partial_cmp(&shells[b].0.lo).unwrap())
    });
    let mut ids = HashMap::new();
    let mut volumes = vec![];
    for (j, &i) in order.iter().enumerate() {
        check(stop)?;
        let (bbox, v) = shells[&i];
        let outer = order[..j].iter().find(|k| {
            let b = shells[k].0;
            m.body[**k] == m.body[i] && (0..3).all(|d| b.lo[d] < bbox.lo[d] && b.hi[d] > bbox.hi[d])
        });
        let body = if let Some(k) = outer {
            ids[k]
        } else {
            let id = m.info.names.len();
            m.info.names.push(s.names[m.body[i]].clone());
            volumes.push(0.0_f64);
            id
        };
        volumes[body] += v;
        ids.insert(i, body);
    }
    for (i, o) in m.body.iter_mut().enumerate() {
        *o = ids[&sets.root(i)];
    }
    m.info.volume = volumes.iter().map(|x| x.abs()).sum();
    Ok(m)
}

#[cfg(test)]
#[path = "solid_tests.rs"]
mod tests;
mod voxel;
pub use voxel::*;
