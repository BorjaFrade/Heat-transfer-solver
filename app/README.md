# HeatSim

This is the reference of the desktop app. For a first contact read the
[user guide](../guide/user-guide.pdf), which explains every function with
screenshots.

HeatSim is a native geometry editor and transient heat simulator for .NET 10.
The UI is in English. It uses Avalonia Desktop and Fluent for the native window,
CommunityToolkit.Mvvm for view-model notification, SkiaSharp (provided
by Avalonia) for the canvas and ScottPlot.Avalonia for probe histories.
Onest is bundled under the [SIL Open Font License](src/HeatEditor.App/Assets/OFL.txt).
The test project uses xUnit, its Visual Studio adapter and Microsoft.NET.Test.Sdk.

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

Choose **New > Blank part** to start with a blank,
insulated steel plate. Select a side and choose **Fixed temperature** or
**Convection** to drive heat flow. Add a shape, drag it or its lower-right
handle, then select a material. Use the layer arrows to change precedence.
Press Enter or leave a numeric field to apply a valid edit.

HeatSim follows the light or dark theme of the system. Click the moon or sun
next to **Settings** to choose one. The choice is remembered on this computer
and is not saved in the case.

### Drawing a part

Select **Geometry** and click empty canvas space to select the base.
Choose a rectangle, circle, L, T or **Draw part** in the inspector.
The **Polygon** tool adds a material or void layer. Click the vertices,
then press Enter or click the first vertex. Backspace removes the last
vertex and Escape cancels. Set the material of a cutout to Void.

Select a side to see its handles. Drag the starting vertex to reshape
it or the midpoint to bend it into an arc. Enter a chord length, direction
or signed sweep for numeric control. Add or remove a vertex in the same
panel. Open Geometry in the inspector to rotate the selection or set
snap spacing. A spacing of zero disables snapping. Roll the wheel to
zoom at the cursor, drag with the middle button to pan and use Fit to reset.

### Boundary conditions and fixed temperatures

Click an edge or choose a numbered portion in the inspector. Use Shift,
Ctrl or Cmd for multiple selection on a contour, or choose **All sides**.
Use **Split side** to halve a portion, including on circles. Choose
insulation, temperature or convection. Copy and paste transfer the
condition between selections. A covered or internal edge has no exposed
area. Heat flows through material interfaces without an external film.

Convection and insulation both allow extra applied heat. Enter either a
total per selected portion in W or a flux in W/m². Positive values add
heat to the part. The lower and upper faces can exchange heat with ambient air.
At a shared vertex distinct prescribed temperatures are averaged.

Choose **+ Fixed point** and click a solid location. A point starts at
100 °C. Point constraints and point heaters are mesh sensitive. Use
**Convert to disk** to model a finite contact instead.

### Heat sources and results

Select the base and choose **+ Whole part** to heat every solid region.
Select a material insert and choose **+ Zone** to heat only that insert. Use **+ Line** and click two
positions, or **+ Point** and click once. Expand a source to set its
power. Use negative values for cooling. Line and zone entries can switch
between total power and density. Re-enter the value in the displayed
unit when changing modes. Blocks accept a depth interval for a point or
line. A warning identifies isolated loads with no steady solution. Use
a finite stop time to study them.

**Over time** makes the power of a source change during the run. The small
graph shows the resulting curve.

| Choice | Use it for | Values |
|---|---|---|
| Constant | A steady load | Power |
| Table | Measured or custom curves | One time and one power per row |
| On and off | Duty cycles | Power, lowest power, time on, period |
| Sine wave | Daily or periodic loads | Power, lowest power, period |
| Gradual shutdown | Residual heat | Power, lowest power, time constant, start |

Type or paste the table rows and choose **Apply table**, or use **Load file…**
with a CSV, text or JSON file. Two rows with the same time make a jump. Columns
copied from a spreadsheet work, also with decimal commas. The same curves can be
written in the [case file](docs/file-format.md#heat-sources-that-vary-with-time).
Sources that repeat need a final time.

Try [the L bracket](../examples/bracket.json), [line heater](../examples/heater.json),
[5 W chip](../examples/chip.json) or [convective heat sink](../examples/sink.json).
Round parts have their own group in **Examples**. All of them have an exact
solution, which the tests compare with the program.

| Example | Part | Heat transfer | Result |
|---|---|---|---|
| [Solid cylinder](../examples/rod.json) | Carbon steel, Ø 50 mm | From 600 °C into oil at 40 °C, h = 600 | Centre 161.1 °C after 120 s |
| [Heated cylinder](../examples/heated-rod.json) | Stainless steel, Ø 20 mm | 10 MW/m³ inside, water at 20 °C, h = 1000 | Centre 86.6 °C, surface 70 °C |
| [Pipe](../examples/pipe.json) | Carbon steel, Ø 50 / 40 mm | Water at 80 °C, still air at 20 °C | Loses 93.0 W/m |
| [Insulated pipe](../examples/insulated-pipe.json) | The same pipe with 30 mm of glass fiber | Steam at 150 °C, still air at 20 °C | Loses 34.4 W/m, surface 29.9 °C |
| [Solid sphere](../examples/ball.json) | Glass, Ø 40 mm | From 300 °C in air at 20 °C, h = 50 | Centre 34.7 °C after 900 s |
| [Hollow sphere](../examples/hollow-sphere.json) | Polystyrene foam, Ø 220 / 160 mm | Ice water inside, air at 25 °C | Gains 3.36 W |

The last group has sources that change with time.

| Example | Part | Heat source | Highest temperature |
|---|---|---|---|
| [Reactor fuel pebble](../examples/pebble.json) | Graphite sphere, Ø 60 mm, with fuel in the inner 50 mm | 595 W, then residual heat after shutdown | Centre 563 °C in helium at 500 °C |
| [Hollow fuel rod](../examples/fuel-rod.json) | Uranium dioxide tube, helium gap and zirconium cladding, Ø 9.1 mm | 15.7 kW/m in two steps, then shutdown | Fuel 851 °C in water at 305 °C |
| [Processor and heat sink](../examples/processor.json) | Section through a board, chip, thermal grease and finned aluminum | 35 W for 2 min, 5 W for 2 min | Chip 65.6 °C in air at 25 °C |

The pebble follows the [HTR-PM reference model](https://virtualtestbed.inl.gov/htgr/htr-pm/core-multiphysics/model-description.html)
(250 MW over 420,000 pebbles) and the rod the VVER-1000
[dimensions](https://koreascience.kr/article/JAKO201711553399035.pdf) and
[average load](https://data.epo.org/publication-server/rest/v1.2/patents/EP0986068NWA1/document.pdf).
Film coefficients, graphite and helium properties are nominal values. Properties
do not change with temperature, so use these cases to learn and compare, not for
design. The processor is a section, so heat does not spread along its 40 mm depth.

Choose **Heat flux** to see in-plane flux magnitude and arrows. Open
**Energy balance** for signed heat rates and storage. Side labels give the
region number (zero for the base), side and portion. W/m divides rates by
the physical thickness in metres. The lower chart always shows temperature.

### Materials

Select a region and open **Materials**. Search **User library**, choose a
material and use **Apply to selection** to copy it into the case. **Save**
updates the library independently. **This case** lists the local choices.
Edit a local copy to update all its assignments, or duplicate a preset
into the library first. Undo restores the previous case assignment.
The inspector also offers Void for inner regions.

**Import JSON** adds library entries and skips exact duplicates.
**Export JSON** writes the selected collection. The library starts with
[25 documented materials](docs/materials.md) and saves changes under
LocalApplicationData/HeatEditor/materials.json. Library deletion requires
a second click. Reassign all uses before removing a case entry.

### Settings

Open **Settings** or click the size above the canvas. Use the three
shortcuts in the title row to reach each section. Tab moves through
controls, Space activates a focused button, Enter applies valid changes
and Escape cancels. Each section has its own **Restore defaults** action.

1. **Geometry** selects the part and its dimensions in millimetres. A block
   extrudes the drawing through its depth. A sphere takes its
   outer and inner diameters and shows the section through its centre. Use an
   inner diameter of zero for a solid. For a cylinder choose Plate and draw a
   circle, with another circle set to Void for a tube. HeatSim uses cylindrical
   or spherical equations by itself when the part allows it. Enter the initial temperature in °C.
2. **Mesh** shows the actual triangulation of a plate or block, including
   the node count, smallest angle and size range. Normal targets the short
   in-plane side divided by 12, 32 segments per circle, growth 0.20 and
   three elements across narrow gaps. Coarse doubles spacing and halves
   curve resolution. Fine halves spacing and doubles resolution.
   Choose Custom to edit these values and the edge and hole sizes.
   The inspector accepts a local spacing for a shape or side.
   For bars the preview uses the one-dimensional grid.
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
Drag the slider above the canvas from **Lower face** to **Upper face** to see a
block in slices. Each step is one mesh layer and the label gives its height.
The arrow keys move one layer at a time.

#### Advanced

Choose Forward Euler, Backward Euler, BDF2 (default) or BDF3 with either
Automatic or Fixed time steps. Automatic mode uses the mesh stability limit
for Forward Euler and the accuracy target for every integrator.
Forward Euler splits unsafe fixed steps and
disables the linear solver selector. Under Settings → Advanced → Linear
solver, Automatic (default) picks Cholesky or conjugate gradient from the
mesh and the time step. Choose Cholesky, conjugate gradient, LU or QR to
keep one solver for every mesh. See the [limits and measured errors](docs/numerics.md).
Set the steady rate in °C/s or toggle the canvas grid in this section.

### Simulation

**New** starts from a blank part or from a copy of an example. Opening an
example or a file only shows the part. **Simulate** starts the
calculation and becomes **Pause**. Space does the same. A paused run keeps its
field and probe history until **Resume**, and the square (**Stop**) discards it
and returns to the initial temperature. Once the run reaches steady state or its
final time, the button offers **Restart**.

### Going back in time

Drag the vertical line of the chart to see any earlier instant: field,
isotherms, probe values and energy balance. The time at the left shows
milliseconds and the chart fades what comes later. Click the chart to use the
arrow keys, which move between the instants that HeatSim kept, or Home and End.

Moving the line pauses the calculation. **Resume** continues it from the last
instant. HeatSim keeps up to 2048 fields or 64 MiB, spread over the run.
A screenshot, a field CSV and the pictures of the report show the instant on
screen. Raw data, curves and videos cover the whole run.

Choose **+ Add probe** and click a solid location. Use **Probes** to edit the
name, colour or coordinates, or remove a probe. Up to 12 are supported.
A name such as Heat sink appears next to the chart. The drawing shows its letter.
Moving or adding a probe resamples the retained fields, even after steady
state. Long runs retain fewer intermediate times to limit memory.

Drag any probe in **Temperature** mode to sample another location. Select a boundary label or bar
to edit it. Use Ctrl (Cmd on macOS) with O, S, Z or Shift+Z for open,
save, undo or redo. Delete removes the selected shape. The last case is
stored under LocalApplicationData/HeatEditor/last.json on clean close.

## Scope

Plates and blocks classify each triangle by its centroid. Bars sample
the drawing along its centreline. Block regions can have individual depth ranges. Spheres need concentric layers with one condition per surface.

## Thermal conditions

Open **Thermal conditions…** on the drawing or solid editor. Choose a surface,
fixed point, or body. Set the underlying condition in the main editor first.
Use the table checkbox to override an individual value. Paste two columns
from a spreadsheet or load CSV, inspect the curve and apply the table, then
apply the dialog. Repeat uses the final time as the period. Enter the same
time twice to step from the first value to the second. Set an end time for
a repeating cycle and choose a time in seconds for a direct steady solve.

Conditions stay with their surface when you add, remove, reorder or split
shapes. Undo restores both together.

The material section accepts conductivity and specific heat tables against
temperature in °C, directional conductivity along the domain axes and contact
resistance in m² K/W. Advanced controls set the nonlinear tolerance and iteration
limit. Semi-implicit Euler freezes coefficients once per step. Check ΔQ for the
energy discrepancy when specific heat varies.

Radiation assumes a small grey surface facing a large isothermal environment.
It can share a surface with convection. This approximation neglects mutual
irradiation and view factors. It can substantially overpredict heat loss in
enclosed cavities, narrow channels and facing fins. Phase change is excluded.

Try [plate cooling](../examples/radiative-plate.json) or the
[thermal cycle](../examples/thermal-cycle.json) made from
[two CSV columns](../examples/thermal-cycle.csv). Both run with the shared
Rust engine. From the repository root, run

```sh
dotnet run --project app/cli -c Release -- run examples/radiative-plate.json --out results/cooling --csv --vtk --report
dotnet run --project app/cli -c Release -- run examples/thermal-cycle.json --steady --instant 8 --out results/cycle --csv
```

Both cases are also in **New > From an example**.

For v9, field CSV export also writes a sibling `*.balance.csv`. VTK FieldData
includes the balance and iteration diagnostics. See [numerics](docs/numerics.md)
for sign, method and validation details.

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

To regenerate the reference screenshots on macOS or Linux after a Release build, run

```bash
review_dir=$(mktemp -d)
HEAT_EDITOR_REVIEW="$review_dir" dotnet src/HeatEditor.App/bin/Release/net10.0/HeatSim.dll
printf '%s\n' "$review_dir"
```

The review includes the reopened L bracket, flux vectors and mesh preview.
Keep the rendered files outside the source tree.

### Checking mesh sensitivity

In Settings → Mesh select **Check mesh** after the preview loads. Close
the results window to cancel. Compare peak temperature, numbered probes
and inward heat by boundary tag across three resolutions. The estimated
fine error is indicative and can underestimate the actual error. Use a
common final time for transient comparisons.

Use the arrow by **Simulate** to start **Transient** or **Steady state**.
Steady state shows current probe values without a time history. Stop
discards the session. A direct factorization already in progress may
finish before its worker exits.

For transient cases without sources or applied heat, a warning records
excursions beyond the initial and boundary range by over 0.1% of its
width. It persists even if later steps return within bounds.

### Saving a picture or a video

The two buttons at the corner of the canvas save what you see: the part with
its isotherms and probes, the time, the chart and the color scale. Tools and
side panel are left out.

The camera saves a PNG or JPG with twice the resolution of the window. It is
taken when you press the button, so a running simulation does not change it.
Move the line of the chart first to save an earlier instant. The window of
imported solids has the same two buttons and the same chart.

The film camera saves an MP4 video from time zero to the last instant, which is
steady state or the final time once the run ends. Choose its length: 5, 10, 20 or 40
seconds, plus one on the final field. The color scale stays fixed and the
curves grow with time. The window shows each picture while it is written and
**Cancel** discards the file. Pictures between kept instants are interpolated.
The video uses H.264 at 30 pictures per second, up to 1920 pixels wide.

### Exporting results

**Export** in the top bar gathers everything that HeatSim can write. The window
of imported solids has the same menu. Except for the model, run a simulation first.

| Entry | Result |
|---|---|
| Model (JSON) | The case, to open it again in HeatSim or run it in the console |
| Raw data (CSV or JSON) | Every calculated step, for probes or for all nodes |
| Report (PDF) | Pictures, curves, heat balance, run statistics and the whole setup |
| Video (MP4) | The run in 5, 10, 20 or 40 seconds |
| Screenshot (PNG or JPG) | The part and the chart as you see them |
| Other formats | Temperature map, probe chart, field CSV, VTK series and Markdown report |

#### Raw data

HeatSim repeats the run with the same steps and writes each one, so the file
does not depend on the instants kept in memory. The window shows the expected
size before you save. Keep one of every N steps to make it smaller. The first
and the last step are always there.

CSV makes a folder with these files. Numbers use a decimal point and all the
digits. Times are in seconds, temperatures in °C, positions in mm and heat in W.
Positive heat enters the part.

| File | One row per | Columns |
|---|---|---|
| `case.json` | | The case that produced the data |
| `steps.csv` | Step | Step, time, step size, probes, highest and lowest temperature, each heat rate and iterations |
| `nodes.csv` | Node | Number, position and material. With all nodes only |
| `elements.csv` | Triangle | Its three nodes, layer and material. Plates and blocks only |
| `temperatures.csv` | Step | Time and one column per node. With all nodes only |

JSON puts the same information in one file.

#### Report

The PDF contains a summary, the temperature map, the probe curves, the heat
balance in power and energy, and the setup. The setup lists the geometry, mesh,
time step, integrator, solver, materials, conditions and sources. You can add a
title, an author and notes. HeatSim repeats the run to integrate the energy over
every step.

#### Other formats

Field CSV uses mm. VTK uses metres, °C and W/m². Open `series.pvd` for the
retained fields or an individual VTU for one field. The material codes are 0
steel, 1 copper, 2 aluminum and 4 custom. Triangles use the original mesh.
Wedges connect layer centres and extend to the lower and upper faces with the
boundary temperature. Heat flux is evaluated at the element centre. For a bar
use field CSV instead.

Use **Open** to [import DXF or experimental DWG](docs/import-dxf.md).
In Block mode select an inner region to set its start and end depth.

For solids, [prepare an STL or OBJ](docs/import-3d.md) and use **Open**.
The dedicated 3D window has its own **Save** button and **Export** menu.
