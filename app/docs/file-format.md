# HeatSim JSON v2

See [hole.json](../../examples/hole.json) for a legacy v1 file.
Coordinates are millimetres from the upper left, positive right and down.
Version 1 files load with default plate settings and probes A and B.
Saving writes version 2. Block positions include a third coordinate Z in mm.

- version must be 2. settings accepts geometry (Bar, Plate, Block, Cylinder,
  Sphere), scheme (Explicit, Implicit, CrankNicolson), method (CG,
  GaussSeidel, LU, QR), dt and final_time in seconds, steady_tolerance
  in K/s, tolerance in K, iterations, layers, inner_radius in mm and grid
  (boolean). Unknown settings are rejected.
- domain.size_mm contains width and height in [1, 10000]. domain.cell_mm
  is in [0.01, min(width,height)] and must divide the active in-plane dimensions within
  1e-8 cells. The mesh is limited to 250000 cells.
- domain.material is steel, copper, aluminum or custom. initial_temperature and
  every imposed or ambient temperature are in [−200, 2000] °C.
- shapes is an array of up to 256 layers from bottom to top. Each has
  material (including void) and type. A rect has origin inside the plate
  and size of at least 1 mm and at most the domain size on each axis.
  A circle has center in the closed domain and radius from 1 mm to
  the smaller domain dimension. Geometry is clipped at the plate.
- boundaries has left, right, top, bottom, front and back objects. Each type is
  insulated, temperature (value in °C) or convection (ambient in °C
  and h in [1, 100000] W/(m² K)).
- probes is an array of up to 12 entries such as
  `{"name":"A","color":"#B02A5F","position":[10,20]}`.
  Names must be unique and contain 1–12 characters. The cell index
  uses floor(coordinate / cell_mm), clamped at the final face. A probe
  in a void has no reading.
- Optional `fixed_points` is an array of objects such as
  `{"position":[48.5,18.5],"temperature":100}`. Coordinates are in mm,
  using the same index rule as probes. Temperature is in [−200, 2000] °C.
  Positions snap to the cell centre. Each cell accepts at most one point.
  Points covered by voids remain in the file but are inactive.

Files describe input data only. Reopening starts at the initial temperature.
The [console case format](../../README.md#console-case-format-and-limits) uses metres and a different schema.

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

## Settings and migration

The desktop loads version 1 examples with four boundaries, insulated front
and back faces and an object containing probes A and B. Saving upgrades
the case to version 2. Include all six boundary objects in version 2, even
for inactive directions. For a block, a two-coordinate position loads at
Z = 0. Saving writes three coordinates. A radial position measures X from
the inner surface, so its physical radius is `inner_radius + X`.

The following object shows the defaults inside the required `settings`
field. Omitted members use their defaults.

```json
{
  "geometry": "Plate",
  "scheme": "Explicit",
  "method": "CG",
  "dt": 0,
  "final_time": 0,
  "steady_tolerance": 0.002,
  "tolerance": 1e-9,
  "iterations": 1000,
  "layers": 5,
  "inner_radius": 0,
  "grid": false
}
```

A zero `dt` selects the automatic step. Set `steady_tolerance` to zero and
`final_time` to a positive number to run to a fixed time. Both stopping
conditions cannot be disabled together. The linear method applies only
to implicit schemes. See [numerical limits](numerics.md) for matrix sizes.

| Field | Accepted range |
|---|---|
| `dt` | 0–10⁸ s |
| `final_time` | 0–10¹⁰ s |
| `steady_tolerance` | 0–100 K/s |
| `tolerance` | 10⁻¹⁴–0.01 K |
| `iterations` | 1–10,000 |
| `layers` | 1–1,000 |
| `inner_radius` | 0–100,000 mm |
