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
Skia interpolates nodal colours and intersects triangle edges with
isotherms. ScottPlot renders sampled maps and retained probe traces.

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

ThermalSolver.Create chooses the solver for a drawing. Solver handles bars.
RadialSolver detects concentric parts and spheres, runs Solver along the radius
and maps the result to the triangles. PlanarSolver owns a SafeHandle
for other plates and blocks. All implement IThermalSolver. The planar adapter
passes SI geometry, material and load inputs to hs_planar. The returned
metadata contains the triangle indices, node coordinates and mesh quality.
A spatial index accelerates barycentric queries. A separate cancellation
flag lets a worker abandon obsolete mesh requests. Rust owns the assembled
rows, time integration and factorisations. The planar calls are
`hs_planar_step` for one accepted step, `hs_planar_field` for the layer-major
temperature array, `hs_planar_info` for mesh metadata and energy rates,
and `hs_planar_free` for disposal. The 1D path uses `hs_step`, `hs_snapshot`
and `hs_free` with the original x-fastest layout.
The console references HeatEditor.Core and uses the same managed adapters.
hs_cells copies material, initial state and region arrays during creation.
hs_grid transfers planar coordinates and connectivity into caller buffers.
hs_steady and hs_planar_steady operate on dedicated sessions. A shared
atomic flag supports cancellation during CG. The managed code retains
only opaque handles. The UI stores probe samples separately from fields.

## Exports

Replay runs a case again and hands over every step. The solver is
deterministic, so the steps match the first run and none has to stay in memory.
RawData writes them as CSV or JSON for the app and the console. ReportData
integrates the heat rates over the steps and PdfReport draws the pages with the
PDF backend of Skia. ExportWindow holds the options, progress and cancellation
of both. Film renders the video from the retained fields.

## Physics solver

A case with a `physics` object uses `core/src/advanced.rs` through PhysicsSolver.
It shares the mesh, sources and sparse solvers with the linear engine and keeps
its own time history. Plate.Follow renumbers the conditions when an edit adds,
removes or reorders surfaces.

## Planar Rust library

The mesh and assembly modules are independent of Avalonia. [geometry.rs](../../core/src/geometry.rs) represents a closed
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
controller. The v4 codec stores contours and loads independently of the generated mesh.
The managed application receives copied vertex and temperature arrays.

## Drawings and materials

HeatEditor.Core uses ACadSharp for CAD documents. The import preview
converts model-space geometry to normal contours, then validates and
meshes the proposed case on a worker. The editor commits it once.
Depth-limited blocks share XY nodes. Rust supplies per-layer triangle
material indices with negative entries for voids. The client copies
the data into GridData for slices, probes and exports.

Case material IDs index a local table of conductivity and volumetric
heat capacity. The library is an independent JSON collection in local
application data. The solver and console read the embedded case data.
See [sources](materials.md) and [case versions](file-format.md).
