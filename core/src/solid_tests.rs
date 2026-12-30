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
