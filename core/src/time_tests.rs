use super::*;

fn bar(n: usize, d: f64, order: u8, dt: f64, end: f64, accuracy: f64) -> Session {
    let demo = n == 3;
    Input {
        loads: None,
        surface: None,
        dims: [n, 1, 1],
        dx: d,
        spacing: Some([d, 0.01, 0.01]),
        geometry: "Block".into(),
        radius: 0.,
        edges: vec![
            (1, 100., 0.),
            (1, if demo { 0. } else { 20. }, 0.),
            (0, 0., 0.),
            (0, 0., 0.),
            (0, 0., 0.),
            (0, 0., 0.),
        ],
        k: vec![if demo { 100. } else { 45. }; n],
        capacity: vec![if demo { 1e6 } else { 3.75e6 }; n],
        initial: vec![if demo { 0. } else { 20. }; n],
        fixed: vec![false; n],
        dt,
        end,
        order,
        accuracy,
        method: "CG".into(),
    }
    .build()
    .unwrap()
}

#[test]
fn three_cells_and_balance() {
    for (order, expected) in [
        [[79.996, 43.326, 13.330], [82.277, 47.888, 15.611]],
        [[72.250, 34., 9.750], [78.513, 41.800, 12.888]],
        [[76.970, 36.364, 10.303], [82.672, 45.587, 14.154]],
        [[78.121, 39.926, 11.781], [78.399, 46.068, 15.085]],
    ]
    .iter()
    .enumerate()
    {
        let mut s = bar(
            3,
            0.01,
            order as u8,
            if order == 0 { 0.25 } else { 1. },
            3.,
            0.1,
        );
        let mut levels = vec![0.];
        while s.time < 3. {
            assert!(s.step());
            let n = levels.len();
            levels.push(s.t.iter().sum());
            let stored = match order {
                1 => levels[n] - levels[n - 1],
                2 if n >= 2 => 1.5 * levels[n] - 2. * levels[n - 1] + 0.5 * levels[n - 2],
                3 if n >= 3 => {
                    (11. * levels[n] - 18. * levels[n - 1] + 9. * levels[n - 2]
                        - 2. * levels[n - 3])
                        / 6.
                }
                _ => continue,
            };
            let heat = 2. * (100. - s.t[0] - s.t[2]);
            let error = (stored / heat - 1.).abs();
            eprintln!("Balance {order} step {n}: {error:e}");
            assert!(error < 1e-8);
        }
        for (t, r) in s.t.iter().zip(expected[1]) {
            assert!((t - r).abs() < 1e-3);
        }
        let mut first = bar(
            3,
            0.01,
            order as u8,
            if order == 0 { 0.25 } else { 1. },
            2.,
            0.1,
        );
        while first.time < 2. {
            assert!(first.step());
        }
        for (t, r) in first.t.iter().zip(expected[0]) {
            assert!((t - r).abs() < 1e-3);
        }
    }
}

// Sine eigenvectors of the cell-centred Dirichlet operator. The highest
// mode has squared norm n instead of n/2 because its samples are ±1.
fn wall_error(s: &Session) -> f64 {
    let n = 40.;
    let phi = |i: usize, j: usize| (PI * j as f64 * (i as f64 + 0.5) / n).sin();
    let steady = |i: usize| 100. - 80. * (i as f64 + 0.5) / n;
    let mut exact: Vec<_> = (0..40).map(steady).collect();
    for j in 1..=40 {
        let decay = (-4. * 12e-6 * s.time / 0.00025_f64.powi(2)
            * (PI * j as f64 / (2. * n)).sin().powi(2))
        .exp();
        let coeff = (0..40).map(|i| (20. - steady(i)) * phi(i, j)).sum::<f64>()
            / if j == 40 { n } else { n / 2. };
        for (i, t) in exact.iter_mut().enumerate() {
            *t += coeff * decay * phi(i, j);
        }
    }
    exact
        .iter()
        .zip(&s.t)
        .map(|(x, y)| (x - y).abs())
        .fold(0., f64::max)
}
#[test]
fn wall_orders() {
    for (order, refs) in [
        (0, vec![0.0107]),
        (1, vec![0.663, 0.333, 0.167]),
        (2, vec![0.0038, 0.00090, 0.00021]),
        (3, vec![0.0077, 0.00098, 0.00012]),
    ] {
        let mut previous: f64 = 0.;
        for (k, reference) in refs.iter().enumerate() {
            let steps = if order == 0 { 1250 } else { 20 << k };
            let mut s = bar(40, 0.00025, order, 2. / steps as f64, 2., 0.1);
            if order == 0 {
                // The independent 1250-step reference has F=0.3072, below
                // 1/3 but above the UI safety margin of 0.30. Test the
                // Euler kernel at exactly that step and the scheduler below.
                let h = 2. / steps as f64;
                for _ in 0..steps {
                    assert!(s.trial(h));
                    for (t, d) in s.t.iter_mut().zip(&s.work) {
                        *t += d;
                    }
                }
                s.time = h * steps as f64;
            } else {
                for _ in 0..steps {
                    assert!(s.step());
                }
            }
            assert_eq!(s.time, 2.);
            let err = wall_error(&s);
            eprintln!("Wall {order} {steps}: {err:.9}");
            assert!((err / reference - 1.).abs() <= 0.05);
            if k > 0 {
                assert!(((previous / err).log2() - order as f64).abs() < 0.2);
            }
            previous = err;
        }
    }
}
#[test]
fn adaptive_wall() {
    let mut previous = f64::INFINITY;
    for (accuracy, reference, steps) in [(0.5, 0.16, 33), (0.1, 0.054, 52), (0.02, 0.027, 86)] {
        let mut s = bar(40, 0.00025, 2, 0., 0.5, accuracy);
        let mut count = 0;
        while s.time < 0.5 {
            assert!(s.step());
            count += 1;
            assert!(count <= 2 * steps);
        }
        let error = wall_error(&s);
        eprintln!("Adaptive {accuracy}: {error:.8} in {count}");
        assert!(error < previous && error <= 2. * reference);
        previous = error;
    }
}
#[test]
fn bounded_wall() {
    for order in 1..=3 {
        for dt in [1., 5., 20.] {
            let mut s = bar(50, 0.001, order, dt, dt * 100., 0.1);
            let eps = if order == 1 { 0. } else { 0.05 };
            for _ in 0..100 {
                assert!(s.step());
                assert!(s.t.iter().all(|t| *t >= 20. - eps && *t <= 100. + eps));
            }
        }
    }
}
#[test]
fn explicit_substeps_respect_the_cap_and_land_on_each_requested_time() {
    let mut s = bar(40, 0.00025, 0, 0.0016, 2., 0.1);
    for i in 1..=1250 {
        assert!(s.step());
        assert!(s.h1 <= 0.0015625 + 1e-15);
        assert!(s.step());
        assert!((s.time - i as f64 * 0.0016).abs() < 1e-12);
    }
    let err = wall_error(&s);
    eprintln!("Substepped Euler {err}");
    assert!((err / 0.0107 - 1.).abs() < 0.05);
}

fn cube(side: usize, method: &str) -> Session {
    let n = side.pow(3);
    Input {
        loads: None,
        surface: None,
        dims: [side; 3],
        dx: 1.,
        spacing: None,
        geometry: "Block".into(),
        radius: 0.,
        edges: vec![
            (1, 100., 0.),
            (1, 20., 0.),
            (0, 0., 0.),
            (0, 0., 0.),
            (0, 0., 0.),
            (0, 0., 0.),
        ],
        k: vec![1.; n],
        capacity: vec![1.; n],
        initial: (0..n)
            .map(|i| 20. + (i * 137 % 791) as f64 / 100.)
            .collect(),
        fixed: vec![false; n],
        dt: 10.,
        end: 0.,
        order: 1,
        accuracy: 0.1,
        method: method.into(),
    }
    .build()
    .unwrap()
}

#[test]
fn reuse_factors() {
    for method in ["LU", "QR", "Cholesky"] {
        let mut s = cube(5, method);
        for _ in 0..5 {
            assert!(s.step());
        }
        assert_eq!(s.factor.builds, 1);
        s.dt *= 2.;
        assert!(s.step());
        assert_eq!(s.factor.builds, 2);
    }
    let mut bdf = bar(40, 0.00025, 2, 0.01, 2., 0.1);
    bdf.method = "Cholesky".into();
    for _ in 0..10 {
        assert!(bdf.step());
    }
    assert_eq!(bdf.factor.builds, 2);
}
#[test]
fn automatic_linear_solver() {
    use super::sparse::{fits, select};
    let pick = |dims, adaptive| select(dims, "Automatic".into(), adaptive);
    assert_eq!(pick([1000, 1, 1], true), "Cholesky");
    assert_eq!(pick([50_000, 2, 1], true), "Cholesky");
    assert_eq!(pick([500, 2, 5], true), "CG");
    assert_eq!(pick([5_000, 2, 5], false), "Cholesky");
    assert_eq!(pick([5_001, 2, 5], false), "CG");
    // The factor would not fit, so Automatic still finds a usable solver.
    assert!(!fits([12_000, 2, 10], "Cholesky"));
    assert_eq!(pick([12_000, 2, 10], false), "CG");
    for method in ["Cholesky", "CG", "LU", "QR"] {
        assert_eq!(select([12_000, 2, 10], method.into(), true), method);
    }
    let mut s = cube(5, "Automatic");
    assert_eq!(s.method, "Cholesky");
    assert!(s.step());
}
#[test]
fn compare_cube_costs() {
    use std::time::Instant;
    for side in [10, 16, 20, 24, 30] {
        for method in ["Cholesky", "CG"] {
            let mut s = cube(side, method);
            let start = Instant::now();
            assert!(s.step());
            let first = start.elapsed();
            let start = Instant::now();
            for _ in 0..5 {
                assert!(s.step());
            }
            eprintln!(
                "{side} {method}: first {first:?}, mean {:?}",
                start.elapsed() / 5
            );
        }
    }
}

#[test]
fn automatic_steps_use_selected_integrator() {
    for order in 0..=3 {
        let mut last = f64::INFINITY;
        for accuracy in [0.5, 0.1, 0.02] {
            let mut s = bar(40, 0.00025, order, 0., 0.5, accuracy);
            let initial = s.dt;
            let mut changed = false;
            for _ in 0..10000 {
                assert!(s.step());
                changed |= s.dt != initial;
                if s.time == 0.5 {
                    break;
                }
            }
            assert_eq!(s.time, 0.5);
            assert_eq!(changed, order != 0);
            let e = wall_error(&s);
            eprintln!("auto {order} {accuracy}: {e}");
            assert!(e < 1. && (order == 0 || e < last));
            last = e;
        }
    }
}

#[test]
#[ignore = "timing benchmark"]
fn large_cube_costs() {
    for side in [30, 50, 62] {
        let mut s = cube(side, "CG");
        assert!(s.step());
        let start = std::time::Instant::now();
        for _ in 0..5 {
            assert!(s.step());
        }
        eprintln!("{side} mean {:?}", start.elapsed() / 5);
    }
}

#[test]
fn reproducible_parallel_cg() {
    let solve = |threads| {
        rayon::ThreadPoolBuilder::new()
            .num_threads(threads)
            .build()
            .unwrap()
            .install(|| {
                let mut s = cube(33, "CG");
                assert!(s.step());
                s.t.into_iter().map(f64::to_bits).collect::<Vec<_>>()
            })
    };
    assert_eq!(solve(1), solve(4));
}

#[test]
fn projected_ring() {
    extern "C" fn ignore(_: usize) {}
    for d in [1.1_f64, 0.55, 0.275] {
        let n = (20. / d).ceil() as usize * 2 + 2;
        let r = |i: usize| [(i % n) as f64, (i / n) as f64].map(|a| (a - (n - 1) as f64 / 2.) * d);
        let k: Vec<_> = (0..n * n)
            .map(|i| {
                let [x, y] = r(i);
                if (10. ..20.).contains(&x.hypot(y)) {
                    45.
                } else {
                    0.
                }
            })
            .collect();
        for corrected in [false, true] {
            let mut surface = SurfaceLoads {
                laws: vec![(2, 100., 200., 0.), (2, 20., 100., 0.)],
                ..Default::default()
            };
            for i in n..n * n - n {
                if k[i] == 0. {
                    continue;
                }
                for (s, j) in [i - 1, i + 1, i - n, i + n].into_iter().enumerate() {
                    if k[j] != 0. {
                        continue;
                    }
                    let mut a = r(i);
                    a[s / 2] += if s % 2 == 0 { -d / 2. } else { d / 2. };
                    let rad = a[0].hypot(a[1]);
                    surface.faces.push((
                        i,
                        s,
                        usize::from(rad > 15.),
                        if corrected { a[s / 2].abs() / rad } else { 1. },
                    ));
                }
            }
            let mut solver = Input {
                surface: Some(surface),
                loads: None,
                dims: [n, n, 1],
                dx: d / 1000.,
                spacing: Some([d / 1000., d / 1000., 1.]),
                geometry: "Block".into(),
                radius: 0.,
                edges: vec![(0, 0., 0.); 6],
                k: k.clone(),
                capacity: vec![3.75e6; n * n],
                initial: vec![20.; n * n],
                fixed: vec![false; n * n],
                dt: 0.,
                end: 0.,
                order: 1,
                accuracy: 0.1,
                method: "Automatic".into(),
            }
            .build()
            .unwrap();
            solver
                .equilibrium(&Control {
                    flag: &AtomicBool::new(false),
                    report_fn: ignore,
                })
                .unwrap();
            let mut q = [0.; 3];
            unsafe {
                hs_zone_flux(&solver, q.as_mut_ptr(), 3);
            }
            let error = 100. * (q[0] / 495.030 - 1.);
            println!("{d} {corrected} {error:.5}% {q:?}");
            assert!((q[0] + q[1]).abs() < 1e-4);
            if corrected {
                assert!(error.abs() < if d > 1. { 0.5 } else { 0.2 });
            }
        }
    }
}

#[test]
fn projected_sources() {
    let data = serde_json::json!({"dims":[2,1,1],"dx":1.0,"geometry":"Block","radius":0,"edges":vec![[0,0,0];6],
 "k":[1,1],"capacity":[1,1],"initial":[0,0],"fixed":[false,false],"dt":0.1,"end":1,"order":0,"accuracy":0.1,"method":"Automatic",
 "surface":{"laws":[[2,100,10,9],[0,0,0,4]],"faces":[[0,0,0,0],[1,1,1,0.5]],"generation":[[0,3]],"points":[[[1,0.5,0.5],10]]}});
    let mut sim = serde_json::from_value::<Input>(data)
        .unwrap()
        .build()
        .unwrap();
    assert!(sim.step());
    assert!((sim.t[0] - 0.8).abs() < 1e-12 && (sim.t[1] - 0.7).abs() < 1e-12);
}

mod variable_loads {
    use super::super::{Cell, Drives};
    use super::super::{Session, fem::Integration, profile::*};

    // One insulated cell of unit heat capacity integrates its source exactly.
    fn tank(order: u8, dt: f64, end: f64, loss: f64, p: Profile) -> Session {
        let row = Cell {
            mass: 1.,
            sum: loss,
            ..Default::default()
        };
        Integration {
            order,
            dt,
            end,
            accuracy: 0.002,
            method: "Cholesky".into(),
        }
        .start(
            vec![row],
            vec![0.],
            vec![],
            if loss > 0. { 1. / loss } else { 1. },
            [1, 1, 1],
            Drives {
                profiles: vec![p],
                loads: vec![(0, 1., 0)],
            },
        )
        .unwrap()
    }
    fn run(mut s: Session) -> (f64, usize) {
        let mut steps = 0;
        while s.time < s.end {
            assert!(s.step());
            steps += 1;
        }
        (s.t[0], steps)
    }

    #[test]
    fn pulses_release_their_exact_energy() {
        // Five pulses of 0.7 s, far shorter than the step they are given.
        let p = Profile::Pulses {
            power: 30.,
            low: 0.,
            period: 100.,
            on: 0.7,
            start: 10.,
        };
        for order in 0..=3 {
            for dt in [0., 25.] {
                if order == 0 && dt == 0. {
                    continue;
                }
                let (t, _) = run(tank(order, dt, 500., 0., p.clone()));
                assert!((t - 105.).abs() < 1e-6, "order {order} dt {dt}: {t}");
            }
        }
    }

    #[test]
    fn first_order_response_to_a_step_and_shutdown() {
        // dT/dt = q - T with q = 10 on [2, 6] and zero elsewhere.
        let p = Profile::Table {
            points: vec![[2., 0.], [2., 10.], [6., 10.], [6., 0.]],
            repeat: false,
        };
        let exact = 10. * (1. - (-4_f64).exp()) * (-3_f64).exp();
        for order in 1..=3 {
            let (t, steps) = run(tank(order, 0., 9., 1., p.clone()));
            assert!((t - exact).abs() < 0.03, "order {order}: {t} {exact}");
            assert!(steps < 2000);
        }
    }

    #[test]
    fn sine_and_decay_match_the_analytic_response() {
        let w = std::f64::consts::TAU / 5.;
        // Steady periodic response of dT/dt = 1 - cos(wt) - T plus its transient.
        let sine = |t: f64| {
            let d = 1. + w * w;
            1. - ((w * t).cos() + w * (w * t).sin()) / d - (1. - 1. / d) * (-t).exp()
        };
        let decay = |t: f64| 2. * ((-t / 2.).exp() - (-t).exp());
        for order in 1..=3 {
            let p = Profile::Sine {
                power: 2.,
                low: 0.,
                period: 5.,
                start: 0.,
            };
            let (t, _) = run(tank(order, 0., 12., 1., p));
            assert!((t - sine(12.)).abs() < 0.03, "{order} {t} {}", sine(12.));
            let p = Profile::Decay {
                power: 1.,
                low: 0.,
                period: 2.,
                start: 0.,
            };
            let (t, _) = run(tank(order, 0., 3., 1., p));
            assert!((t - decay(3.)).abs() < 0.02, "{order} {t} {}", decay(3.));
        }
    }

    #[test]
    fn fixed_steps_keep_their_order() {
        let exact = {
            let w = std::f64::consts::TAU / 5.;
            let d = 1. + w * w;
            let t: f64 = 4.;
            1. - ((w * t).cos() + w * (w * t).sin()) / d - (1. - 1. / d) * (-t).exp()
        };
        for (order, ratio) in [(0, 1.8), (1, 1.8), (2, 3.5), (3, 7.)] {
            let error = |dt| {
                let p = Profile::Sine {
                    power: 2.,
                    low: 0.,
                    period: 5.,
                    start: 0.,
                };
                (run(tank(order, dt, 4., 1., p)).0 - exact).abs()
            };
            let (coarse, fine) = (error(0.02), error(0.01));
            assert!(coarse / fine > ratio, "order {order}: {coarse} {fine}");
        }
    }
}
