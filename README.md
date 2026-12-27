# heat-solver-rs

Transient heat conduction in Cartesian solids. The Rust core uses cell-centred
finite volumes, backward Euler and Gauss–Seidel iteration. The C# console
app calls Rust through P/Invoke and renders CSV results with ScottPlot.
See [the numerical design](conduccion.tex) for the equations.

## Run from the repository root

Use stable Rust (edition 2024) and the .NET 10 SDK. The first build
downloads ScottPlot from NuGet. On macOS run

```sh
cargo build --manifest-path core/Cargo.toml
cargo test --manifest-path core/Cargo.toml
dotnet build app
export DYLD_LIBRARY_PATH="$PWD/core/target/debug"
mkdir -p results
for name in bar plate block; do
    dotnet run --no-build --project app -- examples/$name.json results/$name.csv
done
```

On Linux use LD_LIBRARY_PATH instead. On Windows add core/target/debug to PATH.
Edit a copy of an example JSON to configure a case. The app reports progress
and saves a PNG next to each new CSV. Choose fresh CSV names on subsequent
runs. A failed simulation can leave a partial CSV.

## Plot existing results

```sh
dotnet run --project app -- --plot results/bar.csv
```

This command requires only .NET and the solver CSV. It replaces the matching
PNG. Keep the original row order and initial frame. Each frame contains
time in seconds, cell centres in metres and temperatures in °C.
ScottPlot shows up to five profiles for a bar, the final temperature map
for a plate or a near-midplane xy slice for a block. Distances are shown
in centimetres.

## Case format and limits

- cells and lengths_m follow x, y, z order. Use one cell and insulated
  faces along inactive axes. The grid supports up to one million cells.
- faces_c follows x−, x+, y−, y+, z−, z+ order. Use a constant surface
  temperature in °C or null for insulation.
- conductivity (W/m/K), density (kg/m³), specific_heat (J/kg/K) and
  initial_c (°C) are uniform. Duration equals dt_s (seconds) times steps.
- The solver stops when the maximum absolute row residual after scaling
  by dt / cell heat capacity falls below 1e-9 K, or fails after 10,000 sweeps.
- Radial grids, convection, heat generation and animations remain future work.

## Bar check

The illustrative cast-iron-like material uses k = 65 W/m/K, density
7200 kg/m³ and specific heat 485 J/kg/K. These are assumed values.
The 16 cm bar starts at 20 °C with ends held at 100 and 20 °C.
At 2 cm and 10 s the 100-cell model with a 0.05 s step gives 43.916 °C.
The far end is several diffusion lengths away, so the semi-infinite
estimate 20 + 80 erfc(x / (2 sqrt(alpha t))) gives a useful check
(43.995 °C), with alpha = k / (density × specific heat).
Tests also cover the three-cell example and insulated energy conservation.

## License

[MIT](LICENSE)
