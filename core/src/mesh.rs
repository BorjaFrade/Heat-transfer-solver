//! Deterministic constrained mesh in SI units. No GUI state or solver data.
use crate::geometry::*;
use spade::{
    AngleLimit, ConstrainedDelaunayTriangulation as Cdt, Point2, RefinementParameters,
    Triangulation,
};
use std::{
    collections::BTreeMap,
    sync::atomic::{AtomicBool, Ordering},
    time::{Duration, Instant},
};
#[derive(Clone, Debug)]
pub struct Sizing {
    pub max: f64,
    pub growth: f64,
    pub segments: usize,
    pub across: usize,
    pub limit: usize,
    pub timeout: Duration,
}
#[derive(Clone, Copy)]
pub enum Level {
    Coarse,
    Normal,
    Fine,
}
impl Sizing {
    pub fn new(short: f64, level: Level) -> Self {
        let segments = match level {
            Level::Coarse => 16,
            Level::Normal => 32,
            Level::Fine => 64,
        };
        Self {
            max: short / 12. * 32. / segments as f64,
            growth: 0.2,
            segments,
            across: 3,
            limit: 1000000,
            timeout: Duration::from_secs(10),
        }
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Triangle {
    pub nodes: [usize; 3],
    pub material: usize,
    pub region: usize,
}
#[derive(Clone, Debug, PartialEq)]
pub struct Mesh {
    pub points: Vec<Point>,
    pub triangles: Vec<Triangle>,
    pub boundary: Vec<([usize; 2], Tag)>,
    pub lines: Vec<([usize; 2], Tag)>,
    pub min_angle: f64,
    pub min_size: f64,
    pub max_size: f64,
    pub merged: usize,
}
fn xy(p: Point2<f64>) -> Point {
    [p.x, p.y]
}
pub fn distance(p: Point, a: Point, b: Point) -> f64 {
    let x = b[0] - a[0];
    let y = b[1] - a[1];
    let d = x * x + y * y;
    if d == 0. {
        return dist(p, a);
    }
    dist(
        p,
        interpolate(
            a,
            b,
            (((p[0] - a[0]) * x + (p[1] - a[1]) * y) / d).clamp(0., 1.),
        ),
    )
}
fn region(rings: &[Vec<Segment>], p: Point) -> Option<usize> {
    if !contains(&rings[0], p) {
        return None;
    }
    Some(
        (1..rings.len())
            .rev()
            .find(|&i| contains(&rings[i], p))
            .unwrap_or(0),
    )
}
type Grid = BTreeMap<(i64, i64), Vec<spade::handles::FixedVertexHandle>>;
fn insert(
    c: &mut Cdt<Point2<f64>>,
    grid: &mut Grid,
    p: Point,
    merged: &mut usize,
) -> Result<spade::handles::FixedVertexHandle, String> {
    let x = (p[0] / EPS).floor() as i64;
    let y = (p[1] / EPS).floor() as i64;
    for i in x - 1..=x + 1 {
        for j in y - 1..=y + 1 {
            if let Some(list) = grid.get(&(i, j)) {
                for &v in list {
                    let q = xy(c.vertex(v).position());
                    if dist(p, q) < EPS {
                        if p != q {
                            *merged += 1
                        }
                        return Ok(v);
                    }
                }
            }
        }
    }
    let v = c
        .insert(Point2::new(p[0], p[1]))
        .map_err(|_| format!("Invalid vertex {p:?}"))?;
    grid.entry((x, y)).or_default().push(v);
    Ok(v)
}
pub fn generate(
    contours: &[Contour],
    spots: &[Point],
    lines: &[(Point, Point, Tag)],
    s: &Sizing,
    cancel: &AtomicBool,
) -> Result<Mesh, String> {
    let start = Instant::now();
    let check = |n: usize| -> Result<(), String> {
        if cancel.load(Ordering::Relaxed) {
            return Err("Meshing cancelled".into());
        }
        if n > s.limit {
            return Err(format!("Mesh exceeds {} nodes. Increase spacing.", s.limit));
        }
        if start.elapsed() > s.timeout {
            return Err("Mesh time limit exceeded. Simplify the geometry.".into());
        }
        Ok(())
    };
    check(0)?;
    if contours.is_empty()
        || !s.max.is_finite()
        || s.max < EPS
        || !s.growth.is_finite()
        || s.growth <= 0.
        || s.across == 0
        || s.limit > 1000000
    {
        return Err("Invalid mesh settings or missing outline".into());
    }
    let mut rings = vec![];
    let mut ids = std::collections::BTreeSet::new();
    for shape in contours {
        check(0)?;
        shape.validate()?;
        for side in &shape.sides {
            if !ids.insert(side.id) {
                return Err(format!("Duplicate side {}", side.id));
            }
        }
        rings.push(shape.segments(s.segments)?);
    }
    let segments: Vec<_> = rings.iter().flatten().copied().collect();
    let mut details: Vec<_> = segments
        .iter()
        .filter(|e| e.size < s.max)
        .map(|e| (e.a, e.b, e.size))
        .collect();
    // Samples of opposing walls constrain both banks of narrow channels.
    for (i, e) in segments.iter().enumerate() {
        if i % 64 == 0 {
            check(0)?
        }
        for f in &segments[i + 1..] {
            if e.side == f.side || e.a == f.b || e.b == f.a || e.a == f.a || e.b == f.b {
                continue;
            }
            let u = [e.b[0] - e.a[0], e.b[1] - e.a[1]];
            let v = [f.b[0] - f.a[0], f.b[1] - f.a[1]];
            if (u[0] * v[1] - u[1] * v[0]).abs() > 0.25 * dist(e.a, e.b) * dist(f.a, f.b) {
                continue;
            }
            for (a, b) in [(e, f), (f, e)] {
                for p in [a.a, a.b] {
                    let d = distance(p, b.a, b.b);
                    if d > EPS * 4.
                        && d < s.max * s.across as f64
                        && d < dist(a.a, a.b).max(dist(b.a, b.b)) * 2.
                    {
                        let normal = cross(b.a, b.b, p).abs() / dist(b.a, b.b);
                        if normal > d * 0.999 {
                            let end = if p == a.a { a.b } else { a.a };
                            let len = dist(p, end);
                            let extent = [b.a, b.b]
                                .into_iter()
                                .map(|q| {
                                    ((q[0] - p[0]) * (end[0] - p[0])
                                        + (q[1] - p[1]) * (end[1] - p[1]))
                                        / (len * len)
                                })
                                .fold(0., f64::max)
                                .min(1.);
                            details.push((p, interpolate(p, end, extent), d / s.across as f64))
                        }
                    }
                }
            }
        }
    }
    for &p in spots {
        details.push((p, p, s.max / 8.))
    }
    let size = |p: Point| {
        details
            .iter()
            .fold(s.max, |h, &(a, b, r)| {
                h.min(r + s.growth * distance(p, a, b))
            })
            .max(EPS)
    };
    let mut c = Cdt::<Point2<f64>>::new();
    let mut grid = Grid::new();
    let mut merged = 0;
    let mut constraints = vec![];
    for &(a, b, _) in lines {
        if dist(a, b) < EPS {
            return Err("Degenerate line constraint".into());
        }
    }
    for (a, b) in segments
        .iter()
        .map(|e| (e.a, e.b))
        .chain(lines.iter().map(|&(a, b, _)| (a, b)))
    {
        if !a
            .into_iter()
            .chain(b)
            .all(|x| x.is_finite() && x.abs() < 1e6)
        {
            return Err("Invalid constraint".into());
        }
        let mut stack = vec![(a, b)];
        while let Some((a, b)) = stack.pop() {
            check(c.num_vertices())?;
            let m = interpolate(a, b, 0.5);
            if dist(a, b) > 1.1 * size(m) {
                if m == a || m == b {
                    return Err(format!("Detail below numerical resolution near {m:?}"));
                }
                stack.push((m, b));
                stack.push((a, m));
                continue;
            }
            let v = insert(&mut c, &mut grid, a, &mut merged)?;
            let w = insert(&mut c, &mut grid, b, &mut merged)?;
            if v != w {
                constraints.push((v, w))
            }
        }
    }
    for &p in spots {
        if !p.iter().all(|v| v.is_finite() && v.abs() < 1e6) {
            return Err("Invalid point constraint".into());
        }
        insert(&mut c, &mut grid, p, &mut merged)?;
        check(c.num_vertices())?;
    }
    for (v, w) in constraints {
        check(c.num_vertices())?;
        c.add_constraint_and_split(v, w, |p| p);
    }
    // Stagger rows on plain boxes to avoid ambiguous diagonals on square grids.
    if segments.len() == 4
        && details.is_empty()
        && lines.is_empty()
        && segments
            .iter()
            .all(|e| e.a[0] == e.b[0] || e.a[1] == e.b[1])
    {
        let a = segments[0].a;
        let b = segments[2].a;
        let counts = [0, 1]
            .map(|i| (((b[i] - a[i]).abs() / (1.1 * s.max)).log2().ceil().max(0.)).exp2() as usize);
        let [nx, ny] = counts;
        check(nx.saturating_mul(ny))?;
        for j in 1..ny {
            check(c.num_vertices())?;
            let shift = 0.5 * (j % 2) as f64;
            for i in 0..nx {
                if shift == 0. && i == 0 {
                    continue;
                }
                let p = [
                    a[0] + (b[0] - a[0]) * (i as f64 + shift) / nx as f64,
                    a[1] + (b[1] - a[1]) * j as f64 / ny as f64,
                ];
                insert(&mut c, &mut grid, p, &mut merged)?;
            }
        }
    }
    // Subdivide long unconstrained edges in deterministic batches. Each
    // midpoint is inside the same material as its parent edge.
    loop {
        check(c.num_vertices())?;
        let mut batch = vec![];
        for (i, e) in c.undirected_edges().enumerate() {
            if i % 512 == 0 {
                check(c.num_vertices() + batch.len())?
            }
            if e.is_constraint_edge() {
                continue;
            }
            let p = xy(e.center());
            if e.length_2() > 1.24 * size(p).powi(2)
                && region(&rings, p).is_some_and(|r| contours[r].material.is_some())
            {
                batch.push(p)
            }
        }
        if batch.is_empty() {
            break;
        }
        check(c.num_vertices() + batch.len())?;
        let before = c.num_vertices();
        for (i, p) in batch.into_iter().enumerate() {
            if i % 256 == 0 {
                check(c.num_vertices())?
            }
            // Adjacent long edges can have almost identical midpoints.
            // Recheck the containing face after earlier insertions.
            use spade::PositionInTriangulation::*;
            let near = |q| dist(p, xy(q)) < 0.52 * size(p);
            let crowded = match c.locate(Point2::new(p[0], p[1])) {
                OnFace(f) => c.face(f).positions().into_iter().any(near),
                OnEdge(e) => c.directed_edge(e).positions().into_iter().any(near),
                _ => true,
            };
            if crowded {
                continue;
            }
            c.insert(Point2::new(p[0], p[1]))
                .map_err(|_| "Invalid refinement point")?;
        }
        if c.num_vertices() == before {
            break;
        }
    }
    loop {
        check(c.num_vertices())?;
        let budget = (s.limit - c.num_vertices()).min(1024);
        if budget == 0 {
            return Err("Mesh node limit reached during angle refinement".into());
        }
        let result = c.refine(
            RefinementParameters::new()
                .exclude_outer_faces(true)
                .with_angle_limit(AngleLimit::from_deg(20.))
                .with_min_required_area(EPS * EPS)
                .with_max_additional_vertices(budget),
        );
        if result.refinement_complete {
            break;
        }
    }
    check(c.num_vertices())?;
    let mut mesh = Mesh {
        points: vec![],
        triangles: vec![],
        lines: vec![],
        boundary: vec![],
        min_angle: 180.,
        min_size: f64::INFINITY,
        max_size: 0.,
        merged,
    };
    let mut remap = BTreeMap::new();
    let mut edges = BTreeMap::new();
    for (i, f) in c.inner_faces().enumerate() {
        if i % 512 == 0 {
            check(c.num_vertices())?
        }
        let [a, b, d] = f.positions().map(xy);
        // Interpolated points on the same CAD chord may differ by a few
        // ulps after translation. Such slivers have no resolvable height.
        let longest = dist(a, b).max(dist(a, d)).max(dist(b, d));
        if cross(a, b, d).abs() <= (EPS * EPS).max(1e-12 * longest * longest) {
            continue;
        }
        let Some(r) = region(&rings, xy(f.center())) else {
            continue;
        };
        let Some(material) = contours[r].material else {
            continue;
        };
        let nodes = f.vertices().map(|v| {
            *remap.entry(v.index()).or_insert_with(|| {
                mesh.points.push(xy(v.position()));
                mesh.points.len() - 1
            })
        });
        mesh.triangles.push(Triangle {
            nodes,
            material,
            region: r,
        });
        for k in 0..3 {
            let a = nodes[k];
            let b = nodes[(k + 1) % 3];
            let d = nodes[(k + 2) % 3];
            let (p, q, t) = (mesh.points[a], mesh.points[b], mesh.points[d]);
            let l = dist(p, q);
            mesh.min_size = mesh.min_size.min(l);
            mesh.max_size = mesh.max_size.max(l);
            let dot = (q[0] - p[0]) * (t[0] - p[0]) + (q[1] - p[1]) * (t[1] - p[1]);
            mesh.min_angle = mesh
                .min_angle
                .min(cross(p, q, t).abs().atan2(dot).to_degrees());
            *edges.entry([a.min(b), a.max(b)]).or_insert(0) += 1;
        }
    }
    if mesh.triangles.is_empty() {
        return Err("No solid triangles in part".into());
    }
    for (edge, count) in edges {
        let [p, q] = edge.map(|i| mesh.points[i]);
        let on = |a, b| distance(p, a, b) < 2. * EPS && distance(q, a, b) < 2. * EPS;
        if count == 1 {
            let e = segments
                .iter()
                .rev()
                .find(|e| on(e.a, e.b))
                .ok_or_else(|| format!("Unmatched boundary at {p:?}"))?;
            mesh.boundary.push((edge, e.tag))
        }
        for &(a, b, tag) in lines {
            if on(a, b) {
                mesh.lines.push((edge, tag))
            }
        }
    }
    check(c.num_vertices())?;
    Ok(mesh)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn plate() -> Contour {
        Contour::rectangle(0, [0., 0.], 0.1, 0.05, Some(0))
    }
    fn mesh(c: &[Contour]) -> Mesh {
        generate(
            c,
            &[],
            &[],
            &Sizing::new(0.05, Level::Normal),
            &AtomicBool::new(false),
        )
        .unwrap()
    }
    #[test]
    fn hole() {
        let shapes = [plate(), Contour::circle(4, [0.05, 0.025], 0.002, None)];
        let m = mesh(&shapes);
        eprintln!(
            "hole {} {} {} {}",
            m.points.len(),
            m.min_angle,
            m.min_size,
            m.max_size
        );
        assert_eq!(m, mesh(&shapes));
        assert!(m.min_angle >= 19.999 && m.points.len() < 1500);
    }
    #[test]
    fn overlaps() {
        let m = mesh(&[
            plate(),
            Contour::rectangle(4, [0.02, 0.], 0.01, 0.035, None),
            Contour::rectangle(8, [0.025, 0.01], 0.01, 0.03, Some(1)),
        ]);
        let area = m
            .triangles
            .iter()
            .map(|t| {
                let [a, b, c] = t.nodes.map(|i| m.points[i]);
                cross(a, b, c).abs() * 0.5
            })
            .sum::<f64>();
        assert!((area - 0.004775).abs() < 1e-12);
        assert!(m.triangles.iter().any(|t| t.material == 1));
    }
    #[test]
    fn difficult_geometry() {
        let wall = Contour::rectangle(10, [0.012, 0.0002], 0.018, 0.01, None);
        let m = mesh(&[plate(), wall]);
        assert!(
            m.points
                .iter()
                .filter(|p| p[0] > 0.018 && p[0] < 0.023 && p[1] > EPS && p[1] < 0.0002 - EPS)
                .count()
                > 60
        );
        let c = Contour::circle(10, [0.01, 0.025], 0.01, None);
        let tangent = mesh(&[plate(), c]);
        assert!(tangent.boundary.iter().any(|e| e.1 == 10));
        let vertices: Vec<_> = (0..2000)
            .map(|i| {
                let t = std::f64::consts::TAU * i as f64 / 2000.;
                [0.02 * t.cos(), 0.02 * t.sin()]
            })
            .collect();
        assert!(
            mesh(&[Contour::polygon(1, &vertices, Some(0))])
                .points
                .len()
                >= 2000
        );
        let spiral = [
            [0., 0.],
            [8., 0.],
            [8., 8.],
            [2., 8.],
            [2., 2.],
            [6., 2.],
            [6., 6.],
            [4., 6.],
            [4., 4.],
            [5., 4.],
            [5., 3.],
            [3., 3.],
            [3., 7.],
            [7., 7.],
            [7., 1.],
            [1., 1.],
            [1., 9.],
            [0., 9.],
        ];
        mesh(&[Contour::polygon(
            1,
            &spiral.map(|p| p.map(|v| v * 0.005)),
            Some(0),
        )]);
    }
    #[test]
    fn limits() {
        let mut s = Sizing::new(0.05, Level::Normal);
        let run =
            |s: &Sizing, c| generate(&[plate()], &[], &[], s, &AtomicBool::new(c)).unwrap_err();
        assert!(run(&s, true).contains("cancel"));
        s.limit = 10;
        assert!(run(&s, false).contains("nodes"));
        s.timeout = Duration::ZERO;
        assert!(run(&s, false).contains("time"));
    }
}

#[test]
fn large_mesh_and_near_duplicate() {
    let s = Sizing {
        max: 0.00055,
        ..Sizing::new(0.05, Level::Normal)
    };
    let start = Instant::now();
    let m = generate(
        &[Contour::rectangle(0, [0., 0.], 0.1, 0.05, Some(0))],
        &[[0., 0.], [EPS / 2., 0.]],
        &[],
        &s,
        &AtomicBool::new(false),
    )
    .unwrap();
    eprintln!("mesh {} nodes in {:?}", m.points.len(), start.elapsed());
    assert!(m.merged > 0 && m.points.len() > 20000);
}

#[test]
fn layered_node_budget() {
    // The staggered interior starts with at most nx*ny points.
    // Count refinement vertices as they are generated.
    let s = Sizing {
        max: 0.004,
        limit: 1_000_000 / 904,
        ..Sizing::new(0.08, Level::Normal)
    };
    let m = generate(
        &[Contour::rectangle(0, [0., 0.], 0.12, 0.08, Some(0))],
        &[],
        &[],
        &s,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(m.points.len() * 904, 998_920);
}
