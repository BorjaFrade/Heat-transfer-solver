# HeatEditor JSON v1

See [hole.json](../../examples/hole.json) for a complete UTF-8 file.
Coordinates are millimetres from the upper left, positive right and down.
Arrays of two numbers use x then y. All listed fields are required for
their respective variants. Extra fields are ignored and dropped on save.

- version must be 1.
- domain.size_mm contains width and height in [1, 10000]. domain.cell_mm
  is in [0.01, min(width,height)] and must divide both dimensions within
  1e-8 cells. The mesh is limited to 250000 cells.
- domain.material is steel, copper or aluminum. initial_temperature and
  every imposed or ambient temperature are in [−200, 2000] °C.
- shapes is an array of up to 256 layers from bottom to top. Each has
  material (including void) and type. A rect has origin inside the plate
  and size of at least 1 mm and at most the domain size on each axis.
  A circle has center in the closed domain and radius from 1 mm to
  the smaller domain dimension. Geometry is clipped at the plate.
- boundaries has left, right, top and bottom objects. Each type is
  insulated, temperature (value in °C) or convection (ambient in °C
  and h in [1, 100000] W/(m² K)).
- probes.A and probes.B are points in the closed domain. The cell index
  uses floor(coordinate / cell_mm), clamped at the final face. A probe
  in a void has no reading.

Files describe input data only. Reopening starts at the initial temperature.
The older Rust CLI uses a different schema.
