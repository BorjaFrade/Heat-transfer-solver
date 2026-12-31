use crate::engine::advanced::{Spec, System};
// SI wire representation. The caller owns an opaque session; the cancel
// flag has a separate lifetime so it can be set while meshing.
use crate::{engine::profile::Profile, fem::*, geometry::*, mesh::*};
use serde::Deserialize;
use std::sync::Arc;
use std::{
    collections::BTreeMap,
    sync::atomic::{AtomicBool, Ordering},
};
#[derive(Deserialize)]
struct Ring {
    range: Option<[f64; 2]>,
    radius: Option<f64>,
    material: Option<usize>,
    sides: Vec<WireSide>,
}
#[derive(Deserialize)]
struct WireSide {
    start: Point,
    sweep: f64,
    size: Option<f64>,
    spans: Vec<(f64, Tag)>,
}
#[derive(Deserialize)]
struct Load {
    region: Option<usize>,
    a: Option<Point>,
    b: Option<Point>,
    power: f64,
    total: bool,
    z: [f64; 2],
    /// Replaces `power` when the source changes with time.
    profile: Option<Profile>,
}
#[derive(Deserialize)]
struct Request {
    physics: Option<Spec>,
    disks: Vec<(usize, f64)>,
    rings: Vec<Ring>,
    spots: Vec<(Point, usize, f64)>,
    loads: Vec<Load>,
    max: f64,
    growth: f64,
    segments: usize,
    across: usize,
    thickness: f64,
    layers: usize,
    initial: f64,
    materials: Vec<(f64, f64)>,
    sides: Vec<(Boundary, bool)>,
    faces: [Boundary; 2],
    settings: Integration,
}
struct Run {
    system: Option<Box<System>>,
    model: Model,
    meta: Vec<u8>,
    slices: Vec<i32>,
    points: Vec<Point>,
    triangles: Vec<[i32; 4]>,
    balance: Vec<u8>,
}
fn node(mesh: &Mesh, p: Point) -> Result<usize, String> {
    mesh.points
        .iter()
        .position(|&q| dist(p, q) < EPS * 2.)
        .ok_or_else(|| format!("Point outside solid at {p:?}"))
}
impl Request {
    fn build(mut self, cancel: &AtomicBool) -> Result<Run, String> {
        let ranges: Vec<_> = self.rings.iter().map(|r| r.range).collect();
        let variable = ranges.iter().any(Option::is_some);
        let mut id = 0;
        let contours: Vec<_> = self
            .rings
            .into_iter()
            .map(|ring| Contour {
                material: ring.material,
                circle_radius: ring.radius,
                sides: ring
                    .sides
                    .into_iter()
                    .map(|s| {
                        id += 1;
                        Side {
                            id,
                            start: s.start,
                            sweep: s.sweep,
                            size: s.size,
                            spans: s.spans,
                        }
                    })
                    .collect(),
            })
            .collect();
        let mut points: Vec<_> = self.spots.iter().map(|s| s.0).collect();
        let mut lines = vec![];
        for (i, l) in self.loads.iter().enumerate() {
            if let Some(a) = l.a {
                if let Some(b) = l.b {
                    lines.push((a, b, i as u64))
                } else {
                    points.push(a)
                }
            }
        }
        if !(1..=1000).contains(&self.layers) || self.thickness <= 0. {
            return Err("Invalid depth or layers".into());
        }
        let sizing = Sizing {
            max: self.max,
            growth: self.growth,
            segments: self.segments,
            across: self.across,
            limit: 1000000 / self.layers,
            ..Sizing::new(1., Level::Normal)
        };
        let mut scaffold = contours.clone();
        if variable {
            for c in &mut scaffold {
                c.material.get_or_insert(0);
            }
        }
        let mut m = generate(&scaffold, &points, &lines, &sizing, cancel)?;
        let mut p = Problem {
            thickness: self.thickness,
            layers: self.layers,
            materials: self.materials,
            initial: self.initial,
            faces: self.faces,
            ..Default::default()
        };
        let mut lengths = m.lengths();
        let mut slices = vec![];
        if variable {
            let rings = contours
                .iter()
                .map(|c| c.segments(self.segments))
                .collect::<Result<Vec<_>, _>>()?;
            lengths.clear();
            for z in 0..self.layers {
                if cancel.load(Ordering::Relaxed) {
                    return Err("Cancelled".into());
                }
                let depth = (z as f64 + 0.5) * self.thickness / self.layers as f64;
                let active = |i: usize| ranges[i].is_none_or(|[lo, hi]| lo <= depth && depth < hi);
                let mut cells = Vec::new();
                let mut exposed = std::collections::BTreeSet::new();
                for tri in &m.triangles {
                    let [a, b, c] = tri.nodes.map(|i| m.points[i]);
                    let center = std::array::from_fn(|i| (a[i] + b[i] + c[i]) / 3.);
                    let r = (1..rings.len())
                        .rev()
                        .find(|&i| active(i) && contains(&rings[i], center))
                        .unwrap_or(0);
                    cells.push(contours[r].material.map(|mat| (r, mat)));
                    slices.push(contours[r].material.map_or(-1, |v| v as i32));
                    if contours[r].material.is_some() {
                        for i in 0..3 {
                            let mut edge = [tri.nodes[i], tri.nodes[(i + 1) % 3]];
                            edge.sort();
                            if !exposed.insert(edge) {
                                exposed.remove(&edge);
                            }
                        }
                    }
                }
                let mut boundary = vec![];
                for edge in exposed {
                    let [a, b] = edge.map(|i| m.points[i]);
                    let segment = rings
                        .iter()
                        .enumerate()
                        .rev()
                        .filter(|(i, _)| active(*i))
                        .flat_map(|(_, ring)| ring)
                        .find(|s| {
                            distance(a, s.a, s.b) < 2. * EPS && distance(b, s.a, s.b) < 2. * EPS
                        })
                        .ok_or("Unmatched layer edge")?;
                    boundary.push((edge, segment.tag));
                    *lengths.entry(segment.tag).or_default() += dist(a, b) / self.layers as f64;
                }
                p.slices.push(Slice { cells, boundary });
            }
            for (&tag, &length) in &lengths {
                let (mut bc, total) = self.sides[tag as usize];
                if total {
                    bc.flux /= length * self.thickness;
                }
                p.sides.insert(tag, bc);
            }
        } else {
            p.apply_sides(&m, &self.sides)?;
        }
        if let Some(spec) = &mut self.physics {
            spec.split(&mut m, &mut p);
        }
        let n = m.points.len();
        for (region, t) in self.disks {
            for (index, tri) in m.triangles.iter().enumerate() {
                for &i in &tri.nodes {
                    for z in 0..p.layers {
                        if p.slices.get(z).map_or(tri.region == region, |l| {
                            l.cells[index].is_some_and(|(r, _)| r == region)
                        }) {
                            p.fixed.insert(i + z * n, t);
                        }
                    }
                }
            }
        }
        for (j, (a, z, t)) in self.spots.into_iter().enumerate() {
            if z >= p.layers {
                return Err("Invalid fixed point depth".into());
            }
            let i = node(&m, a)? + z * n;
            if let Some(spec) = &mut self.physics {
                spec.points[j].0 = i;
            }
            if p.fixed.insert(i, t).is_some() {
                return Err("Coincident prescribed points".into());
            }
        }
        let dz = p.thickness / p.layers as f64;
        for (j, l) in self.loads.iter().enumerate() {
            // Variable sources are assembled as one unit of power.
            let driven = l.profile.as_ref().map(|v| {
                p.profiles.push(v.clone());
                p.profiles.len() - 1
            });
            let power = if driven.is_some() { 1. } else { l.power };
            if let Some(region) = l.region {
                let area = m
                    .triangles
                    .iter()
                    .enumerate()
                    .map(|(index, t)| {
                        let weight = if variable {
                            p.slices
                                .iter()
                                .filter(|s| {
                                    s.cells[index].is_some_and(|(r, _)| region == 0 || r == region)
                                })
                                .count() as f64
                                / p.layers as f64
                        } else if region == 0 || t.region == region {
                            1.
                        } else {
                            0.
                        };
                        let [a, b, c] = t.nodes.map(|i| m.points[i]);
                        weight * cross(a, b, c).abs() / 2.
                    })
                    .sum::<f64>();
                if area == 0. {
                    return Err(format!("Source {} has no active area", j + 1));
                }
                let density = if l.total {
                    power / (area * p.thickness)
                } else {
                    power
                };
                // Region zero denotes the complete solid, including material inserts.
                let regions = if region == 0 {
                    0..contours.len()
                } else {
                    region..region + 1
                };
                for i in regions {
                    if let Some(k) = driven {
                        p.driven_volume.push((i, density, k));
                    } else {
                        *p.volume.entry(i).or_default() += density;
                    }
                }
                continue;
            }
            let [lo, hi] = l.z;
            if lo < 0. || hi > p.thickness || hi <= lo {
                return Err("Invalid source depth interval".into());
            }
            let a = l.a.ok_or("Missing source location")?;
            let tag = j as u64;
            let length = m
                .lines
                .iter()
                .filter(|e| e.1 == tag)
                .map(|&([a, b], _)| dist(m.points[a], m.points[b]))
                .sum::<f64>();
            if l.b.is_some() && length < EPS {
                return Err("Line does not intersect the solid".into());
            }
            for z in 0..p.layers {
                let overlap = (hi.min((z + 1) as f64 * dz) - lo.max(z as f64 * dz)).max(0.);
                if overlap == 0. {
                    continue;
                }
                if l.b.is_some() {
                    let density = if l.total {
                        power / (length * (hi - lo))
                    } else {
                        power
                    };
                    if let Some(k) = driven {
                        p.driven_lines.insert(tag, k);
                    }
                    p.layer_lines.insert((tag, z), density * overlap / dz);
                } else {
                    let i = node(&m, a)? + z * n;
                    let watts = power * overlap / (hi - lo);
                    if let Some(k) = driven {
                        p.driven_watts.push((i, watts, k));
                    } else {
                        *p.watts.entry(i).or_default() += watts;
                    }
                }
            }
        }
        if cancel.load(Ordering::Relaxed) {
            return Err("Cancelled".into());
        }
        if self.physics.is_some() {
            p.sides.clear();
            p.faces = Default::default();
        }
        let model = p.assemble(&m, self.settings)?;
        let system = self
            .physics
            .map(|spec| System::planar(spec, &m, &p, &model).map(Box::new))
            .transpose()?;
        let triangles: Vec<_> = m
            .triangles
            .iter()
            .map(|t| {
                [
                    t.nodes[0] as i32,
                    t.nodes[1] as i32,
                    t.nodes[2] as i32,
                    t.material as i32,
                ]
            })
            .collect();
        let meta=serde_json::to_vec(&serde_json::json!({"vertices":m.points.len(),"elements":triangles.len(),"lengths":lengths,"angle":m.min_angle,"min":m.min_size,"max":m.max_size,"merged":m.merged,"step":system.as_ref().map_or_else(||model.proposed_step(),|s|s.proposed()),"limit":model.explicit_limit,"unbounded":system.as_ref().is_none_or(|s|!s.anchored())&&model.unbounded()})).map_err(|e|e.to_string())?;
        Ok(Run {
            system,
            model,
            meta,
            slices,
            points: m.points,
            triangles,
            balance: vec![],
        })
    }
}
#[unsafe(no_mangle)]
extern "C" fn hs_flag() -> *mut AtomicBool {
    Arc::into_raw(Arc::new(AtomicBool::new(false))).cast_mut()
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_cancel(flag: *const AtomicBool) {
    unsafe { (*flag).store(true, Ordering::Relaxed) }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_drop_flag(flag: *mut AtomicBool) {
    drop(unsafe { Arc::from_raw(flag) })
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar(
    data: *const u8,
    len: usize,
    flag: *const AtomicBool,
    error: *mut u8,
    cap: usize,
) -> *mut Run {
    let result: Result<Run, String> = std::panic::catch_unwind(|| {
        let req: Request = serde_json::from_slice(unsafe { std::slice::from_raw_parts(data, len) })
            .map_err(|e| e.to_string())?;
        let mut r = req.build(unsafe { &*flag })?;
        r.model
            .set_cancel(unsafe { crate::engine::share_flag(flag) });
        Ok(r)
    })
    .unwrap_or_else(|_| Err("Failed to generate mesh. Check for tiny features.".into()));
    match result {
        Ok(run) => Box::into_raw(Box::new(run)),
        Err(e) => {
            unsafe {
                std::ptr::copy_nonoverlapping(e.as_ptr(), error, e.len().min(cap.saturating_sub(1)))
            }
            std::ptr::null_mut()
        }
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_info(
    run: *const Run,
    report: bool,
    buffer: *mut u8,
    cap: usize,
) -> usize {
    let r = unsafe { &*run };
    let bytes = if report { &r.balance } else { &r.meta };
    if cap >= bytes.len() && cap > 0 {
        unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buffer, bytes.len()) }
    }
    bytes.len()
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_step(run: *mut Run, out: *mut f64) -> bool {
    std::panic::catch_unwind(|| {
        let r = unsafe { &mut *run };
        let Ok(b) = r.model.step() else { return false };
        if !r.record(b) {
            return false;
        }
        unsafe {
            *out = r.model.time();
            *out.add(1) = r.model.rate()
        };
        true
    })
    .unwrap_or(false)
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_field(run: *const Run, out: *mut f64, n: usize) -> bool {
    let t = unsafe { &*run }.model.temperatures();
    if t.len() != n {
        return false;
    }
    unsafe { std::ptr::copy_nonoverlapping(t.as_ptr(), out, n) };
    true
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_free(run: *mut Run) {
    drop(unsafe { Box::from_raw(run) })
}

impl Run {
    fn record(&mut self, b: Balance) -> bool {
        let rates: BTreeMap<_, _> = b
            .inward
            .iter()
            .map(|(k, v)| (format!("{k:?}"), *v))
            .chain([("Stored".into(), b.stored)])
            .collect();
        let Ok(bytes) = serde_json::to_vec(&rates) else {
            return false;
        };
        self.balance = bytes;
        true
    }
}
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_steady(
    run: *mut Run,
    flag: *const AtomicBool,
    report_fn: extern "C" fn(usize),
) -> i32 {
    std::panic::catch_unwind(|| {
        let r = unsafe { &mut *run };
        match r.model.equilibrium(&crate::engine::Control {
            flag: unsafe { &*flag },
            report_fn,
        }) {
            Ok(b) => {
                if r.record(b) {
                    0
                } else {
                    -1
                }
            }
            Err(code) => code,
        }
    })
    .unwrap_or(-1)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_planar_stats(run: *const Run, out: *mut f64) {
    unsafe { std::ptr::copy_nonoverlapping((*run).model.stats().as_ptr(), out, 4) }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_grid(
    run: *mut Run,
    xy: *mut f64,
    n: usize,
    tri: *mut i32,
    m: usize,
) -> bool {
    let r = unsafe { &mut *run };
    if n != r.points.len() * 2 || m != r.triangles.len() * 4 {
        return false;
    }
    unsafe {
        std::ptr::copy_nonoverlapping(r.points.as_ptr().cast(), xy, n);
        std::ptr::copy_nonoverlapping(r.triangles.as_ptr().cast(), tri, m);
    }
    r.points = Vec::new();
    r.triangles = Vec::new();
    true
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_slices(run: *mut Run, out: *mut i32, n: usize) -> bool {
    let r = unsafe { &mut *run };
    if n != r.slices.len() {
        return false;
    }
    unsafe {
        std::ptr::copy_nonoverlapping(r.slices.as_ptr(), out, n);
    }
    r.slices.clear();
    true
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_take_system(run: *mut Run) -> *mut System {
    unsafe {
        (*run)
            .system
            .take()
            .map_or(std::ptr::null_mut(), Box::into_raw)
    }
}
