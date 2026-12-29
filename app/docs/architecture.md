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
squares on cell centres. ScottPlot rebuilds each curve from the same retained temperature fields.

## State and concurrency

Edits replace the affected shape or boundary array. Pointer movement uses
a temporary preview and commits on release. Probe movement updates the
probe location and resamples retained fields. A simulation session has one
worker. It assembles the stencil and advances without accessing UI objects.
The worker checks cancellation between steps and publishes a complete
Frame by volatile reference. The UI polls at roughly 30 Hz. A cancelled
worker cannot publish into a replacement session. Pausing retains the
field. Playback at 1× or 10× uses elapsed time excluding pauses. Max runs without waiting. The worker publishes at most 30 regular frames per second plus the last frame. A bounded queue keeps early samples during short runs. Final time or a steady field ends integration.
FieldHistory retains up to 2048 snapshots within a 64 MiB data budget
plus the latest frame. It halves sampling frequency when full.

## Native solver

Solver implements IThermalSolver and owns a SafeHandle. It sends a
rasterised case in SI units to hs_new once. Rust owns the assembled
rows, time integration and factorisations. hs_step advances one accepted step and reports its duration.
hs_step returns the time and maximum absolute rate. hs_snapshot copies the x-fastest temperature field and six inward boundary fluxes. hs_free releases the session.
The CSV entry point builds a session from the console case format.

## Planar Rust library

The first three geometry milestones are independent of Avalonia and the
desktop ABI. [geometry.rs](../../core/src/geometry.rs) represents a closed
contour by the starts of its sides. A side has a stable ID, signed sweep
in radians, optional target size and a sorted list of fraction/tag pairs.
A span ends at the next fraction or at 1. Each contour needs unique side
IDs across the part. Boundary tags can be shared deliberately.

[mesh.rs](../../core/src/mesh.rs) triangulates constraints and discards
exterior and void triangles. The first contour clips the part. Within
that envelope the last containing contour sets the region and material.
The last coincident segment labels an exposed edge. Internal material
interfaces have no external boundary condition. The mesh contains no
temperature history. Mesh generation checks an atomic cancellation flag
between batches. A single library operation can delay cancellation.

[fem.rs](../../core/src/fem.rs) assembles the sparse free-node graph.
It keeps the original rows for reactions, maps free indices to the full
nodal field and shares the existing Rust session, factor cache and time
controller. No mesh pointers cross the desktop ABI. The v3 reader, 1D
models and desktop finite-volume sessions are unchanged at this checkpoint.
