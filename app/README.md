# HeatSim

Native geometry editor and transient heat simulator for .NET 10. The UI is
in English. It uses Avalonia Desktop and Fluent for the native window,
CommunityToolkit.Mvvm for view-model notification, SkiaSharp (provided
by Avalonia) for the canvas and ScottPlot.Avalonia for probe histories.
Onest is bundled under the [SIL Open Font License](src/HeatEditor.App/Assets/OFL.txt).
The test project uses xUnit, its Visual Studio adapter and Microsoft.NET.Test.Sdk.

![Temperature map in light mode](docs/light.png)

[Geometry view](docs/geometry.png) · [Dark mode](docs/dark.png)

## Build and run

On macOS, use the launcher below to build and start the application
bundle with its Dock icon. Direct `dotnet run` skips bundle creation.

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
script before HeatSim opens. Use `bash ../run.sh --build-only`
to skip both tests and launch. Use `bash ../run.sh --test-only` to run the test suites without opening a window. From the repository root the equivalent
commands are `bash run.sh` and `bash run.sh --build-only`. See the
[root README](../README.md) for the Rust console examples.

With Cargo and .NET 10 installed, use these
commands from `app/`. The first restore needs NuGet access.

```sh
dotnet build -c Release
dotnet test -c Release
dotnet run -c Release --project src/HeatEditor.App
```

Click **New plate** (the page with a plus sign next to **Open**) to start with a blank,
insulated steel plate. Select a side and choose **Fixed temperature** or
**Convection** to drive heat flow. Add a shape, drag it or its lower-right
handle, then select a material. Use the layer arrows to change precedence.
Press Enter or leave a numeric field to apply a valid edit.

### Boundary conditions and fixed temperatures

The right panel lists the active faces under **Boundary conditions**.
Choose an edge there or click its label on the canvas. Select **Insulated**
to block heat flow, **Fixed temperature** to prescribe a surface temperature,
or **Convection** to specify the air temperature and film coefficient.

Choose **+ Fixed point** and click a solid cell. The point starts at 100 °C.
Change **Temperature** and press Enter to apply it. Click a marker or its
entry in the inspector to edit or remove it. Escape cancels placement.
The point holds a cell at the specified temperature throughout the run.
Probes only measure temperatures. If a void covers a point it becomes
inactive until solid material covers that cell again.

[Edge controls](docs/boundaries.png) · [Fixed temperature point](docs/point.png)

### Custom material

[View the material dialog](docs/materials.png)

Select the plate or a shape, then open **Materials** next to **Geometry**.
Enter a name, thermal conductivity, density and specific heat. The dialog
shows the resulting volumetric heat capacity. **Save** stores the definition
in the current case. **Save and apply** also assigns it to the selection.
You can then reuse it from the inspector. Each case has one shared custom
material. Editing it updates all layers using it and resets the simulation.
Undo restores the previous definition and assignment.

### Settings

Open **Settings** or click the size above the canvas. Use the three
shortcuts in the title row to reach each section. Tab moves through
controls, Space activates a focused button, Enter applies valid changes
and Escape cancels. Each section has its own **Restore defaults** action.

1. **Geometry** selects the part and its dimensions in millimetres. A block
   extrudes the drawing through its depth. For a cylinder or sphere, X
   measures distance from the inner radius. Use an inner radius of zero for
   a solid. Enter the initial temperature in °C.
2. **Mesh** controls the distance between nodes. Coarse, Normal and Fine
   target 12, 25 and 50 intervals on the shortest active side. Choose
   Custom for a specific spacing. The preview shows materials, holes,
   grid counts and actual spacing. Each axis is fitted independently.
   On a 100 × 50 mm plate a request of 0.3 mm yields 333 × 167 cells
   with spacings of about 0.300300 and 0.299401 mm. Check warnings for
   details thinner than three cells. This geometric check is an estimate.
3. **Time** stops at the final time, at steady state or at the first of
   those limits. Choose seconds, minutes or hours. Automatic accuracy
   targets 0.5, 0.1 or 0.02 °C of local error per step for Low, Normal
   or High. These values do not bound total error or mesh error.
   Playback at 1× or 10× paces the simulation when computation permits.
   Max runs without delays. Playback is a local preference.

For a first run, open the hole example, select **Time**, choose **Final
time**, enter 40 seconds and choose High. Leave Advanced collapsed,
apply the changes and select **Simulate**. Expect approximately 76.5 °C
at A and 20.7 °C at B.

Changes stay in the preview until **Apply**. Reducing the part keeps
intersecting shapes clipped at the boundary. If items fall outside,
review the counts and confirm removal. One undo restores the entire case.
Choose a Z slice above the canvas to inspect a block.

[Geometry and mesh](docs/settings.png) · [Time](docs/time.png) · [Block](docs/block.png) · [Bar](docs/bar.png) · [Cylinder](docs/cylinder.png) · [Sphere](docs/sphere.png)

#### Advanced

Choose Forward Euler, Backward Euler, BDF2 (default) or BDF3 with either
Automatic or Fixed time steps. Automatic mode uses the mesh stability limit
for Forward Euler and the accuracy target for implicit integrators.
Forward Euler splits unsafe fixed steps and
disables the linear solver selector. Choose Cholesky (default), conjugate
gradient, LU or QR under Settings → Advanced → Linear solver. The choice
stays fixed across mesh changes and works with automatic time stepping. See the [limits and measured errors](docs/numerics.md).
Set the steady rate in °C/s or toggle the canvas grid in this section.

[Advanced settings](docs/implicit.png)

### Simulation

**Simulate** starts integration. Space toggles playback. **Pause** keeps
the current field and probe history for **Resume**. During a run or pause,
the circular arrow (**Restart**) starts again at time zero. The square
(**Stop**) returns to the initial temperature and waits for **Simulate**.
Both clear probe histories and preserve the case and probe locations.
At steady state the main button becomes **Restart**.

Choose **+ Add probe** and click a solid cell. Use **Probes** to edit the
name, colour or coordinates, or remove a probe. Up to 12 are supported.
Moving or adding a probe resamples the retained fields, even after steady
state. Long runs retain fewer intermediate times to limit memory.
[Probe histories](docs/probes.png)

Drag any probe in **Temperature** mode to sample another cell. Select a boundary label or bar
to edit it. Use Ctrl (Cmd on macOS) with O, S, Z or Shift+Z for open,
save, undo or redo. Delete removes the selected shape. The last case is
stored under LocalApplicationData/HeatEditor/last.json on clean close.

Use **PNG** to export a profile for a bar or radial model, the current
XY slice for a block, a temperature map for a plate or the probe histories
at 1600 × 900.
Both files are rendered by ScottPlot from the data at the moment of selection.
The map displays actual mesh cells, with voids in white and y increasing downward.
The interactive canvas retains smooth Skia geometry and contours.

## Scope

Shapes assign material at cell centres. Bars and radial models sample
the drawing along its centreline. Blocks use the same material drawing
at every depth. The radial models assume no angular or axial variation.
Materials have constant properties. STL import, radiation and phase
change are outside the current model. The console in `cli/` uses its
own JSON schema and the same Rust engine.

## Distribution

From the repository root use `bash package.sh` for one native target or
`bash package.sh --all` on Apple Silicon with Docker for all six packages.
See the [release guide](../packaging/README.md).

## Verification

Run the optional desktop smoke test with HEAT_EDITOR_REVIEW set to the
absolute path of an existing disposable output directory. It skips normal
session recovery, captures the settings, materials, probes and temperature views, checks the examples, file round-trip and final times, then closes. The screenshots are
renders of the actual Avalonia content, excluding OS window chrome.

[Architecture](docs/architecture.md) · [Numerics and validation](docs/numerics.md) · [File format](docs/file-format.md)
