use super::*;
use rayon::prelude::*;
use std::collections::BTreeSet;

#[derive(Serialize)]
pub struct Grid {
    pub dims: [usize; 3],
    pub cells: Vec<i32>,
    pub faces: Vec<(usize, usize, usize, f64)>,
    pub contacts: Vec<(usize, usize, f64)>,
    pub zones: Vec<usize>,
    pub differences: usize,
    pub thin: usize,
    pub counts: Vec<usize>,
    pub area: f64,
    pub volume: f64,
    pub offset: V,
}
struct Tree {
    bounds: Bounds,
    ids: Vec<usize>,
    children: Option<Box<[Tree; 2]>>,
}
fn dist2(p: V, [a, b, c]: [V; 3]) -> f64 {
    let n = cross(sub(b, a), sub(c, a));
    let mut inside = true;
    let mut best = f64::INFINITY;
    for (v, w) in [(a, b), (b, c), (c, a)] {
        let e = sub(w, v);
        let r = sub(p, v);
        inside &= dot(cross(e, r), n) >= 0.;
        let d = sub(r, mul(e, (dot(e, r) / dot(e, e)).clamp(0., 1.)));
        best = best.min(dot(d, d));
    }
    if inside {
        dot(n, sub(p, a)).powi(2) / dot(n, n)
    } else {
        best
    }
}
impl Mesh {
    pub(super) fn points(&self, i: usize) -> [V; 3] {
        self.tri[i].map(|v| self.vertices[v])
    }
    fn centre(&self, i: usize) -> V {
        let [a, b, c] = self.points(i);
        mul(add(add(a, b), c), 1. / 3.)
    }
}
impl Tree {
    fn new(m: &Mesh, mut ids: Vec<usize>, stop: &AtomicBool) -> Result<Self> {
        check(stop)?;
        let mut bounds = Bounds::empty();
        for &i in &ids {
            for v in m.points(i) {
                bounds.include(v)
            }
        }
        let children = if ids.len() <= 8 {
            None
        } else {
            let size = sub(bounds.hi, bounds.lo);
            let axis = (0..3).max_by(|&a, &b| size[a].total_cmp(&size[b])).unwrap();
            let mid = ids.len() / 2;
            ids.select_nth_unstable_by(mid, |&a, &b| {
                m.centre(a)[axis].total_cmp(&m.centre(b)[axis])
            });
            let right = ids.split_off(mid);
            Some(Box::new([
                Self::new(m, std::mem::take(&mut ids), stop)?,
                Self::new(m, right, stop)?,
            ]))
        };
        Ok(Self {
            bounds,
            children,
            ids,
        })
    }
    fn distance(&self, p: V) -> f64 {
        let d: V = std::array::from_fn(|i| p[i] - p[i].clamp(self.bounds.lo[i], self.bounds.hi[i]));
        dot(d, d)
    }
    fn nearest(&self, m: &Mesh, p: V, o: usize, best: &mut (f64, usize)) {
        if self.distance(p) > best.0 {
            return;
        }
        if let Some(pair) = &self.children {
            let first = usize::from(pair[0].distance(p) > pair[1].distance(p));
            pair[first].nearest(m, p, o, best);
            pair[1 - first].nearest(m, p, o, best);
        }
        for &i in &self.ids {
            if m.body[i] != o {
                continue;
            }
            let d = dist2(p, m.points(i));
            if d < best.0 || (d == best.0 && m.centre(i) < m.centre(best.1)) {
                *best = (d, i);
            }
        }
    }
    fn hits(&self, m: &Mesh, p: V, d: usize, out: &mut Vec<(f64, usize)>) {
        let u = (d + 1) % 3;
        let v = (d + 2) % 3;
        if [u, v]
            .iter()
            .any(|&a| p[a] < self.bounds.lo[a] || p[a] > self.bounds.hi[a])
        {
            return;
        }
        if let Some(children) = &self.children {
            for t in children.iter() {
                t.hits(m, p, d, out);
            }
        }
        // Orient each projection CCW and include only top/left edges on ties.
        // Opposite traversals of a shared edge then have complementary ownership.
        for &i in &self.ids {
            let mut t = m.points(i);
            if m.normals[i][d] == 0. {
                continue;
            }
            if m.normals[i][d] < 0. {
                t.swap(1, 2);
            }
            let mut sum = 0.;
            let mut z = 0.;
            for k in 0..3 {
                let a = sub(t[k], p);
                let b = sub(t[(k + 1) % 3], p);
                let w = a[u] * b[v] - a[v] * b[u];
                if w < 0. || w == 0. && !(b[v] > a[v] || b[v] == a[v] && b[u] < a[u]) {
                    sum = 0.;
                    break;
                }
                sum += w;
                z += w * t[(k + 2) % 3][d];
            }
            if sum > 0. {
                out.push((z / sum, m.body[i]));
            }
        }
    }
}
impl Mesh {
    pub fn voxel(
        &self,
        h: f64,
        angle: f64,
        best_effort: bool,
        stop: &AtomicBool,
        progress: &(impl Fn(usize) + Sync),
    ) -> Result<Grid> {
        if !best_effort && self.info.open + self.info.multiple > 0 {
            return Err(format!(
                "{} open and {} non-manifold edges. Best effort required.",
                self.info.open, self.info.multiple
            ));
        }
        if !(1e-5..=10.).contains(&h) || !(0. ..=180.).contains(&angle) {
            return Err("Invalid spacing or angle".into());
        }
        let dims = self
            .info
            .size
            .map(|s| ((s / h - 1e-9).ceil() as usize).max(1) + 2);
        let n = dims
            .iter()
            .try_fold(1usize, |x, &y| x.checked_mul(y))
            .ok_or("Grid overflow")?;
        if n > 1_000_000 {
            return Err(format!("Grid has {n} cells. Increase cell size."));
        }
        let offset = mul(sub(dims.map(|a| a as f64 * h), self.info.size), 0.5);
        let stride = [1, dims[0], dims[0] * dims[1]];
        let centre = |i: usize| {
            std::array::from_fn(|a| ((i / stride[a] % dims[a]) as f64 + 0.5) * h - offset[a])
        };
        let tree = Tree::new(self, (0..self.tri.len()).collect(), stop)?;
        let mut sets = Sets::new(self.tri.len());
        let cos = angle.to_radians().cos();
        for &(a, b) in &self.adj {
            if self.group[a] == self.group[b]
                && dot(self.normals[a], self.normals[b]) >= cos - 1e-12
            {
                sets.join(a, b)
            }
        }
        let mut order: Vec<_> = (0..self.tri.len()).collect();
        order.sort_by(|&a, &b| {
            self.body[a]
                .cmp(&self.body[b])
                .then_with(|| self.centre(a).partial_cmp(&self.centre(b)).unwrap())
        });
        let mut tags = vec![0; order.len()];
        let mut map = HashMap::new();
        let mut zones = vec![];
        for i in order {
            tags[i] = *map.entry(sets.root(i)).or_insert_with(|| {
                zones.push(self.body[i]);
                zones.len() - 1
            });
        }
        let mut votes = vec![[-1; 3]; n];
        for d in 0..3 {
            progress(20 + 20 * d);
            let u = (d + 1) % 3;
            let v = (d + 2) % 3;
            let lines = (0..dims[u] * dims[v])
                .into_par_iter()
                .map(|j| {
                    check(stop)?;
                    let start = j % dims[u] * stride[u] + j / dims[u] * stride[v];
                    let mut hits = vec![];
                    tree.hits(self, centre(start), d, &mut hits);
                    hits.sort_by(|x, y| x.0.total_cmp(&y.0));
                    let mut active = BTreeSet::new();
                    let mut cursor = 0;
                    let mut line = vec![-1; dims[d]];
                    for (k, val) in line.iter_mut().enumerate().take(dims[d] - 1).skip(1) {
                        let t = (k as f64 + 0.5) * h - offset[d];
                        while cursor < hits.len() && hits[cursor].0 <= t {
                            let o = hits[cursor].1;
                            if !active.insert(o) {
                                active.remove(&o);
                            }
                            cursor += 1;
                        }
                        *val = active.last().map_or(-1, |&o| o as i32);
                    }
                    Ok((start, line))
                })
                .collect::<Result<Vec<_>>>()?;
            for (start, line) in lines {
                for (k, val) in line.into_iter().enumerate() {
                    votes[start + k * stride[d]][d] = val;
                }
            }
        }
        let mut differences = 0;
        let cells: Vec<_> = votes
            .into_iter()
            .map(|[a, b, c]| {
                if a != b || a != c {
                    differences += 1;
                }
                if a == b || a == c {
                    a
                } else if b == c {
                    b
                } else {
                    a.max(b).max(c)
                }
            })
            .collect();
        let mut counts = vec![0; self.info.names.len()];
        let mut thin = 0;
        for (i, &o) in cells.iter().enumerate() {
            if o < 0 {
                continue;
            }
            counts[o as usize] += 1;
            for step in stride {
                if cells[i - step] != o
                    && (cells[i + step] != o || cells.get(i + 2 * step) != Some(&o))
                {
                    thin += 1;
                }
            }
        }
        let volume = counts.iter().sum::<usize>() as f64 * h.powi(3);
        if volume == 0. {
            return Err("All bodies disappeared. Reduce the cell size.".into());
        }
        progress(82);
        let faces = (0..n)
            .into_par_iter()
            .fold(Vec::new, |mut faces, i| {
                if cells[i] >= 0 && !stop.load(Ordering::Relaxed) {
                    for d in 0..6 {
                        let s = stride[d / 2];
                        let sign = if d % 2 == 0 { -1. } else { 1. };
                        if cells[if d % 2 == 0 { i - s } else { i + s }] >= 0 {
                            continue;
                        }
                        let mut p = centre(i);
                        p[d / 2] += sign * h / 2.;
                        let mut nearest = (f64::INFINITY, 0);
                        tree.nearest(self, p, cells[i] as usize, &mut nearest);
                        let j = nearest.1;
                        faces.push((i, d, tags[j], self.normals[j][d / 2].abs().min(1.)));
                    }
                }
                faces
            })
            .reduce(Vec::new, |mut a, b| {
                a.extend(b);
                a
            });
        check(stop)?;
        let area = faces.iter().map(|e| e.3).sum::<f64>() * h * h;
        let mut contacts = vec![];
        if counts.len() > 1 {
            for (i, &body) in cells.iter().enumerate() {
                if body < 0 {
                    continue;
                }
                for axis in 0..3 {
                    let other = cells[i + stride[axis]];
                    if other >= 0 && other != body {
                        let mut p = centre(i);
                        p[axis] += h / 2.;
                        let mut nearest = (f64::INFINITY, 0);
                        tree.nearest(self, p, body as usize, &mut nearest);
                        contacts.push((
                            i,
                            axis * 2 + 1,
                            self.normals[nearest.1][axis].abs().min(1.),
                        ));
                    }
                }
            }
        }
        progress(95);
        Ok(Grid {
            dims,
            cells,
            faces,
            contacts,
            zones,
            differences,
            thin,
            counts,
            area,
            volume,
            offset,
        })
    }
}

// Borrow the input for this call only. The receiver copies the serialized
// result synchronously, including any diagnostics. No native mesh escapes.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_voxel(
    bytes: *const u8,
    len: usize,
    obj: bool,
    unit: f64,
    y_up: bool,
    weld: f64,
    h: f64,
    angle: f64,
    best: bool,
    stop: *const AtomicBool,
    progress: extern "C" fn(usize),
    receive: extern "C" fn(*const u8, usize, bool),
) {
    let result = std::panic::catch_unwind(|| -> Result<Vec<u8>> {
        if len > 64 * 1024 * 1024 {
            return Err("File exceeds 64 MiB".into());
        }
        let data = unsafe { std::slice::from_raw_parts(bytes, len) };
        let stop = unsafe { &*stop };
        progress(1);
        let m = read(data, obj, unit, y_up, weld, stop)?;
        progress(15);
        let grid = if h == 0. {
            None
        } else {
            Some(m.voxel(h, angle, best, stop, &|x| progress(x))?)
        };
        serde_json::to_vec(&(&m.info, grid)).map_err(|e| e.to_string())
    })
    .unwrap_or_else(|_| Err("Invalid geometry".into()));
    match result {
        Ok(b) => receive(b.as_ptr(), b.len(), true),
        Err(e) => receive(e.as_ptr(), e.len(), false),
    }
}
