# HeatEditor

Native 2D plate editor and transient heat simulator for .NET 10. The UI is
in English. It uses Avalonia Desktop and Fluent for the native window,
CommunityToolkit.Mvvm for view-model notification, SkiaSharp (provided
by Avalonia) for the canvas and ScottPlot.Avalonia for probe histories.
Onest is bundled under the [SIL Open Font License](src/HeatEditor.App/Assets/OFL.txt).
The test project uses xUnit, its Visual Studio adapter and Microsoft.NET.Test.Sdk.

![Temperature map in light mode](docs/light.png)

[Geometry view](docs/geometry.png) · [Dark mode](docs/dark.png)

## Build and run

From the `app/` directory, use Bash on Linux or macOS and Git Bash on
Windows. Install stable Rust with Cargo, a native linker and the .NET 10
SDK. On Windows use the native Windows toolchains. A graphical desktop
and the standard Avalonia platform libraries are needed for the editor.

```bash
bash ../run.sh
```

The [launcher](../run.sh) cleans Rust and .NET build outputs, intermediate
files and test artifacts before every build, including `--build-only`.
It preserves saved cases, simulation results and shared package caches.
It then builds Rust, followed by the C# solution and
console app in Release. It runs the Rust and C# tests in Release and
streams the results to the terminal. Any build or test failure stops the
script before Thermal Editor opens. Use `bash ../run.sh --build-only`
to skip both tests and launch. From the repository root the equivalent
commands are `bash run.sh` and `bash run.sh --build-only`. See the
[root README](../README.md) for the Rust console examples.

To work on the standalone C# editor with only the .NET 10 SDK, use these
commands from `app/`. The first restore needs NuGet access.

```sh
dotnet build -c Release
dotnet test -c Release
dotnet run -c Release --project src/HeatEditor.App
```

Open the examples menu and choose **New plate** to start with a blank,
insulated steel plate. Select a side and choose **Fixed temperature** or
**Convection** to drive heat flow. Add a shape, drag it or its lower-right
handle, then select a material. Use the layer arrows to change precedence.
Press Enter or leave a numeric field to apply a valid edit.

**Simulate** starts integration. Space toggles playback. Drag A or B in
temperature mode to sample another cell. Select a boundary label or bar
to edit it. Use Ctrl (Cmd on macOS) with O, S, Z or Shift+Z for open,
save, undo or redo. Delete removes the selected shape. The last case is
stored under LocalApplicationData/HeatEditor/last.json on clean close.

Use **PNG** to export the temperature grid or probe histories at 1600 × 900.
Both files are rendered by ScottPlot from the data at the moment of selection.
The map displays actual mesh cells, with voids in white and y increasing downward.
The interactive canvas retains smooth Skia geometry and contours.

## Scope

The editor simulates a 2D, unit-depth, Cartesian plate with constant
properties. The visible circles are smooth but the solver assigns whole
cells by their centres. Domain dimensions, grid spacing, initial temperature
and probe coordinates can be specified in JSON. There is no 3D, STL,
radiation, phase change or temperature-dependent material model.
The desktop solver is currently C#. The earlier P/Invoke console program
is preserved separately in `cli/` and uses the original Rust case format.
Its invocation from the repository root now uses `--project app/cli`.

## Verification

Run the optional desktop smoke test with HEAT_EDITOR_REVIEW set to the
absolute path of an existing disposable output directory. It skips normal
session recovery, writes geometry.png, light.png, dark.png, map.png and traces.png, exercises
the examples and file round-trip, then closes. The screenshots are
renders of the actual Avalonia content, excluding OS window chrome.

[Architecture](docs/architecture.md) · [Numerics and validation](docs/numerics.md) · [File format](docs/file-format.md)
