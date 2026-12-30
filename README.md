# HeatSim

HeatSim models transient conduction in bars, plates, blocks and spheres,
including tubes and hollow spheres. The Avalonia desktop app and C# console
share a Rust engine via P/Invoke. Plates use triangular elements and blocks use extruded layers. ScottPlot renders results.
Both clients use the same case reader, solver adapters and exporters.

| Task | Guide |
|---|---|
| Install HeatSim on macOS, Windows or Linux | [Installation](#install-a-release-package) |
| Set up a simulation and inspect probes | [Desktop guide](app/README.md) |
| Write or migrate a desktop case | [JSON v4–v8](app/docs/file-format.md) |
| Check equations and numerical limits | [Theory](heat-conduction.tex) · [Implemented methods](app/docs/numerics.md) |
| Understand the C# and Rust interface | [Architecture](app/docs/architecture.md) |
| Generate the six release files | [Packaging](packaging/README.md) |

## Install a release package

The packages include .NET and the Rust solver, so there is nothing else to
install on Windows or macOS. On Linux the package manager adds any missing
system library. Replace 1.2.3 with your version.

| Computer | File |
|---|---|
| Windows x64 | `HeatSim-1.2.3-win-x64.zip` |
| Mac with Apple Silicon | `HeatSim-1.2.3-osx-arm64.zip` |
| Linux x64 | `HeatSim-1.2.3-linux-x64.deb` or `.rpm` |
| Linux ARM64 | `HeatSim-1.2.3-linux-arm64.deb` or `.rpm` |

There is no package for Intel Macs.

> [!WARNING]
> HeatSim is not signed with an Apple or Microsoft certificate. macOS blocks
> it the first time and Windows can show a warning. Follow these steps only
> with a file that comes from this repository.

### macOS

1. Open the `.zip` in Finder and move `HeatSim.app` to **Applications**.
2. Open HeatSim. macOS says that it cannot verify the app. Click **Done**,
   not **Move to Trash**.
3. Open **System Settings > Privacy & Security**, scroll down to **Security**
   and click **Open Anyway** next to the message about HeatSim. The button
   stays there for about an hour after step 2.
4. Confirm with your password. Later launches open normally.

The names of the buttons can change between macOS versions. Apple keeps the
[current steps](https://support.apple.com/guide/mac-help/mh40616/mac).
A Mac managed by a company or school may not allow the exception.

### Windows

1. Right-click the `.zip`, choose **Extract All** and keep all the files
   together. HeatSim does not run from inside the `.zip`.
2. Open `HeatSim.exe` in the extracted folder.
3. If **Windows protected your PC** appears, click **More info** and then
   **Run anyway**.

Smart App Control and company policies can block unsigned programs without
offering that option.

### Linux

Run one of these commands in the folder with the package, then open HeatSim
from the applications menu or run `heatsim`.

```bash
sudo apt install ./HeatSim-1.2.3-linux-x64.deb   # Debian and Ubuntu
sudo dnf install ./HeatSim-1.2.3-linux-x64.rpm   # Fedora
```

The leading `./` tells the package manager to use the local file. HeatSim
needs a graphical desktop with X11 or XWayland.

### Check the download

Each package has a `.sha256` file. Compare it with the result of this command.

| System | Command |
|---|---|
| macOS | `shasum -a 256 HeatSim-1.2.3-osx-arm64.zip` |
| Windows | `certutil -hashfile HeatSim-1.2.3-win-x64.zip SHA256` |
| Linux | `sha256sum HeatSim-1.2.3-linux-x64.deb` |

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

## Run a desktop case from the console

After building, use the native launcher in `app/cli/bin/Release/net10.0`
or run `dotnet run -c Release --project app/cli -- run ...`.

```bash
heat=app/cli/bin/Release/net10.0/heat
"$heat" run examples/plate.json --out results/plate --csv --vtk --report
"$heat" run examples/block.json --out results/block --steady --vtk
"$heat" run examples/three-cell.json --out results/bar --csv
```

The command accepts `heat run CASE.json --out DIR [--steady] [--vtk] [--csv] [--report]`.
Use a fresh output directory. Reusing one replaces matching output files.
CSV writes the current field and probe history. VTK writes a PVD and
unstructured VTUs for retained fields, or profile CSV for 1D.
The report includes the case and energy rates. Without output flags
the console prints the final summary. Exit codes are 0 for success, 1
for invalid input or I/O errors and 2 for solver failure or cancellation.

The old unversioned schema is rejected. Use the converted bar, plate or
block as a template. Convert lengths to mm, set end time to dt times
steps and assign the six faces in left, right, top, bottom, lower and
upper order. Plate and block examples preserve dimensions, materials
and loads on the desktop triangular mesh. Node counts and discrete
temperatures can differ from the former Cartesian grid.

### Three-cell reference

The [worked example](heat-conduction.tex) gives 55, 20 and 5 °C after
1 s and 72.25, 34 and 9.75 °C after 2 s. The section is 100 mm².
Use `tectonic heat-conduction.tex` to rebuild the PDF.

## Tests

```bash
cargo test --release --manifest-path core/Cargo.toml
dotnet test app/HeatEditor.sln -c Release
```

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

[MIT](LICENSE). The packages include other components under
[their own licenses](THIRD-PARTY-NOTICES.txt).

## Sparse solver dependency

The Rust core pins `faer` 0.24.4 (MIT) with only `std` and `sparse-linalg`.
It provides sparse Cholesky, LU and QR with separate symbolic analysis
and numerical factorisation in Rust. This keeps the solver portable without
linking to a C sparse solver. The in-house conjugate gradient implementation
uses diagonal preconditioning. See [numerical limits](app/docs/numerics.md)
for solver selection.

## Planar meshing dependency

The Rust geometry backend uses `spade` 2.15.1 (MIT OR Apache-2.0) for
constrained Delaunay triangulation, intersection splitting and angle
refinement. HeatSim supplies its own spatial sizing field and material
classification. No external meshing executable is required.

The phase 1 Rust library exposes `geometry::Contour`, `mesh::generate` and
`fem::Problem::assemble`. The desktop uses this API for plates and blocks and shares case files with the console. See [the backend notes](app/docs/numerics.md#nodal-triangles-in-the-rust-library)
for units, validation results and limitations. Run the planar benchmarks with
`cargo test --release --manifest-path core/Cargo.toml fem:: -- --nocapture`.

Rayon (MIT OR Apache-2.0) distributes large element and vector operations
across CPU cores. Fixed-size reductions preserve the order of sums.

## Continuous integration

The tests workflow builds the editor, native engine and console on
macOS, Windows and Linux for every push and pull request. It also
compares the three console output fields with the editor engine.
Set HEATSIM_LARGE=1 to include the half-million-node plate locally.

## CAD import

Use Open in the desktop app. See [drawing preparation and limits](app/docs/import-dxf.md).
[ACadSharp 3.8.67](https://www.nuget.org/packages/ACadSharp/3.8.67)
([MIT source](https://github.com/DomCR/ACadSharp)) supplies DXF and experimental DWG
readers, entity definitions and block references in one managed dependency.
The December 2026 release includes a native net10.0 target. HeatSim converts
the resulting document to editable contours and saves those in the case.

See also the [material data and sources](app/docs/materials.md).

The isolated [3D decision probes](app/docs/decisions/geometry.md) use Apache-2.0 truck-stepio to check STEP units and the existing Avalonia/Skia stack for rendering. Neither STEP prototype ships.

Use **Open** for [STL and OBJ solids](app/docs/import-3d.md). The Rust
engine builds a uniform cubic finite-volume grid for imported parts.
Plates and ordinary blocks keep their triangular discretization.
