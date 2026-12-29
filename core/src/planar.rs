//! SI wire representation. The caller owns an opaque session; the cancel
//! flag has a separate lifetime so it can be set while meshing.
use crate::{fem::*, geometry::*, mesh::*};
use serde::Deserialize;
use std::sync::Arc;
use std::{
    collections::BTreeMap,
    sync::atomic::{AtomicBool, Ordering},
};
#[derive(Deserialize)]
struct Ring {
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
}
#[derive(Deserialize)]
struct Request {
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
    model: Model,
    meta: Vec<u8>,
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
    fn build(self, cancel: &AtomicBool) -> Result<Run, String> {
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
        let m = generate(&contours, &points, &lines, &sizing, cancel)?;
        let mut p = Problem {
            thickness: self.thickness,
            layers: self.layers,
            materials: self.materials,
            initial: self.initial,
            faces: self.faces,
            ..Default::default()
        };
        p.apply_sides(&m, &self.sides)?;
        let n = m.points.len();
        for (region, t) in self.disks {
            for tri in m.triangles.iter().filter(|f| f.region == region) {
                for &i in &tri.nodes {
                    for z in 0..p.layers {
                        p.fixed.insert(i + z * n, t);
                    }
                }
            }
        }
        for (a, z, t) in self.spots {
            if z >= p.layers {
                return Err("Invalid fixed point depth".into());
            }
            let i = node(&m, a)? + z * n;
            if p.fixed.insert(i, t).is_some() {
                return Err("Coincident prescribed points".into());
            }
        }
        let dz = p.thickness / p.layers as f64;
        for (j, l) in self.loads.iter().enumerate() {
            if let Some(region) = l.region {
                let area = m
                    .triangles
                    .iter()
                    .filter(|t| region == 0 || t.region == region)
                    .map(|t| {
                        let [a, b, c] = t.nodes.map(|i| m.points[i]);
                        cross(a, b, c).abs() / 2.
                    })
                    .sum::<f64>();
                if area == 0. {
                    return Err(format!("Source {} has no active area", j + 1));
                }
                let density = if l.total {
                    l.power / (area * p.thickness)
                } else {
                    l.power
                };
                // Region zero denotes the complete solid, including material inserts.
                if region == 0 {
                    for i in 0..contours.len() {
                        *p.volume.entry(i).or_default() += density;
                    }
                } else {
                    *p.volume.entry(region).or_default() += density;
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
                        l.power / (length * (hi - lo))
                    } else {
                        l.power
                    };
                    p.layer_lines.insert((tag, z), density * overlap / dz);
                } else {
                    *p.watts.entry(node(&m, a)? + z * n).or_default() +=
                        l.power * overlap / (hi - lo);
                }
            }
        }
        if cancel.load(Ordering::Relaxed) {
            return Err("Cancelled".into());
        }
        let model = p.assemble(&m, self.settings)?;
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
        let meta=serde_json::to_vec(&serde_json::json!({"vertices":m.points.len(),"elements":triangles.len(),"lengths":m.lengths(),"angle":m.min_angle,"min":m.min_size,"max":m.max_size,"merged":m.merged,"step":model.proposed_step(),"limit":model.explicit_limit,"unbounded":model.unbounded()})).map_err(|e|e.to_string())?;
        Ok(Run {
            model,
            meta,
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
