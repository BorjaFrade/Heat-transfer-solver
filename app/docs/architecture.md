# Architecture

HeatEditor.Core owns Plate, Shape, Edge, the versioned CaseFile codec,
History and IThermalSolver. The project has no GUI references. The example
files in the repository are copied into the app and test output directories
by Directory.Build.targets. The console program is independent of the solution.

HeatEditor.App builds its views in C#. EditorViewModel owns the selection,
mode, history, simulation and sampled curves. The window uses view-model
notifications to rebuild selections and a dispatcher timer for live frames.
Labels are stored in Assets/en.json. PlateView arranges native edge buttons
above a custom surface. Skia records an immutable picture on the UI thread.
The compositor replays it through an ICustomDrawOperation. Drawing shapes
in order with clear blending for voids creates a geometric alpha mask.
The heat image uses source-in blending and the contour strokes use
source-atop. Eleven contour levels use linearly interpolated marching
squares on cell centres. The chart keeps independent, decimated histories.

## State and concurrency

Edits replace the affected shape or boundary array. Pointer movement uses
a temporary preview and commits on release. Probe movement updates the
probe location and clears only its trace. A simulation session has one
worker. It assembles the stencil and advances without accessing UI objects.
The worker checks cancellation between steps and publishes a complete
Frame by volatile reference. The UI polls at roughly 30 Hz. A cancelled
worker cannot publish into a replacement session. Pausing retains the
field. Frame production is paced to about 0.6 simulated seconds per 33 ms
for the default mesh. The session stops at the steady-state threshold.

## Rust replacement

Implement IThermalSolver in an adapter that owns a native handle. Translate
the validated case once at construction. Keep fields and coefficients in
Rust. Use a batched native step routine with cancellation between batches,
then copy a snapshot into managed memory with the same x-fastest layout,
time, maximum absolute rate and four inward fluxes. Release the handle
with SafeHandle. Replace the solver construction in Session and run the
analytical and regression tests against both implementations before
switching. The existing CLI ABI writes CSV and lacks this session contract.
