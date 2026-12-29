//! Transient heat conduction on a uniform Cartesian finite-volume grid.
//!
//! To follow the calculation in `heat-conduction.tex`, start with the three-cell
//! example (§8) and its test `three_cell_example`. Then trace these steps:
//! 1. `Case::mesh` turns the cell energy balances (§2) into matrix rows.
//! 2. `Session::step` advances the shared numerical engine (§6).
//! 3. [run] repeats the steps and records cell-centre temperatures.
//!
//! The CLI uses homogeneous Cartesian solids and backward Euler. HeatSim also
//! supports layered materials, radial grids (§4) and alternative time integrators.

mod engine;
pub use engine::fem;
pub mod geometry;
pub mod mesh;
mod planar;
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
    /// Number of time steps.
    steps: usize,
}

impl Case {
    /// Compute cell widths and assemble the system once. Geometry, material
    /// properties, boundary conditions and Δt stay fixed throughout the run.
    fn mesh(&self) -> Result<([f64; 3], engine::Session)> {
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
        let session =
            engine::Session::from_case(self, d, n).ok_or("invalid mesh or material properties")?;
        Ok((d, session))
    }
}

/// Read a JSON case and create a new CSV. Report progress as
/// `(current step, total steps)` from the initial state through the final step.
pub fn run(input: &str, output: &str, progress: impl Fn(usize, usize)) -> Result<()> {
    let c: Case = serde_json::from_slice(&std::fs::read(input)?)?;
    let (d, mut session) = c.mesh()?;
    let mut out = BufWriter::new(std::fs::File::create_new(output)?);
    writeln!(out, "time_s,x_m,y_m,z_m,temperature_c")?;
    let [nx, ny, _] = c.cells;
    for step in 0..=c.steps {
        // Step zero records the initial condition before the first solve.
        if step > 0 && !session.step() {
            return Err("Sparse Cholesky solve failed".into());
        }
        for (p, value) in session.t.iter().enumerate() {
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
        // The matrix in §8 has diagonal (4, 3, 4) and −1 between neighbouring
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
        let (_, mut session) = c.mesh().unwrap();

        for expected in [[55., 20., 5.], [72.25, 34., 9.75]] {
            assert!(session.step());
            for (a, b) in session.t.iter().zip(expected) {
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
        let (d, mut session) = c.mesh().unwrap();
        for _ in 0..c.steps {
            assert!(session.step());
        }
        // Cell 12 is centred at 2 cm. The semi-infinite bar estimate at 10 s
        // is 43.99519 °C (see “Bar check” in the README).
        assert!((12.5 * d[0] - 0.02).abs() < 1e-12);
        assert!((session.t[12] - 43.99519).abs() < 0.1);
    }

    #[test]
    fn insulated_grids_conserve_energy() {
        let mut c: Case = serde_json::from_str(include_str!("../../examples/block.json")).unwrap();
        c.faces_c = [None; 6];
        c.initial_c = 0.;
        for cells in [[3, 2, 1], [3, 2, 2]] {
            c.cells = cells;
            let (_, mut session) = c.mesh().unwrap();
            session.t[0] = 100.;
            assert!(session.step());
            let u = &session.t;
            // §8, “Check conservation”. With no external flux or generation,
            // Σ C_P ΔT_P = 0. Since all cells have the same heat capacity,
            // the sum of their temperatures must remain constant.
            assert!((u.iter().sum::<f64>() - 100.).abs() < 1e-7);
            assert!(u.iter().all(|v| *v > 0.));
            assert_eq!(session.neighbor_count(0), 1 + cells[2]);
        }
    }
}
