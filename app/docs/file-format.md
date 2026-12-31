# HeatSim desktop and console JSON v4–v9

Desktop cases store the problem definition in millimetres, seconds and °C.
A reopened case starts at time zero. The [console](../../README.md#run-a-desktop-case-from-the-console) uses the same files.

Version 5 extends v4 with required top-level `bar_area_mm2`, a positive
cross section in mm². The bar uses it to convert fluxes to watts. Other
geometries ignore the retained value. Earlier files retain the unit
section (1 m²) and save as v4 unless a section is specified. The converted
bar and three-cell examples both specify 100 mm².

## Complete example

Save this example as a JSON file and open it with HeatSim. The bar is
100 mm long, with an insulated right end and a heated left end. The
second dimension specifies the drawing height. In 1D the solver samples
the centreline. The solver stops after 60 seconds.

```json
{
  "version": 4,
  "drawing": {
    "outline":null,"thickness_mm":1000,"snap_mm":1,"per_metre":false,
    "refinement":{"growth":0.2,"segments":32,"across":3,"edge":null,"hole":null},
    "sources":[]
  },
  "settings": {
    "geometry": {"type":"Bar","inner_radius":0,"depth_mm":0,"layers":1},
    "mesh": {"level":"Custom","spacing_mm":1},
    "time": {
      "mode":"Automatic","accuracy":"Normal","dt":0,
      "integrator":"BDF2","linear_solver":"Automatic","end":60,"steady_rate":0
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

- `geometry.type` accepts Bar, Plate, Block or Sphere. A cylinder or tube is a
  Plate with a circular `outline`. A Sphere stores its section through the
  centre in the same way, with concentric circles for the hole and the layers.
  Older files describe Cylinder and Sphere as a strip that starts at
  `inner_radius` (mm) and has no outline. They open as round parts. A strip with
  fixed points or gaps has no round equivalent and stays as it was. Blocks use `layers` equal
  intervals across `depth_mm`. Zero depth restores the legacy convention
  of depth equal to layers times spacing.
- `mesh.level` accepts Coarse, Normal, Fine or Custom. `spacing_mm` is
  the requested size for Custom. The 1D engine rounds its count and fits
  the spacing to the length. The planar engine grades a triangular mesh.
  The desktop limit is 1,000,000 nodes across all layers.
- `time.mode` is Automatic with `dt` zero, or Fixed with a
  positive `dt`. Both modes accept Explicit, Implicit, BDF2 and BDF3.
  `accuracy` accepts Low, Normal or High. `linear_solver` accepts
  Automatic (default), Cholesky, CG, LU or QR. Explicit steps skip the linear solve.
- `end` and `steady_rate` each use zero to disable the condition. Enable
  at least one. With both enabled the first reached stops the run.
- `view.grid` toggles the canvas grid. Playback speed stays in the local
  application preferences.

## Drawing and boundaries

Coordinates start at the upper left and increase rightward and downward.
A block measures Z in mm from the lower face (`front`, Z = 0) to the upper face
(`back`, Z = thickness). The JSON keys remain unchanged for compatibility.
A pair without Z loads at Z = 0.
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
  `{"position":[48.5,18.5],"temperature":100}`. Legacy and one-dimensional points snap to cell centres.
  Planar v4 points keep their coordinates. Only one point per cell is allowed. Points in voids are inactive.

### Geometry and loads in version 4

The required `drawing` object records `thickness_mm`, `snap_mm`,
`per_metre`, `outline`, `refinement` and `sources`. Mesh coordinates,
connectivity, solver state and probe histories are recomputed on opening.
A null outline uses the domain rectangle and its four named edges.
The default rectangle orders its sides top, right, bottom, left. A circle
has one side starting at the rightmost point. Positive angles turn
clockwise on the screen.

Custom shapes have a `contour` object. An outline uses the same structure.
The shape stores its origin `x,y`, size `w,h` (radius in `w` for circles),
material, optional `spacing`, optional `fixed_temperature` and `path`.
Each path side has a local integer `id`, a relative `start` position,
a signed `sweep` in degrees, optional spacing and ordered `parts`.
The next start closes the previous side, including the final side.
A part starts at a fraction in [0,1), starting with zero. Its condition
contains `type`, `value`, `h`, `heat` and `total`. Total heat in W is
divided by the exposed area. Otherwise heat is a flux in W/m².
See [bracket.json](../../examples/bracket.json) for a complete contour.

Refinement stores `growth`, `segments` per turn, elements `across`
narrow gaps, and optional `edge` and `hole` sizes in mm. Preset levels
supply their own values. A source specifies signed `power` and `total`.
Region −1 means the entire solid and nonnegative indices refer to
the shape list. A null region with position `a` gives a point. Adding
`b` gives a line. Source positions have x, y and z fields. The block
interval runs from `from` to `to` in mm, defaulting to full depth.
Density units are W/m³ for zones and W/m² for lines. Point loads use W.

### Heat sources that vary with time

A source may include a `variation` object. Without it the power is constant.
All powers use the units of the source and all times are in seconds.

| `type` | Fields | Power |
|---|---|---|
| `Table` | `points`, `repeat` | Straight lines between `[time, power]` rows |
| `Pulses` | `low`, `period`, `on`, `start` | `power` during the first `on` seconds of each period, `low` otherwise |
| `Sine` | `low`, `period`, `start` | From `low` to `power` and back in each period |
| `Decay` | `low`, `period`, `start` | `power` until `start`, then exponential towards `low` with time constant `period` |

```json
"sources": [
  {"power":35,"total":true,"region":2,"variation":{"type":"Pulses","low":5,"period":240,"on":120}},
  {"power":595,"total":true,"region":0,"variation":{"type":"Table","points":[[0,0],[60,595],[240,595],[240,35.5]]}}
]
```

Two rows with the same time make a jump. The first and last powers are held
outside the table, or the table starts again with `"repeat": true`. A table
ignores `power`. Omitted fields are zero. Tables accept up to 10,000 rows.
Files without variations keep the previous format. Earlier versions of
HeatSim reject files that contain one.

## Migration

Version 1 files such as [hole.json](../../examples/hole.json) restore the
plate, four boundaries and probes A and B. The two missing faces are
insulated. Version 2 [fixtures](../tests/HeatEditor.Core.Tests/Fixtures)
use the layout from `9509211` and include unknown names to test migration.

Both versions preserve `cell_mm` as Custom spacing. A zero or absent
step uses automatic BDF2. Positive steps keep the previous explicit or
implicit scheme. Unknown schemes fall back to BDF2 with a warning.
LU, QR and CG are preserved. Other v2 solver names load as Automatic.
The old linear tolerance and iteration count are discarded. Version 3 keeps its grouped settings.
Versions 1–3 inherit the four outer boundaries and insulated holes,
use 1000 mm plate thickness and start with no heat sources. Saving writes
version 4. The archived [sink](../tests/HeatEditor.Core.Tests/Fixtures/sink.json)
retains the original insulated cutouts.

## Legacy custom material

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

## Depth and grouped curves

Version 6 adds optional contour fields `from_z` and `to_z` in mm and a
side field `group` for segments selected together within a loop. Omitted
limits give full depth. Older sides remain independent. Cases without
these extensions can still use v4 or v5. See [CAD import](import-dxf.md).

## Material copies in version 7

The desktop writes v7 for conventional cases on save, including autosave. The core also supports
round-tripping legacy definitions in the earlier compact formats until
they are upgraded. Loading v1–6 retains the historical constants, bar
section and optional custom data. New cases embed a `materials` object
keyed by `steel`, `copper`, `aluminum`, `custom` (when used) and consecutive
case-local `slot5`, `slot6`, … keys for additional entries. The domain
and shapes reference these keys. Void needs no properties. Extra case
entries remain available for reuse even after their last region changes.
The three historical definitions are fixed and validated, as is the
copy of a legacy custom definition against `custom_material`.

Each value has the same format as a [library entry](materials.md).
The file also supports v6 depth limits and groups, and optional
`bar_area_mm2`. No material lookup needs an external file.

## Embedded solids in version 8

A v8 case identifies a uniform Block with a required top-level `solid`
record. Its `gzip` is the original STL or OBJ compressed and Base64
encoded. `sha256` hashes the original bytes. `transform` stores the OBJ
flag, mm per unit, Y-up rotation, weld distance in mm, zone angle in
degrees and best-effort choice. Reopening verifies the digest, rebuilds
the grid and checks dimensions, body and zone counts. The source path
is never used. Storage scales with input size. Reopening takes meshing
time and depends on the deterministic geometry algorithm.

Body material keys, W/m³ and boundary laws are indexed by `bodies`,
`watts_per_m3` and `boundaries`. Cell centres, point loads and probes
use domain coordinates in mm, including the empty margin. Position A
identifies a point source in watts. Cases through v7 retain their own
geometry and require no solid record.

## Thermal physics in version 9

Versions 1–8 follow their existing migrations and retain their linear solver.
Adding thermal physics writes version 9 with the material snapshot, optional
embedded solid and a top-level `physics` object. Removing all overrides in the
editor returns to the previous compatible format. All indices below start at zero.

- `boundaries` is an array of objects with required `index`. Bars use left,
  right. Drawings enumerate outline parts then shape parts in contour order,
  followed by front and back. Solids use zone order. The editor renumbers
  them when parts change. Do the same if you edit the file by hand.
- `temperature` overrides a prescribed or ambient temperature. `film` overrides
  h. `flux` uses the underlying boundary's W or W/m² convention. Each takes
  a Table variation as in [the cycle](../../examples/thermal-cycle.json).
  `emissivity` is in [0,1], `environment` is a constant in °C and
  `surroundings` optionally supplies its time table.
- `generation` and `fixed` map body or fixed-point indices to time tables
  in W/m³ and °C. Point loads use the source's variation. `instant` selects
  seconds for steady solution. Existing legacy periodic source files retain
  their time-mean equilibrium unless a snapshot time is selected.
- `contacts` contains unordered pairs such as
  `{"a":0,"b":1,"resistance":0.002}` in m² K/W. Indices refer to body
  numbers on imported solids and material slots elsewhere.
- `axes` maps material slots to three positive numbers [kx,ky,kz] in W/(m K).
  Rotated tensors and anisotropic radial models are unsupported.
  Slots 0, 1, 2 and 4 are steel, copper, aluminum and custom. Extra slots
  start at 5. Slot 3 denotes void.
- `properties` maps material slots to optional `k` and `c` arrays of
  [temperature in °C, positive property value] rows in strictly increasing
  temperature order. Units are W/(m K) and J/(kg K). Density stays fixed.
- `tolerance` defaults to 1e-9 °C and `iteration_limit` to 80.
  `settings.time.integrator` additionally accepts `SemiImplicit` for nonlinear cases.
