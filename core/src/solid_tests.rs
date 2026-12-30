use super::*;
static RUN: AtomicBool = AtomicBool::new(false);
fn cube(d: f64) -> String {
    let mut text = String::from("o cube\n");
    for z in [0., d] {
        for [x, y] in [[0., 0.], [d, 0.], [d, d], [0., d]] {
            text += &format!("v {x} {y} {z}\n");
        }
    }
    text + "g bottom\nf 4 3 2 1\ng top\nf -4 -3 -2 -1\ng wall\nf 1 2 6 5\nf 2 3 7 6\nf 3 4 8 7\nf 4 1 5 8\n"
}
#[test]
fn units() {
    for u in [0.001, 1., 0.0254] {
        let m = read(cube(0.04 / u).as_bytes(), true, u, true, 1e-8, &RUN).unwrap();
        assert!((m.info.volume - 0.04_f64.powi(3)).abs() < 1e-14);
        assert!((m.info.area - 0.0096).abs() < 1e-13);
        assert_eq!((m.info.open, m.info.mixed, m.info.multiple), (0, 0, 0));
        assert_eq!(m.info.names, ["cube"]);
    }
}
#[test]
fn damaged() {
    let parse = |s: &str| {
        read(s.as_bytes(), true, 1., false, 1e-7, &RUN)
            .unwrap()
            .info
    };
    assert_eq!(parse(&cube(1.).replace("f 4 3 2 1", "")).open, 4);
    assert_eq!(parse(&cube(1.).replace("f 4 3 2 1", "f 1 2 3 4")).mixed, 4);
    assert_eq!(parse(&(cube(1.) + "f 1 2 2\n")).degenerate, 1);
    assert_eq!(parse(&(cube(1.) + "f 1 2 3\n")).multiple, 3);
    assert!(read(b"v 0 0 0\nf -2 -1 -1", true, 1., false, 1e-7, &RUN).is_err());
    assert!(
        read(
            cube(1.).as_bytes(),
            true,
            1.,
            false,
            1e-7,
            &AtomicBool::new(true)
        )
        .is_err()
    );
}
fn binary(ts: &[[V; 3]]) -> Vec<u8> {
    let mut data = vec![0; 80];
    data[..5].copy_from_slice(b"solid");
    data.extend((ts.len() as u32).to_le_bytes());
    for t in ts {
        data.extend([0; 12]);
        for &x in t.iter().flatten() {
            data.extend((x as f32).to_le_bytes());
        }
        data.extend([0; 2]);
    }
    data
}
#[test]
fn stl_encoding() {
    let ascii=b"solid solid\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid\n";
    let mut data = binary(&[[[0.; 3], [1., 0., 0.], [0., 1., 0.]]]);
    for bytes in [ascii.as_slice(), &data] {
        let m = read(bytes, false, 1., false, 1e-7, &RUN).unwrap();
        assert_eq!(m.info.open, 3);
        assert_eq!(m.info.area, 0.5);
        assert!(read(&bytes[..bytes.len() - 6], false, 1., false, 1e-7, &RUN).is_err());
    }
    data[80..84].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(
        read(&data, false, 1., false, 1e-7, &RUN)
            .unwrap_err()
            .contains("count")
    );
}

fn round(radius: f64, sphere: bool, rotate: bool) -> Vec<[V; 3]> {
    let mut ts = vec![];
    let bands = if sphere { 64 } else { 1 };
    let p = |i: usize, j: usize| {
        let t = i as f64 * std::f64::consts::TAU / 128.;
        let b = (j as f64 / bands as f64 - 0.5) * std::f64::consts::PI;
        let r = if sphere { b.cos() * radius } else { radius };
        let [x, y, z] = [r * t.cos(), r * t.sin(), radius * b.sin()];
        if !rotate {
            return [x, y, z];
        }
        let (s, c) = std::f64::consts::FRAC_PI_6.sin_cos();
        let w = y * s + z * c;
        [x * c + w * s, y * c - z * s, -x * s + w * c]
    };
    for i in 0..128 {
        for j in 0..bands {
            let (a, b, c, d) = (p(i, j), p(i + 1, j), p(i + 1, j + 1), p(i, j + 1));
            if !sphere || j > 0 {
                ts.push([a, b, c]);
            }
            if !sphere || j + 1 < bands {
                ts.push([a, c, d]);
            }
            if !sphere {
                let centre = |k| mul(add(p(0, k), p(64, k)), 0.5);
                ts.push([centre(0), b, a]);
                ts.push([centre(1), d, c]);
            }
        }
    }
    ts
}
fn grid(t: &[[V; 3]], h: f64) -> Grid {
    let m = read(&binary(t), false, 0.001, false, 1e-8, &RUN).unwrap();
    m.voxel(h, 30., false, &RUN, &|_| {}).unwrap()
}
#[test]
fn cube_grid() {
    let m = read(cube(40.).as_bytes(), true, 0.001, false, 1e-8, &RUN).unwrap();
    let g = m.voxel(0.001, 30., false, &RUN, &|_| {}).unwrap();
    assert_eq!(g.counts, [64000]);
    assert_eq!(g.differences, 0);
    assert_eq!(g.faces.len(), 9600);
    assert_eq!(g.zones.len(), 6);
    assert!(g.faces.iter().all(|f| f.3 == 1.));
    assert!((g.area - 0.0096).abs() < 1e-14);
    assert!((g.volume - 0.000064).abs() < 1e-14);
    let mut tris: Vec<_> = (0..m.tri.len())
        .map(|i| m.points(i).map(|p| mul(p, 1000.)))
        .collect();
    let first = grid(&tris, 0.001);
    tris.reverse();
    let second = grid(&tris, 0.001);
    assert_eq!(first.cells, second.cells);
    assert_eq!(first.faces, second.faces);
}
#[test]
fn sphere_grid() {
    let mut t = round(20., true, false);
    let g = grid(&t, 0.001);
    let a = 4. * std::f64::consts::PI * 0.02_f64.powi(2);
    let volume = g.volume / (a * 0.02 / 3.);
    let area = g.area / a;
    let raw = g.faces.len() as f64 * 1e-6 / a;
    println!(
        "sphere volume {volume} area {area} raw {raw} disagreements {}",
        g.differences
    );
    assert!((volume - 1.).abs() < 0.01 && (area - 1.).abs() < 0.01 && (raw - 1.496).abs() < 0.02);
    t.extend(
        round(10., true, false)
            .into_iter()
            .map(|[a, b, c]| [a, c, b]),
    );
    let g = grid(&t, 0.001);
    assert_eq!(g.zones.len(), 2);
    let mut areas = [0.; 2];
    for f in &g.faces {
        areas[f.2] += f.3 * 1e-6;
    }
    let inner = usize::from(areas[1] < areas[0]);
    let q = crate::engine::shell_test(g, inner);
    let expected = 80. * 4. * std::f64::consts::PI
        / (1. / (0.01_f64.powi(2) * 20.) + 50. / 45. + 1. / (0.02_f64.powi(2) * 10.));
    println!("hollow {q} expected {expected}");
    assert!((q / expected - 1.).abs() < 0.01);
}
#[test]
fn rotated_cylinder() {
    let a = grid(&round(20., false, false), 0.000625);
    let b = grid(&round(20., false, true), 0.000625);
    println!(
        "cylinder area {} volume {}",
        b.area / a.area,
        b.volume / a.volume
    );
    assert!((b.area / a.area - 1.).abs() < 0.01 && (b.volume / a.volume - 1.).abs() < 0.01);
}
