//! Sparse factors for §7. The graph is fixed for the lifetime of a session.
//! The numerical factor is keyed by dt/gamma, independently of the BDF order.
use super::Cell;
use faer::{
    MatMut, Side,
    linalg::solvers::Solve,
    sparse::{
        SparseColMat, Triplet,
        linalg::solvers::{Llt, Lu, Qr, SymbolicLlt, SymbolicLu, SymbolicQr},
    },
};

enum Analysis {
    Cholesky(SymbolicLlt<usize>),
    LU(SymbolicLu<usize>),
    QR(SymbolicQr<usize>),
}
enum Numeric {
    Cholesky(Llt<usize, f64>),
    LU(Box<Lu<usize, f64>>),
    QR(Qr<usize, f64>),
}
#[derive(Default)]
pub(super) struct Cache {
    analysis: Option<Analysis>,
    current: Option<(f64, Numeric)>,
    pub(super) builds: usize,
}

// Conservative estimates for regular grids. Fill depends on separator
// size and ordering. Allow extra workspace for pivoting and Householder QR.
pub(super) fn estimate(dims: [usize; 3], method: &str) -> f64 {
    let n = dims.iter().product::<usize>() as f64;
    let (fill, bytes) = match dims.iter().filter(|&&d| d > 1).count() {
        3 => (n.cbrt(), [160., 1024., 2304.]),
        2 => (n.log2().max(1.), [96., 256., 512.]),
        _ => (1., [160., 320., 640.]),
    };
    let factor = match method {
        "LU" => bytes[1],
        "QR" => bytes[2],
        "Cholesky" => bytes[0],
        _ => 0.,
    };
    n * (512. + fill * factor)
}
/// 2D fill is well below the estimate, so larger Cholesky factors are allowed.
pub(super) fn fits(dims: [usize; 3], method: &str) -> bool {
    let budget = if method == "Cholesky" && dims[2] == 1 {
        3.
    } else {
        1.
    };
    estimate(dims, method) <= budget * 1073741824.
}
/// Resolves Automatic once per session. Bars and plates factor cheaply.
/// In blocks adaptive steps keep changing the matrix, which favours CG,
/// while a fixed step reuses one factor and pays off on moderate meshes.
pub(super) fn select(dims: [usize; 3], method: String, adaptive: bool) -> String {
    if method != "Automatic" {
        return method;
    }
    let direct = dims[2] == 1 || !adaptive && dims.iter().product::<usize>() <= 50_000;
    if direct && fits(dims, "Cholesky") {
        "Cholesky".into()
    } else {
        "CG".into()
    }
}
impl Cache {
    // The advanced operator retains its graph when a coefficient changes.
    pub(super) fn invalidate_numeric(&mut self) {
        self.current = None;
    }

    pub(super) fn solve(
        &mut self,
        rows: &[Cell],
        alpha: f64,
        method: &str,
        x: &mut [f64],
    ) -> Option<()> {
        if self.current.as_ref().is_none_or(|(key, _)| *key != alpha) {
            self.current = None;
            let n = rows.len();
            let mut entries = Vec::with_capacity(n * 7);
            for (i, r) in rows.iter().enumerate() {
                entries.push(Triplet::new(i, i, r.diag(alpha)));
                for &(j, g) in &r.neighbors {
                    entries.push(Triplet::new(i, j, -alpha * g));
                }
            }
            let a = SparseColMat::try_new_from_triplets(n, n, &entries).ok()?;
            if self.analysis.is_none() {
                let pattern = a.symbolic();
                self.analysis = Some(match method {
                    "LU" => Analysis::LU(SymbolicLu::try_new(pattern).ok()?),
                    "QR" => Analysis::QR(SymbolicQr::try_new(pattern).ok()?),
                    _ => Analysis::Cholesky(SymbolicLlt::try_new(pattern, Side::Lower).ok()?),
                });
            }
            let value = match self.analysis.as_ref()? {
                Analysis::Cholesky(s) => Numeric::Cholesky(
                    Llt::try_new_with_symbolic(s.clone(), a.as_ref(), Side::Lower).ok()?,
                ),
                Analysis::LU(s) => Numeric::LU(Box::new(
                    Lu::try_new_with_symbolic(s.clone(), a.as_ref()).ok()?,
                )),
                Analysis::QR(s) => {
                    Numeric::QR(Qr::try_new_with_symbolic(s.clone(), a.as_ref()).ok()?)
                }
            };
            self.builds += 1;
            self.current = Some((alpha, value));
        }
        let b = MatMut::from_column_major_slice_mut(x, rows.len(), 1);
        match &self.current.as_ref()?.1 {
            Numeric::Cholesky(f) => f.solve_in_place(b),
            Numeric::LU(f) => f.solve_in_place(b),
            Numeric::QR(f) => f.solve_in_place(b),
        }
        Some(())
    }
}
