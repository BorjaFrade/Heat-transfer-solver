//! Planar model in metres. Side identities and boundary tags are independent
//! of the tessellation and survive edits to vertex coordinates.
use std::f64::consts::TAU;
pub type Point = [f64; 2];
pub type Tag = u64;
pub const EPS: f64 = 1e-10;
pub fn dist(a: Point, b: Point) -> f64 {
    (a[0] - b[0]).hypot(a[1] - b[1])
}
pub fn cross(a: Point, b: Point, c: Point) -> f64 {
    (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])
}
pub fn interpolate(a: Point, b: Point, t: f64) -> Point {
    std::array::from_fn(|i| a[i] + t * (b[i] - a[i]))
}
#[derive(Clone, Debug)]
pub struct Side {
    pub id: Tag,
    pub start: Point,
    /// Signed included angle in radians. A straight side has zero sweep.
    pub sweep: f64,
    pub size: Option<f64>,
    /// Start fraction and boundary tag, ordered from zero.
    pub spans: Vec<(f64, Tag)>,
}
impl Side {
    pub fn new(id: Tag, start: Point, sweep: f64) -> Self {
        Self {
            id,
            start,
            sweep,
            size: None,
            spans: vec![(0., id)],
        }
    }
    pub fn split(&mut self, t: f64, tag: Tag) -> Result<(), String> {
        if !(0. < t && t < 1.) || self.spans.iter().any(|(s, _)| (*s - t).abs() < 1e-12) {
            return Err(format!("Invalid split on side {}", self.id));
        }
        let i = self.spans.partition_point(|(s, _)| *s < t);
        self.spans.insert(i, (t, tag));
        Ok(())
    }
}
#[derive(Clone, Debug)]
pub struct Contour {
    pub sides: Vec<Side>,
    /// Full circles have a single side starting at the rightmost vertex.
    pub circle_radius: Option<f64>,
    /// None removes material. The first contour defines the part envelope.
    pub material: Option<usize>,
}
#[derive(Clone, Copy, Debug)]
pub struct Segment {
    pub a: Point,
    pub b: Point,
    pub tag: Tag,
    pub side: Tag,
    pub size: f64,
}
impl Contour {
    pub fn polygon(first: Tag, vertices: &[Point], material: Option<usize>) -> Self {
        Self {
            sides: vertices
                .iter()
                .enumerate()
                .map(|(i, &p)| Side::new(first.wrapping_add(i as u64), p, 0.))
                .collect(),
            circle_radius: None,
            material,
        }
    }
    pub fn rectangle(first: Tag, [x, y]: Point, w: f64, h: f64, material: Option<usize>) -> Self {
        Self::polygon(
            first,
            &[[x, y], [x + w, y], [x + w, y + h], [x, y + h]],
            material,
        )
    }
    pub fn circle(id: Tag, [x, y]: Point, r: f64, material: Option<usize>) -> Self {
        Self {
            sides: vec![Side::new(id, [x + r, y], TAU)],
            circle_radius: Some(r),
            material,
        }
    }
    pub fn translate(&mut self, delta: Point) {
        for s in &mut self.sides {
            for (x, d) in s.start.iter_mut().zip(delta) {
                *x += d
            }
        }
    }
    // Every side ends at the next start, including the closing edge.
    pub fn segments(&self, n: usize) -> Result<Vec<Segment>, String> {
        if !(8..=4096).contains(&n) || self.sides.is_empty() || self.sides.len() > 10000 {
            return Err("Invalid contour or curve resolution".into());
        }
        let mut out = vec![];
        for (i, s) in self.sides.iter().enumerate() {
            let a = s.start;
            let b = self.sides[(i + 1) % self.sides.len()].start;
            let error = || format!("Invalid side {} at {a:?}", s.id);
            if !a.iter().all(|v| v.is_finite() && v.abs() < 1e6)
                || !s.sweep.is_finite()
                || s.size.is_some_and(|x| !x.is_finite() || x <= 0.)
                || s.spans.first().map(|v| v.0) != Some(0.)
            {
                return Err(error());
            }
            let center = if let Some(r) = self.circle_radius {
                if self.sides.len() != 1 || !r.is_finite() || r <= EPS || s.sweep != TAU {
                    return Err(error());
                }
                [a[0] - r, a[1]]
            } else {
                if dist(a, b) < EPS || s.sweep.abs() >= TAU {
                    return Err(error());
                }
                let m = interpolate(a, b, 0.5);
                if s.sweep == 0. {
                    m
                } else {
                    let k = 0.5 / (s.sweep * 0.5).tan();
                    [m[0] - k * (b[1] - a[1]), m[1] + k * (b[0] - a[0])]
                }
            };
            let point = |t: f64| {
                if t == 0. {
                    return a;
                }
                if t == 1. {
                    return b;
                }
                if s.sweep == 0. {
                    return interpolate(a, b, t);
                }
                let (sin, cos) = (s.sweep * t).sin_cos();
                let x = a[0] - center[0];
                let y = a[1] - center[1];
                [center[0] + x * cos - y * sin, center[1] + x * sin + y * cos]
            };
            let mut size = s.size.unwrap_or(f64::INFINITY);
            if s.sweep != 0. {
                size = size.min(TAU * dist(center, a) / n as f64)
            }
            for (j, &(t, tag)) in s.spans.iter().enumerate() {
                let end = s.spans.get(j + 1).map_or(1., |v| v.0);
                if !(t < end && end <= 1.) {
                    return Err(error());
                }
                let count =
                    (((end - t) * s.sweep.abs() / TAU * n as f64 - 1e-12).ceil() as usize).max(1);
                if out.len() + count > 100000 {
                    return Err(format!("Too many segments near side {}", s.id));
                }
                let mut p = point(t);
                for k in 1..=count {
                    let q = point(t + (end - t) * k as f64 / count as f64);
                    if !dist(p, q).is_finite() || dist(p, q) < EPS {
                        return Err(error());
                    }
                    out.push(Segment {
                        a: p,
                        b: q,
                        tag,
                        side: s.id,
                        size,
                    });
                    p = q;
                }
            }
        }
        Ok(out)
    }
    pub fn validate(&self) -> Result<(), String> {
        let edges = self.segments(128)?;
        let mut ids = std::collections::BTreeSet::new();
        for s in &self.sides {
            if !ids.insert(s.id) {
                return Err(format!("Duplicate side {}", s.id));
            }
        }
        let mut sorted: Vec<_> = (0..edges.len()).collect();
        sorted.sort_by(|&i, &j| {
            let low = |k: usize| edges[k].a[0].min(edges[k].b[0]);
            low(i).total_cmp(&low(j))
        });
        for (k, &i) in sorted.iter().enumerate() {
            let e = edges[i];
            for &j in &sorted[k + 1..] {
                let f = edges[j];
                if f.a[0].min(f.b[0]) > e.a[0].max(e.b[0]) {
                    break;
                }
                if (i + 1) % edges.len() == j || (j + 1) % edges.len() == i {
                    continue;
                }
                if e.a[1].max(e.b[1]) < f.a[1].min(f.b[1])
                    || f.a[1].max(f.b[1]) < e.a[1].min(e.b[1])
                {
                    continue;
                }
                if cross(e.a, e.b, f.a) * cross(e.a, e.b, f.b) <= 0.
                    && cross(f.a, f.b, e.a) * cross(f.a, f.b, e.b) <= 0.
                {
                    return Err(format!(
                        "Sides {} and {} intersect near {:?}",
                        e.side, f.side, e.a
                    ));
                }
            }
        }
        if edges
            .iter()
            .map(|e| cross(edges[0].a, e.a, e.b))
            .sum::<f64>()
            .abs()
            < 2. * EPS * EPS
        {
            return Err(format!("Zero area near side {}", edges[0].side));
        }
        Ok(())
    }
}
pub fn contains(edges: &[Segment], p: Point) -> bool {
    edges
        .iter()
        .filter(|e| {
            (e.a[1] > p[1]) != (e.b[1] > p[1]) && (cross(e.a, e.b, p) > 0.) == (e.b[1] > e.a[1])
        })
        .count()
        % 2
        == 1
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stable_arc_and_circle() {
        let mut c = Contour::rectangle(5, [0., 0.], 1., 1., Some(0));
        c.sides[1].sweep = TAU / 2.;
        c.sides[1].split(0.5, 20).unwrap();
        c.translate([2., 3.]);
        c.sides[2].start[0] += 0.01;
        c.validate().unwrap();
        let e = c.segments(32).unwrap();
        assert_eq!(e[10].tag, 20);
        assert_eq!(e[10].side, 6);
        assert!(contains(&e, [3.2, 3.5]));
        let mut hole = Contour::circle(22, [0., 0.], 1., None);
        hole.sides[0].split(0.25, 23).unwrap();
        hole.validate().unwrap();
        assert_eq!(hole.segments(32).unwrap()[8].tag, 23);
    }
    #[test]
    fn invalid_contours() {
        let c = Contour::polygon(1, &[[0., 0.], [1., 1.], [0., 1.], [1., 0.]], None);
        assert!(c.validate().unwrap_err().contains("1 and 3"));
        assert!(Contour::circle(2, [1., 1.], 0., None).validate().is_err());
    }
}
