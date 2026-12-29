# HeatSim desktop JSON v3

Desktop cases store the problem definition in millimetres, seconds and °C.
A reopened case starts at time zero. The [console](../../README.md#console-case-format-and-limits)
uses a separate unversioned schema with dimensions in metres.

## Complete example

Save this example as a JSON file and open it with HeatSim. The bar is
100 mm long, with an insulated right end and a heated left end. The
second dimension specifies the drawing height. In 1D the solver samples
the centreline. The solver stops after 60 seconds.

```json
{
  "version": 3,
  "settings": {
    "geometry": {"type":"Bar","inner_radius":0,"depth_mm":0,"layers":1},
    "mesh": {"level":"Custom","spacing_mm":1},
    "time": {
      "mode":"Automatic","accuracy":"Normal","dt":0,
      "integrator":"BDF2","linear_solver":"Cholesky","end":60,"steady_rate":0
    },
    "view": {"grid":false}
  },
  "domain": {"size_mm":[100,20],"material":"steel"},
  "initial_temperature": 20,
  "shapes": [],
  "boundaries": {
    "left":{"type":"temperature","value":100},
    "right":{"type":"insulated"},
    "top":{"type":"insulated"},
    "bottom":{"type":"insulated"},
    "front":{"type":"insulated"},
    "back":{"type":"insulated"}
  },
  "probes":[{"name":"A","color":"#B02A5F","position":[20,10]}]
}
```

## Settings

Include all four groups and their fields. Unknown settings are rejected.

- `geometry.type` accepts Bar, Plate, Block, Cylinder or Sphere.
  `inner_radius` is measured in mm. For radial models the outer radius
  is the inner radius plus the drawing width. Blocks use `layers` equal
  intervals across `depth_mm`. Zero depth restores the legacy convention
  of depth equal to layers times spacing.
- `mesh.level` accepts Coarse, Normal, Fine or Custom. `spacing_mm` is
  the target. Each active dimension uses the nearest integer count,
  with at least one cell. Actual spacing equals length divided by count.
  The desktop limit is 250,000 cells.
- `time.mode` is Automatic with `dt` zero and BDF2, or Fixed with a
  positive `dt`. Fixed integrators are Explicit, Implicit, BDF2 and BDF3.
  `accuracy` accepts Low, Normal or High. `linear_solver` accepts
  Cholesky, CG, LU or QR. Early v3 files with Automatic load as Cholesky. Explicit steps skip the linear solve.
- `end` and `steady_rate` each use zero to disable the condition. Enable
  at least one. With both enabled the first reached stops the run.
- `view.grid` toggles the canvas grid. Playback speed stays in the local
  application preferences.

## Drawing and boundaries

Coordinates start at the upper left and increase rightward and downward.
A block adds Z from front to back in mm. A pair without Z loads at Z = 0.
The cell index on each axis uses floor(position / actual spacing),
clamped at the final face.

- `domain.size_mm` gives width and height in [1, 10000].
  `domain.material` accepts steel, copper, aluminum or custom.
- `initial_temperature`, imposed temperatures and ambient temperatures
  are in [−200, 2000] °C.
- `shapes` contains up to 256 layers from bottom to top. Each has a
  material, which may also be void. A rect uses origin and size pairs.
  A circle uses a center pair and a radius. Dimensions and radii are
  in [1, 10000] mm. Shapes intersecting a reduced drawing remain clipped.
- Include all six boundary objects even for inactive axes. Types are
  insulated, temperature (value in °C) or convection (ambient in °C
  and h in [1, 100000] W/(m² K)).
- `probes` contains up to 12 items with unique 1–12 character names,
  hexadecimal RGB colors and positions. Probes inside voids have no reading.
- Optional `fixed_points` contains entries such as
  `{"position":[48.5,18.5],"temperature":100}`. Positions snap to cell
  centres. Only one point per cell is allowed. Points in voids are inactive.

## Migration

Version 1 files such as [hole.json](../../examples/hole.json) restore the
plate, four boundaries and probes A and B. The two missing faces are
insulated. Version 2 [fixtures](../tests/HeatEditor.Core.Tests/Fixtures)
use the layout from `9509211` and include unknown names to test migration.

Both versions preserve `cell_mm` as Custom spacing. A zero or absent
step uses automatic BDF2. Positive steps keep the previous explicit or
implicit scheme. Unknown schemes fall back to BDF2 with a warning.
LU, QR and CG are preserved. Other v2 solver names load as Cholesky.
The old linear tolerance and iteration count are discarded. Saving writes
version 3.

## Optional custom material

Set the domain or any shape's material to `"custom"` to reference the
shared top-level `custom_material` object. The object is required when
referenced and may also be saved before assignment.

```json
{
  "custom_material": {
    "name": "Brass",
    "conductivity": 110,
    "density": 8500,
    "specific_heat": 380
  }
}
```

The trimmed name must contain 1–24 characters without control characters.
Steel, copper, aluminum, void and custom are reserved, ignoring case.
Conductivity (W/(m·K)), density (kg/m³) and specific heat (J/(kg·K)) must
each be between 0.000001 and 1000000 inclusive. The solver multiplies
density by specific heat to obtain volumetric heat capacity in J/(m³·K).

## Numeric limits

| Field | Accepted range |
|---|---|
| `dt` | 0–10⁸ s |
| `end` | 0–10¹⁰ s |
| `steady_rate` | 0–100 K/s |
| `layers` | 1–1,000 |
| `inner_radius` | 0–100,000 mm |
| `spacing_mm`, `depth_mm` | 0.01–10,000 mm (zero depth selects the legacy convention) |
