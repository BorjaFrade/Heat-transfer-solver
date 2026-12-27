# HeatEditor

Native 2D plate editor and transient heat simulator for .NET 10. The UI is
in Spanish. It uses Avalonia Desktop and Fluent for the native window,
CommunityToolkit.Mvvm for view-model notification, SkiaSharp (provided
by Avalonia) for the canvas and ScottPlot.Avalonia for probe histories.
Onest is bundled under the [SIL Open Font License](src/HeatEditor.App/Assets/OFL.txt).
The test project uses xUnit, its Visual Studio adapter and Microsoft.NET.Test.Sdk.

![Temperature map in light mode](docs/light.png)

[Geometry view](docs/geometry.png) · [Dark mode](docs/dark.png)

## Build and run

Install the .NET 10 SDK. A graphical desktop and the standard Avalonia
platform libraries are needed for the app. NuGet access is needed on
first restore. Run these commands from the app directory.

```sh
dotnet build -c Release
dotnet test -c Release
dotnet run -c Release --project src/HeatEditor.App
```

Open the examples menu and choose **Placa nueva** to start with a blank,
insulated steel plate. Select a side and choose **Temperatura fija** or
**Convección** to drive heat flow. Add a shape, drag it or its lower-right
handle, then select a material. Use the layer arrows to change precedence.
Press Enter or leave a numeric field to apply a valid edit.

**Simular** starts integration. Space toggles playback. Drag A or B in
temperature mode to sample another cell. Select a boundary label or bar
to edit it. Use Ctrl (Cmd on macOS) with O, S, Z or Shift+Z for open,
save, undo or redo. Delete removes the selected shape. The last case is
stored under LocalApplicationData/HeatEditor/last.json on clean close.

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
session recovery, writes geometry.png, light.png and dark.png, exercises
the examples and file round-trip, then closes. The screenshots are
renders of the actual Avalonia content, excluding OS window chrome.

[Architecture](docs/architecture.md) · [Numerics and validation](docs/numerics.md) · [File format](docs/file-format.md)
