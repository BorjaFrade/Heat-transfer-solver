# HeatSim

HeatSim models transient conduction in bars, plates, blocks and radial
cylindrical or spherical shells. The Avalonia desktop app and C# console
share a Rust engine via P/Invoke. Plates use triangular elements and blocks use extruded layers. ScottPlot renders results.
The console uses backward Euler with sparse Cholesky.

| Task | Guide |
|---|---|
| Set up a simulation and inspect probes | [Desktop guide](app/README.md) |
| Write or migrate a desktop case | [JSON v4](app/docs/file-format.md) |
| Check equations and numerical limits | [Theory](heat-conduction.tex) · [Implemented methods](app/docs/numerics.md) |
| Understand the C# and Rust interface | [Architecture](app/docs/architecture.md) |
| Generate the six release files | [Packaging](packaging/README.md) |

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

After a successful build, run the following from the repository root.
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

### Reproduce the three-cell example

Section 8 of the [LaTeX guide](heat-conduction.tex) uses a 30 mm bar
with three cells, initially at 0 °C. Its ends are held at 100 and 0 °C.

```bash
mkdir -p results
dotnet run -c Release --no-build --project app/cli -- examples/three-cell.json results/three-cell.csv
```

| Time | 5 mm | 15 mm | 25 mm |
|---|---:|---:|---:|
| 1 s | 55 °C | 20 °C | 5 °C |
| 2 s | 72.25 °C | 34 °C | 9.75 °C |

Run `tectonic heat-conduction.tex` to build the PDF. The guide distinguishes
implemented algorithms from proposed extensions such as nonlinear radiation.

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

## Console case format and limits

The console reads [bar.json](examples/bar.json), [plate.json](examples/plate.json)
and [block.json](examples/block.json). The desktop uses a separate
[versioned format](app/docs/file-format.md) with distances in millimetres.

- cells and lengths_m follow x, y, z order. Use one cell and insulated
  faces along inactive axes. The grid supports up to one million cells.
- faces_c follows x−, x+, y−, y+, z−, z+ order. Use a constant surface
  temperature in °C or null for insulation.
- conductivity (W/m/K), density (kg/m³), specific_heat (J/kg/K) and
  initial_c (°C) are uniform. Duration equals dt (seconds) times steps.
- Radial grids, convection and fixed cells are available in the desktop app.
  Neither interface currently supports volumetric heat generation.

## Bar check

The illustrative cast-iron-like material uses k = 65 W/m/K, density
7200 kg/m³ and specific heat 485 J/kg/K. These are assumed values.
The 16 cm bar starts at 20 °C with ends held at 100 and 20 °C.
At 2 cm and 10 s the 100-cell model with a 0.05 s step gives 43.916 °C.
The far end is several diffusion lengths away, so the semi-infinite
estimate 20 + 80 erfc(x / (2 sqrt(alpha t))) gives a useful check
(43.995 °C), with alpha = k / (density × specific heat).
Tests also cover the three-cell example and insulated energy conservation.

## Release packages

On Apple Silicon, start Docker Desktop and run the following commands
from the repository root to build all six packages in one invocation.

```bash
bash package.sh --check
bash package.sh --all 1.2.3
```

Omit the version to use `core/Cargo.toml`. Use `bash package.sh` to package
only the current host. The [packaging guide](packaging/README.md) describes
prerequisites, checksums, signing and the alternative GitHub Actions workflow.
For a clean build and tests without launching, run `bash run.sh --test-only`.

## License

[MIT](LICENSE)

## Sparse solver dependency

The Rust core pins `faer` 0.24.4 (MIT) with only `std` and `sparse-linalg`.
It provides sparse Cholesky, LU and QR with separate symbolic analysis
and numerical factorisation in Rust. This keeps the solver portable without
linking to a C sparse solver. The in-house conjugate gradient implementation
uses diagonal preconditioning. See [numerical limits](app/docs/numerics.md)
for the automatic selection rule.

## Planar meshing dependency

The Rust geometry backend uses `spade` 2.15.1 (MIT OR Apache-2.0) for
constrained Delaunay triangulation, intersection splitting and angle
refinement. HeatSim supplies its own spatial sizing field and material
classification. No external meshing executable is required.

The phase 1 Rust library exposes `geometry::Contour`, `mesh::generate` and
`fem::Problem::assemble`. The desktop uses this API for plates and blocks and writes v4 case files. See [the backend notes](app/docs/numerics.md#nodal-triangles-in-the-rust-library)
for units, validation results and limitations. Run the planar benchmarks with
`cargo test --release --manifest-path core/Cargo.toml fem:: -- --nocapture`.

Rayon (MIT OR Apache-2.0) distributes large element and vector operations
across CPU cores. Fixed-size reductions preserve the order of sums.
