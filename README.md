# HeatSim

HeatSim models transient conduction in bars, plates, blocks and radial
cylindrical or spherical shells. The Avalonia desktop app and C# console
share a Rust finite-volume engine via P/Invoke. ScottPlot renders results.
The console uses backward Euler with Gauss–Seidel iteration.
See [the numerical design](heat-conduction.tex) for the equations.

## Build and launch HeatSim

On macOS, `bash run.sh` builds and launches
`app/src/HeatEditor.App/bin/Release/HeatSim.app` with its Dock icon.

Install stable Rust with Cargo (edition 2024), the native linker for your
Rust toolchain and the .NET 10 SDK. Use a graphical desktop with the
Avalonia platform libraries. The first build needs access to crates.io
and NuGet. Run this command from the repository root.

```bash
bash run.sh
```

| Platform | Terminal | Native Rust library |
|---|---|---|
| Windows | Git Bash with native Windows Rust and .NET | `heat_solver_rs.dll` |
| Linux | Bash | `libheat_solver_rs.so` |
| macOS | Terminal, including the default zsh shell | `libheat_solver_rs.dylib` |

Every build, including `--build-only`, starts by cleaning `core/target`
and removing the app projects' `bin`, `obj`, `TestResults` and
`.avalonia-build-tasks` directories across all configurations. Saved cases,
simulation results and shared Cargo and NuGet caches are preserved.

The script builds Rust first, then the C# solution and console app in
Release. It copies the native library beside the console executable and
runs the Rust and C# test suites in Release. Build and test logs appear
in the terminal. The [desktop editor](app/README.md) starts only if both
builds and both test suites succeed. Any failure stops the script immediately.
Keep the terminal open while the editor runs. Use `bash run.sh --build-only`
to skip both tests and launch. Open **Settings** to choose geometry, mesh and integration method.

## Run the Rust solver through the C# console

After either build command, run the following from the repository root.
The local library copy avoids changes to system library search paths.

```bash
mkdir -p results
for name in bar plate block; do
    dotnet run -c Release --no-build --project app/cli -- examples/$name.json results/$name.csv
done
```

Edit a copy of an example JSON to configure a case. The app reports progress
and saves a PNG next to each new CSV. Choose fresh CSV names on subsequent
runs. A failed simulation can leave a partial CSV.

## Plot existing results

```sh
dotnet run -c Release --project app/cli -- --plot results/bar.csv
```

This command requires only .NET and the solver CSV. It replaces the matching
PNG. Keep the original row order and initial frame. Each frame contains
time in seconds, cell centres in metres and temperatures in °C.
ScottPlot shows up to five profiles for a bar, the final temperature map
for a plate or a near-midplane xy slice for a block. Distances are shown
in centimetres.

## Tests

```bash
cargo test --release --manifest-path core/Cargo.toml
dotnet test app/HeatEditor.sln -c Release
```

## Rust case format and limits

- cells and lengths_m follow x, y, z order. Use one cell and insulated
  faces along inactive axes. The grid supports up to one million cells.
- faces_c follows x−, x+, y−, y+, z−, z+ order. Use a constant surface
  temperature in °C or null for insulation.
- conductivity (W/m/K), density (kg/m³), specific_heat (J/kg/K) and
  initial_c (°C) are uniform. Duration equals dt (seconds) times steps.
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

## Release packages

Run `bash package.sh` to build self-contained packages for the current host
in `dist/`. Use `bash package.sh 1.2.3` to specify a version.
The [packaging guide](packaging/README.md) covers Windows x64, Linux x64
and ARM64 (DEB and RPM), macOS Apple Silicon and the GitHub Actions matrix.
Use `bash run.sh --test-only` for a clean build and tests without launching.
