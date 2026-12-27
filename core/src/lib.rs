//! Transient heat conduction on a uniform Cartesian finite-volume grid.
//!
//! To follow the calculation in `heat-conduction.tex`, start with the three-cell
//! example (§6) and its test `three_cell_example`. Then trace these steps:
//! 1. `Case::mesh` turns the cell energy balances (§2) into matrix rows.
//! 2. `advance` solves the implicit system for one time step (§5).
//! 3. [run] repeats the steps and records cell-centre temperatures.
//!
//! The solver assumes one material and no internal heat generation.
//! Radial grids (§4) require different face areas and volumes and are not yet supported.

use serde::Deserialize;
use std::{
    error::Error,
    ffi::{CStr, c_char},
    io::{BufWriter, Write},
};
type Result<T> = std::result::Result<T, Box<dyn Error>>;

/// JSON inputs use x, y, z axis order throughout (§1 and §3).
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Case {
    /// Cell counts. Use `[nx, 1, 1]` for a bar and `[nx, ny, 1]` for a plate.
    cells: [usize; 3],
    /// Full dimensions in metres, including the thickness of a plate.
    lengths_m: [f64; 3],
    /// Thermal conductivity k in W/(m·K).
    conductivity: f64,
    /// Density ρ in kg/m³.
    density: f64,
    /// Specific heat c_p in J/(kg·K).
    specific_heat: f64,
    /// Uniform initial temperature in °C.
    initial_c: f64,
    /// Faces in order x−, x+, y−, y+, z−, z+. A number fixes the surface
    /// temperature in °C. JSON `null` means insulation (zero normal heat flux).
    faces_c: [Option<f64>; 6],
    /// Duration of each physical time step in seconds.
    dt: f64,
    /// Number of time steps, independent of the Gauss–Seidel iteration count.
    steps: usize,
}

/// One row per cell P. Section 5, “Solving the coupled equations”, gives
/// `a_P T_P^(n+1) − Σ G_PN T_N^(n+1) = (C_P/Δt) T_P^n + S_P`.
/// Divide the row by C_P/Δt, where C_P = ρ c_p V_P, to obtain
///
/// `diagonal * u[P] − Σ f * u[N] = old[P] + source`.
struct Row {
    /// a_P Δt/C_P includes energy storage and heat transfer across faces.
    diagonal: f64,
    /// S_P Δt/C_P comes solely from fixed-temperature faces in this model.
    source: f64,
    /// Each pair stores a neighbour index N and its weight f = G_PN Δt/C_P.
    /// The weight is positive when we move the neighbour term to the right.
    neighbours: Vec<(usize, f64)>,
}

impl Case {
    /// Compute cell widths and assemble the system once. Geometry, material
    /// properties, boundary conditions and Δt stay fixed throughout the run.
    fn mesh(&self) -> Result<([f64; 3], Vec<Row>)> {
        let [nx, ny, nz] = self.cells;
        let n = nx
            .checked_mul(ny)
            .and_then(|v| v.checked_mul(nz))
            .unwrap_or(0);
        if !(1..=1_000_000).contains(&n)
            || self.steps == 0
            || [self.dt, self.conductivity, self.density, self.specific_heat]
                .into_iter()
                .chain(self.lengths_m)
                .any(|x| x <= 0.)
        {
            return Err("invalid size, time step or material properties".into());
        }
        let d = std::array::from_fn(|a| self.lengths_m[a] / self.cells[a] as f64);
        let mut rows = Vec::with_capacity(n);
        for p in 0..n {
            // The storage term (u[P] − old[P]) contributes the initial 1.
            // Each face then adds its own contribution to this row.
            let mut row = Row {
                diagonal: 1.,
                source: 0.,
                neighbours: Vec::new(),
            };
            // §3, “Indexing example” gives p = i + nx*(j + ny*k). Moving one
            // cell along x, y or z changes p by 1, nx or nx*ny respectively.
            for (a, stride) in [1, nx, nx * ny].into_iter().enumerate() {
                // Check the coordinate along axis a to avoid connecting the
                // last cell of one row to the first cell of the next.
                let i = p / stride % self.cells[a];
                // §2, “Internal faces” gives G = k A/d for two equal half-cells.
                // Since V = A d, the area cancels in G Δt/C_P, leaving the
                // Fourier number for axis a, f = α Δt/d².
                let f =
                    self.conductivity * self.dt / (self.density * self.specific_heat * d[a] * d[a]);
                if !f.is_finite() || f <= 0. {
                    return Err("invalid diffusion coefficient".into());
                }
                // Side 0 faces decreasing coordinates and side 1 increasing ones.
                // With one cell along this axis, both faces are external.
                // Insulating both removes this axis from the energy balance.
                for side in 0..2 {
                    if (side == 0 && i == 0) || (side == 1 && i + 1 == self.cells[a]) {
                        // In §2, “Boundary faces”, the distance from the cell
                        // centre to the surface is d/2. Hence H = 2kA/d and the
                        // scaled heat input is 2f (T_b − T_P). This adds 2f to
                        // the diagonal and 2f T_b to the right-hand side.
                        if let Some(t) = self.faces_c[2 * a + side] {
                            row.diagonal += 2. * f;
                            row.source += 2. * f * t;
                        }
                    } else {
                        // An internal face contributes f (T_Q − T_P). The row
                        // for Q has the opposite term, conserving energy.
                        let q = if side == 0 { p - stride } else { p + stride };
                        row.diagonal += f;
                        row.neighbours.push((q, f));
                    }
                }
            }
            rows.push(row);
        }
        Ok((d, rows))
    }
}

/// Solve one backward Euler step using Gauss–Seidel iteration (§5).
/// Throughout the sweeps, `old` holds T^n and `u` approximates T^(n+1).
fn advance(rows: &[Row], old: &[f64], u: &mut [f64]) -> Result<()> {
    u.copy_from_slice(old);
    // Numerator when solving for T_P. For the first cell at the first
    // time step in §6, this is 0 + 200 + 1*u[1]. Dividing by 4 gives
    // 50 °C on the first sweep and 55 °C at convergence.
    let rhs = |i: usize, r: &Row, v: &[f64]| {
        old[i] + r.source + r.neighbours.iter().map(|&(j, f)| f * v[j]).sum::<f64>()
    };
    for _ in 0..10000 {
        // Updating in place immediately makes each new temperature
        // available to neighbours visited later in the same sweep.
        for (i, r) in rows.iter().enumerate() {
            u[i] = rhs(i, r, u) / r.diagonal;
        }
        // Check all equations after the sweep because later updates can
        // change the balance of cells visited earlier. The residual in
        // §5 is in watts. Scaling by Δt/C_P here gives an absolute
        // tolerance of 1e-9 K.
        if rows
            .iter()
            .enumerate()
            .all(|(i, r)| (r.diagonal * u[i] - rhs(i, r, u)).abs() < 1e-9)
        {
            return Ok(());
        }
    }
    Err("Gauss-Seidel failed to converge; reduce dt".into())
}

/// Read a JSON case and create a new CSV. Report progress as
/// `(current step, total steps)` from the initial state through the final step.
pub fn run(input: &str, output: &str, progress: impl Fn(usize, usize)) -> Result<()> {
    let c: Case = serde_json::from_slice(&std::fs::read(input)?)?;
    let (d, rows) = c.mesh()?;
    let mut out = BufWriter::new(std::fs::File::create_new(output)?);
    writeln!(out, "time_s,x_m,y_m,z_m,temperature_c")?;
    let mut t = vec![c.initial_c; rows.len()];
    let mut next = t.clone();
    let [nx, ny, _] = c.cells;
    for step in 0..=c.steps {
        // Step zero records the initial condition before the first solve.
        if step > 0 {
            advance(&rows, &t, &mut next)?;
            // The converged field becomes the starting point for the next
            // step. Swap the buffers to avoid copying the temperature field.
            std::mem::swap(&mut t, &mut next);
        }
        for (p, value) in t.iter().enumerate() {
            // Invert the linear index from §3. The half-cell offset places
            // each temperature at the centre of its control volume.
            let [x, y, z] = [p % nx, p / nx % ny, p / (nx * ny)];
            writeln!(
                out,
                "{},{},{},{},{}",
                step as f64 * c.dt,
                (x as f64 + 0.5) * d[0],
                (y as f64 + 0.5) * d[1],
                (z as f64 + 0.5) * d[2],
                value
            )?;
        }
        if step == c.steps {
            out.flush()?;
        }
        progress(step, c.steps);
    }
    Ok(())
}

/// C# entry point via P/Invoke. Returns 0 on success, 1 for an input
/// or execution error and 2 if the function catches a panic.
///
/// # Safety
/// Both paths must point to valid NUL-terminated UTF-8 strings for the
/// duration of the call. The progress callback must be valid and synchronous.
/// C# exceptions must never cross the C ABI boundary.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn heat_run(
    input: *const c_char,
    output: *const c_char,
    progress: extern "C" fn(usize, usize),
) -> i32 {
    if input.is_null() || output.is_null() {
        return 1;
    }
    match std::panic::catch_unwind(|| -> Result<()> {
        let input = unsafe { CStr::from_ptr(input) }.to_str()?;
        let output = unsafe { CStr::from_ptr(output) }.to_str()?;
        run(input, output, |i, n| progress(i, n))
    }) {
        Ok(Ok(())) => 0,
        Ok(Err(e)) => {
            eprintln!("{e}");
            1
        }
        Err(_) => 2,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn three_cell_example() {
        // The matrix in §6 has diagonal (4, 3, 4) and −1 between neighbouring
        // cells. Check the temperatures at both 1 s and 2 s.
        let c = Case {
            cells: [3, 1, 1],
            lengths_m: [0.03, 0.01, 0.01],
            density: 1000.,
            specific_heat: 1000.,
            conductivity: 100.,
            initial_c: 0.,
            faces_c: [Some(100.), Some(0.), None, None, None, None],
            dt: 1.,
            steps: 2,
        };
        let (_, rows) = c.mesh().unwrap();
        let mut t = [0.; 3];
        for expected in [[55., 20., 5.], [72.25, 34., 9.75]] {
            let old = t;
            advance(&rows, &old, &mut t).unwrap();
            for (a, b) in t.iter().zip(expected) {
                assert!((a - b).abs() < 1e-8);
            }
        }
    }

    #[test]
    fn examples_require_dt() {
        for json in [
            include_str!("../../examples/bar.json"),
            include_str!("../../examples/plate.json"),
            include_str!("../../examples/block.json"),
        ] {
            let case: Case = serde_json::from_str(json).unwrap();
            assert!(case.dt > 0.0);
            let legacy = json.replace("\"dt\"", "\"dt_s\"");
            assert!(serde_json::from_str::<Case>(&legacy).is_err());
        }
    }

    #[test]
    fn bar_reference() {
        let c: Case = serde_json::from_str(include_str!("../../examples/bar.json")).unwrap();
        let (d, rows) = c.mesh().unwrap();
        let mut t = vec![c.initial_c; rows.len()];
        let mut u = t.clone();
        for _ in 0..c.steps {
            advance(&rows, &t, &mut u).unwrap();
            std::mem::swap(&mut t, &mut u);
        }
        // Cell 12 is centred at 2 cm. The semi-infinite bar estimate at 10 s
        // is 43.99519 °C (see “Bar check” in the README).
        assert!((12.5 * d[0] - 0.02).abs() < 1e-12);
        assert!((t[12] - 43.99519).abs() < 0.1);
    }

    #[test]
    fn insulated_grids_conserve_energy() {
        let mut c: Case = serde_json::from_str(include_str!("../../examples/block.json")).unwrap();
        c.faces_c = [None; 6];
        for cells in [[3, 2, 1], [3, 2, 2]] {
            c.cells = cells;
            let (_, rows) = c.mesh().unwrap();
            let mut t = vec![0.; rows.len()];
            t[0] = 100.;
            let mut u = t.clone();
            advance(&rows, &t, &mut u).unwrap();
            // §6, “Check conservation”. With no external flux or generation,
            // Σ C_P ΔT_P = 0. Since all cells have the same heat capacity,
            // the sum of their temperatures must remain constant.
            assert!((u.iter().sum::<f64>() - 100.).abs() < 1e-7);
            assert!(u.iter().all(|v| *v > 0.));
            assert_eq!(rows[0].neighbours.len(), 1 + cells[2]);
        }
    }
}
