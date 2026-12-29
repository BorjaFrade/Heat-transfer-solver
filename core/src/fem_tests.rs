use super::*;
use crate::mesh::{Level, Level::*, Sizing, generate};
use std::sync::atomic::AtomicBool;
fn rect(w: f64, h: f64) -> Contour {
    Contour::rectangle(0, [0., 0.], w, h, Some(0))
}
fn mesh(c: &[Contour], short: f64, level: Level) -> Mesh {
    generate(
        c,
        &[],
        &[],
        &Sizing::new(short, level),
        &AtomicBool::new(false),
    )
    .unwrap()
}
fn solve(m: &Mesh, p: &Problem) -> (Vec<f64>, Balance) {
    // Independent steady solve of the same reduced rows, without a time term.
    let mut model = p.assemble(m, Integration::default()).unwrap();
    let s = &mut model.session;
    let mut x: Vec<_> = s.rows.iter().map(|r| r.source).collect();
    for r in &mut s.rows {
        r.mass = 0.
    }
    s.factor.solve(&s.rows, 1., "Cholesky", &mut x).unwrap();
    for (&i, v) in model.free.iter().zip(x) {
        model.temperature[i] = v
    }
    let b = model.balance(&model.temperature, 0.);
    let total = b.inward.values().sum::<f64>();
    assert!(total.abs() < 1e-6, "{total}");
    (model.temperature, b)
}
fn rel(x: f64, y: f64) -> f64 {
    (x / y - 1.).abs()
}
fn maximum(t: &[f64]) -> f64 {
    t.iter().copied().fold(f64::NEG_INFINITY, f64::max)
}
#[test]
fn cotangents_and_stencil() {
    for p in [
        [[0., 0.], [2., 0.], [0.2, 0.3]],
        [[0., 0.], [1., 0.], [1., 1.]],
    ] {
        let (_, g) = element(p, 45.);
        for i in 0..3 {
            let a = p[i];
            let b = p[(i + 1) % 3];
            let c = p[(i + 2) % 3];
            let cot = ((b[0] - a[0]) * (c[0] - a[0]) + (b[1] - a[1]) * (c[1] - a[1]))
                / cross(a, b, c).abs();
            assert!((g[i] - 22.5 * cot).abs() < 1e-12);
        }
    }
    let (_, g) = element([[0., 0.], [1., 0.], [1., 1.]], 45.);
    assert_eq!(g, [22.5, 0., 22.5]);
}
#[test]
fn rotated() {
    let mut c = rect(0.01, 0.01);
    let (s, k) = std::f64::consts::FRAC_PI_6.sin_cos();
    for v in &mut c.sides {
        let [x, y] = v.start;
        v.start = [k * x - s * y, s * x + k * y]
    }
    let m = mesh(&[c], 0.01, Normal);
    let mut p = Problem::default();
    p.sides.insert(3, Boundary::fixed(100.));
    p.sides.insert(1, Boundary::fixed(20.));
    let (t, b) = solve(&m, &p);
    let err = m
        .points
        .iter()
        .zip(t)
        .map(|(&[x, y], v)| rel(v, 100. - 8000. * (x * k + y * s)))
        .fold(0., f64::max);
    let flux = rel(b.inward[&Port::Side(3)], 3600.);
    eprintln!("rotated {err:e} {flux:e}");
    assert!(err.max(flux) < 1e-9);
}
#[test]
fn wall() {
    let c = rect(0.01, 0.01);
    let mut p = Problem::default();
    p.sides.insert(3, Boundary::flux(1e5));
    p.sides.insert(1, Boundary::fixed(20.));
    let m = mesh(std::slice::from_ref(&c), 0.01, Normal);
    let (t, _) = solve(&m, &p);
    assert!((maximum(&t) - (20. + 1000. / 45.)).abs() < 1e-6);
    p.sides.insert(3, Boundary::fixed(20.));
    p.lines.insert(42, 1e5);
    let line = generate(
        std::slice::from_ref(&c),
        &[],
        &[([0.005, 0.], [0.005, 0.01], 42)],
        &Sizing::new(0.01, Normal),
        &AtomicBool::new(false),
    )
    .unwrap();
    let (t, _) = solve(&line, &p);
    assert!((maximum(&t) - (20. + 250. / 45.)).abs() < 1e-6);
    p.volume.insert(0, 1e8);
    let mut errors = vec![];
    for level in [Coarse, Normal, Fine] {
        let m = mesh(std::slice::from_ref(&c), 0.01, level);
        let (t, _) = solve(&m, &p);
        let error = (maximum(&t) - (20. + 1e4 / 360.)).abs();
        errors.push(error);
    }
    eprintln!("generation {errors:?}");
    assert!(errors[1] < 0.05);
    for pair in errors.windows(2) {
        assert!(((pair[0] / pair[1]).log2() - 2.).abs() < 0.1)
    }
}
#[test]
fn circles() {
    for level in [Normal, Fine] {
        let mut p = Problem::default();
        p.sides.insert(0, Boundary::fixed(20.));
        p.sides.insert(1, Boundary::fixed(100.));
        let outer = Contour::circle(0, [0., 0.], 0.02, Some(0));
        let m = mesh(
            &[outer.clone(), Contour::circle(1, [0.012, 0.], 0.002, None)],
            0.04,
            level,
        );
        let (t, b) = solve(&m, &p);
        let q = b.inward[&Port::Side(1)];
        eprintln!(
            "eccentric {q} range {} {}",
            t.iter().copied().fold(f64::INFINITY, f64::min),
            maximum(&t)
        );
        assert!(rel(q, 12244.97) < if matches!(level, Normal) { 0.01 } else { 0.006 });
        let m = mesh(
            &[outer, Contour::circle(1, [0., 0.], 0.01, None)],
            0.04,
            level,
        );
        p.sides.insert(0, Boundary::air(100., 20.));
        p.sides.insert(1, Boundary::air(200., 100.));
        let (_, b) = solve(&m, &p);
        let q = b.inward[&Port::Side(1)];
        eprintln!("annulus {q}");
        assert!(rel(q, 495.03) < 0.005);
    }
}
#[test]
fn insulated_hole() {
    for level in [Normal, Fine] {
        let m = mesh(
            &[
                rect(0.1, 0.05),
                Contour::circle(4, [0.05, 0.025], 0.002, None),
            ],
            0.05,
            level,
        );
        let mut p = Problem::default();
        p.sides.insert(3, Boundary::fixed(100.));
        p.sides.insert(1, Boundary::fixed(20.));
        let (t, _) = solve(&m, &p);
        let peak = m
            .triangles
            .iter()
            .map(|tri| {
                let [i, j, k] = tri.nodes;
                let [a, b, c] = tri.nodes.map(|i| m.points[i]);
                let grad = |d: usize| {
                    ((t[j] - t[i]) * (c[d] - a[d]) - (t[k] - t[i]) * (b[d] - a[d])) / cross(a, b, c)
                };
                45. * grad(0).hypot(grad(1))
            })
            .fold(0., f64::max);
        eprintln!("peak {peak} nodes {}", m.points.len());
        assert!(rel(peak, 72000.) < if matches!(level, Normal) { 0.04 } else { 0.02 });
    }
}
#[test]
fn fins() {
    for faces in [false, true] {
        let w = if faces { 0.01 } else { 0.004 };
        let m = mesh(&[rect(w, 0.04)], w, Normal);
        let mut p = Problem {
            materials: vec![(205., 2.42e6)],
            ..Default::default()
        };
        p.sides.insert(0, Boundary::fixed(90.));
        let air = Boundary::air(50., 20.);
        if faces {
            p.thickness = 0.004;
            p.faces = [air; 2]
        } else {
            p.sides.insert(1, air);
            p.sides.insert(3, air);
        }
        let (_, b) = solve(&m, &p);
        let q = b.inward[&Port::Side(0)];
        eprintln!("fin {q}");
        assert!(rel(q, if faces { 2.63106 } else { 263.106 }) < 0.002);
    }
}
#[test]
fn sink() {
    for level in [Normal, Fine] {
        let mut c = vec![rect(0.1, 0.05)];
        let mut p = Problem {
            materials: vec![(205., 2.42e6)],
            ..Default::default()
        };
        p.sides.insert(2, Boundary::fixed(90.));
        p.sides.insert(0, Boundary::air(2000., 20.));
        for j in 1..=5 {
            c.push(Contour::rectangle(
                4 * j,
                [0.01 + 0.018 * (j - 1) as f64, 0.],
                0.008,
                0.036,
                None,
            ));
            for tag in 4 * j..4 * j + 4 {
                p.sides.insert(tag, Boundary::air(2000., 20.));
            }
        }
        let m = mesh(&c, 0.05, level);
        let (t, b) = solve(&m, &p);
        let q = b.inward[&Port::Side(2)];
        assert!(t.iter().all(|v| (20. - 1e-8..=90. + 1e-8).contains(v)));
        let a = m.sample(&t, [0.023, 0.042]).unwrap();
        let b = m.sample(&t, [0.023, 0.004]).unwrap();
        eprintln!("sink {q} {a} {b} n={}", t.len());
        let scale = if matches!(level, Normal) { 1. } else { 0.5 };
        assert!(
            rel(q, 27040.) < 0.01 * scale
                && (a - 79.11).abs() < 0.3 * scale
                && (b - 37.37).abs() < 0.3 * scale
        );
    }
}
#[test]
fn disk() {
    for level in [Normal, Fine] {
        let m = generate(
            &[Contour::circle(0, [0., 0.], 0.02, Some(0))],
            &[[0., 0.]],
            &[],
            &Sizing::new(0.04, level),
            &AtomicBool::new(false),
        )
        .unwrap();
        let center = m.points.iter().position(|&p| p == [0., 0.]).unwrap();
        let mut p = Problem::default();
        p.sides.insert(0, Boundary::fixed(20.));
        p.watts.insert(center, 1000.);
        let (t, _) = solve(&m, &p);
        let err = (0..360)
            .map(|i| {
                let a = (i as f64).to_radians();
                (m.sample(&t, [0.004 * a.cos(), 0.004 * a.sin()]).unwrap() - 25.6922).abs()
            })
            .fold(0., f64::max);
        eprintln!("disk {err}");
        assert!(err < if matches!(level, Normal) { 0.15 } else { 0.08 });
    }
}

#[test]
fn extrusion() {
    let m = mesh(&[rect(0.01, 0.01)], 0.01, Coarse);
    let mut p = Problem {
        thickness: 0.01,
        ..Default::default()
    };
    p.sides.insert(0, Boundary::fixed(100.));
    p.sides.insert(1, Boundary::air(200., 20.));
    let (plate, _) = solve(&m, &p);
    p.layers = 6;
    let (block, _) = solve(&m, &p);
    let err = block
        .iter()
        .zip(plate.iter().cycle())
        .map(|(x, y)| (x - y).abs())
        .fold(0., f64::max);
    assert!(err < 1e-8);
    p.sides.clear();
    p.faces = [Boundary::fixed(100.), Boundary::fixed(20.)];
    let (t, b) = solve(&m, &p);
    let zerr = t
        .chunks(plate.len())
        .enumerate()
        .flat_map(|(z, v)| {
            v.iter()
                .map(move |x| (x - (100. - 80. * (z as f64 + 0.5) / 6.)).abs())
        })
        .fold(0., f64::max);
    eprintln!("extrusion {err:e} axial {zerr:e}");
    assert!(zerr < 1e-8);
    assert!(rel(b.inward[&Port::Face(0)], 36.) < 1e-9);
}
#[test]
fn side_conditions_and_corners() {
    let mut hole = Contour::rectangle(4, [0.003, 0.003], 0.004, 0.004, None);
    hole.translate([0.0001, 0.]);
    hole.sides[1].start[0] += 0.0001;
    let m = mesh(&[rect(0.01, 0.01), hole], 0.01, Normal);
    let mut p = Problem::default();
    p.sides.insert(4, Boundary::fixed(100.));
    p.sides.insert(5, Boundary::flux(1000.));
    p.sides.insert(6, Boundary::air(200., 20.));
    let (t, b) = solve(&m, &p);
    assert!(b.inward[&Port::Side(4)] > 0.);
    assert_eq!(b.inward[&Port::Side(7)], 0.);
    assert!(rel(b.inward[&Port::Side(5)], 1000. * 0.004_f64.hypot(0.0001)) < 1e-9);
    let conv = m
        .boundary
        .iter()
        .filter(|e| e.1 == 6)
        .map(|&([i, j], _)| 200. * dist(m.points[i], m.points[j]) * (20. - (t[i] + t[j]) / 2.))
        .sum::<f64>();
    assert!((conv - b.inward[&Port::Side(6)]).abs() < 1e-9);
    p.sides.insert(5, Boundary::fixed(20.));
    let (t, _) = solve(&m, &p);
    let i = m
        .points
        .iter()
        .position(|&x| dist(x, [0.0072, 0.003]) < EPS)
        .unwrap();
    assert_eq!(t[i], 60.);
}
#[test]
fn energy_every_step() {
    let spot = [0.004, 0.004];
    let m = generate(
        &[rect(0.01, 0.01)],
        &[spot],
        &[([0., 0.005], [0.01, 0.005], 7)],
        &Sizing::new(0.01, Coarse),
        &AtomicBool::new(false),
    )
    .unwrap();
    let mut p = Problem {
        thickness: 0.002,
        faces: [Boundary::air(50., 21.); 2],
        ..Default::default()
    };
    p.sides.insert(0, Boundary::fixed(90.));
    p.sides.insert(
        1,
        Boundary {
            flux: 5000.,
            ..Boundary::air(100., 19.)
        },
    );
    p.sides.insert(2, Boundary::flux(-100.));
    p.volume.insert(0, 1e6);
    p.lines.insert(7, 10000.);
    let i = m.points.iter().position(|&p| dist(p, spot) < EPS).unwrap();
    p.watts.insert(i, 5.);
    p.fixed.insert(
        m.points
            .iter()
            .position(|&q| dist(q, [0.01, 0.01]) < EPS)
            .unwrap(),
        40.,
    );
    let mut worst: f64 = 0.;
    for method in ["Cholesky", "LU", "QR", "CG"] {
        for order in 0..=3 {
            for dt in [0., 0.0001] {
                let mut model = p
                    .assemble(
                        &m,
                        Integration {
                            order,
                            dt,
                            method: method.into(),
                            ..Default::default()
                        },
                    )
                    .unwrap();
                for _ in 0..8 {
                    let b = model.step().unwrap();
                    let sum = b.inward.values().sum::<f64>();
                    let err = (b.stored - sum).abs() / sum.abs().max(1e-12);
                    worst = worst.max(err);
                    assert!(err < 1e-8, "{method} {order} {dt} {err:e} {b:?}");
                }
            }
        }
    }
    eprintln!("balance {worst:e}");
}
#[test]
fn hole_transient() {
    let shapes = [
        rect(0.1, 0.05),
        Contour::circle(4, [0.033, 0.025], 0.01, None),
        Contour::rectangle(5, [0.058, 0.014], 0.024, 0.022, Some(1)),
    ];
    let mut p = Problem::default();
    p.materials.push((400., 3.45e6));
    p.sides.insert(3, Boundary::fixed(100.));
    p.sides.insert(1, Boundary::air(200., 20.));
    for level in [Normal, Fine] {
        let m = mesh(&shapes, 0.05, level);
        for (end, a, b) in [(40., 76.4, 20.7), (90., 85., 27.2)] {
            let mut model = p
                .assemble(
                    &m,
                    Integration {
                        end,
                        accuracy: 0.02,
                        ..Default::default()
                    },
                )
                .unwrap();
            while model.time() < end {
                model.step().unwrap();
            }
            let t = &model.temperature;
            let x = m.sample(t, [0.015, 0.025]).unwrap();
            let y = m.sample(t, [0.09, 0.025]).unwrap();
            eprintln!("hole {} {end}: {x} {y}", m.points.len());
            assert!((x - a).abs() < 0.5 && (y - b).abs() < 0.5);
            assert!(t.iter().all(|v| *v >= 20. - 1e-8 && *v <= 100. + 1e-8));
        }
    }
}

#[test]
fn bridge_maximum_principle() {
    let c = [
        rect(0.1, 0.05),
        Contour::rectangle(4, [0., 0.], 0.1, 0.017, None),
        Contour::rectangle(8, [0., 0.033], 0.1, 0.017, None),
        Contour::rectangle(12, [0., 0.], 0.022, 0.05, Some(1)),
        Contour::rectangle(16, [0.078, 0.], 0.022, 0.05, Some(2)),
    ];
    let mut p = Problem {
        materials: vec![(45., 3.75e6), (400., 3.45e6), (205., 2.42e6)],
        ..Default::default()
    };
    p.sides.insert(15, Boundary::fixed(150.));
    p.sides.insert(17, Boundary::fixed(20.));
    for level in [Normal, Fine] {
        let m = mesh(&c, 0.05, level);
        let (t, _) = solve(&m, &p);
        assert!(t.iter().all(|v| (20. - 1e-8..=150. + 1e-8).contains(v)));
    }
}
#[test]
fn graded_explicit_limit() {
    let m = mesh(
        &[
            rect(0.1, 0.05),
            Contour::circle(4, [0.05, 0.025], 0.002, None),
        ],
        0.05,
        Normal,
    );
    let p = Problem::default();
    let model = p
        .assemble(
            &m,
            Integration {
                order: 0,
                dt: 100.,
                ..Default::default()
            },
        )
        .unwrap();
    let limit = model
        .rows
        .iter()
        .map(|r| r.mass / r.sum)
        .fold(f64::INFINITY, f64::min);
    assert_eq!(model.explicit_limit, 0.9 * limit);
    assert_eq!(model.session.dt, model.explicit_limit);
}

#[test]
fn total_heat_only_on_exposed_span() {
    let m = mesh(
        &[
            rect(0.01, 0.01),
            Contour::rectangle(4, [0.004, 0.], 0.002, 0.005, None),
        ],
        0.01,
        Normal,
    );
    let mut p = Problem {
        thickness: 0.003,
        ..Default::default()
    };
    let mut sides = vec![(Boundary::default(), false); 8];
    sides[0] = (Boundary::flux(7.), true);
    sides[2] = (Boundary::fixed(20.), false);
    p.apply_sides(&m, &sides).unwrap();
    assert!((m.lengths()[&0] - 0.008).abs() < 1e-10);
    let (_, b) = solve(&m, &p);
    assert!((b.inward[&Port::Side(0)] - 7.).abs() < 1e-10);
}
