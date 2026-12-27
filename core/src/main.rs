//! Run from the terminal with `heat-solver-rs case.json output.csv`.
//! The CLI and C# application share the same solver in lib.rs.

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args().collect();
    if args.len() != 3 {
        return Err("usage: heat-solver-rs CASE.json NEW.csv".into());
    }
    // The CLI ignores the progress updates displayed by the C# app.
    heat_solver_rs::run(&args[1], &args[2], |_, _| {})
}
