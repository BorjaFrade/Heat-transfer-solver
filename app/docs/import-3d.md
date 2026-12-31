# Import a solid

## Prepare the surface

- **Blender**. Apply object scale and rotation, check the dimensions in
  the Item panel, recalculate normals outside and use Select Non-Manifold
  to find holes. Export the selected objects as STL or Wavefront OBJ.
  Apply modifiers and triangulate complex faces before export. Choose
  Z up for Blender's native axes. Check the exporter scale and axis
  conversion. A Blender unit may represent one metre.
- **CAD**. Export a closed triangular surface in model coordinates.
  Use a chord deviation well below the intended cell size. Choose OBJ
  with named objects for parts in contact. Each object should be a
  closed shell with matching interfaces. STL has no reliable part IDs.
  STEP is deferred for [these reasons](decisions/geometry.md).
- Avoid coincident duplicate surfaces, self intersections and unintentional
  internal faces. Group records split OBJ zones. Visual materials and
  textures have no thermal effect. Welding merges nearby vertices.
  Choose a distance smaller than your smallest real gap.

## Check the scale and grid

1. Use **Open** and select an STL (binary or ASCII) or OBJ. Confirm the
   unit even when the suggestion looks plausible. Compare the dimensions
   in mm with the authoring application. Y up rotates (x,y,z) to (x,−z,y).
2. Set the **uniform cubic cell size**. The domain centres the bounding
   box with at least one empty cell on every side. The preview estimates
   storage at about 560 bytes per domain cell. Additional geometry, JSON,
   solver factors and display buffers can require more. Limits include
   64 MiB input, 500000 triangles and 1000000 cells including voids.
3. **Build preview**. Inspect the reported open and non-manifold edges,
   inconsistent winding, skipped degenerates, shell count and dimensions.
   An invalid edge count blocks meshing unless **Best effort** is checked.
   This option does not repair geometry. A result can have missing walls
   or incorrect interiors. Correct winding before relying on volume.
4. Compare cell volume and projected area with the original mesh. The
   percentage differences include any overlap or internal contact faces.
   Disputed cells are where X, Y and Z parity disagree. The majority
   wins. The last body wins overlaps and three-way ties. Body order follows
   OBJ objects, then decreasing absolute shell volume. Nested shell boxes
   within an object are treated as cavities. Separate nested material
   bodies into different OBJ objects. Check complex concavities with cuts.
5. Inspect thin runs and vanished bodies. Keep at least three cells across
   each wall and refine until heat rates converge. Use **Stop** to cancel
   the current operation. **Use this mesh** opens the thermal controls.

## Assign loads and run

Drag to orbit, right-drag to pan and scroll to zoom. Fit recentres.
X, Y and Z give standard views. Choose Cutaway or 2D section, select an
axis and move the slider. Hiding a body only affects display. The geometry
of new cuts is internal and has no independent boundary condition.

Click an exposed face or choose a body and zone from the lists. Pink
marks the selected zone in material mode. Neighbouring triangles in the
same group join a zone up to the angle threshold (30° by default).
Use the library to assign materials. Set volumetric generation, insulation,
temperature, convection or inward heat in W or W/m². **Apply** before
switching zones. A total in W is distributed over projected area.

Click a section to fill the cell coordinates or enter X, Y and Z in mm.
Add a probe, fixed temperature or point heater. A pin fixes the cell
centre. A heater distributes its watts over neighbouring solid centres.
Choose an end time or steady state. Automatic uses BDF2 and CG. More
options are under Advanced. Temperatures use the existing Inferno scale.
Version 8 requires constant sources. Version 9 supports time tables for
point heat, body generation and zone laws in **Thermal conditions…**.
Body contacts use the projected interface area for the contact term.
A nonzero contact may separate two bodies assigned the same material.
Radiation uses the projected exposed area and assumes unobstructed views
of large surroundings. Check cavities and fins before using this approximation.

**Simulate** draws the temperature of the probes against time, or the
maximum and minimum of the solid when it has no probes. The same button
pauses, resumes and starts again. Drag the vertical line of the chart, or
use the arrow keys, to see an earlier instant. The camera saves a PNG or
JPG of the solid with its chart. The film camera saves an MP4 of the whole
run from the current point of view. You can rotate the solid while it
records. The window keeps up to 256 MiB of fields, about 32 instants for a
million cells. The video interpolates between them. A probe is drawn faint
when it lies behind the visible faces.

**Save** in the solid window preserves the input inside the JSON. Save
before closing that window. The underlying drawing stays open separately.
**Export** has the same [entries](../README.md#exporting-results) as the main
window. **Other formats > VTK** writes the displayed field as hexahedral cells
with body, material and temperature. For a time series run the saved case with
the console and `--vtk`.

## Accuracy limits

The grid has stepped boundaries. Each exposed face projects its area by
the absolute component of the nearest triangle normal along the face axis.
This corrects film and applied heat areas. The half-cell resistance still
uses the full face. Fixed temperature uses the full stepped face and can
remain sensitive to resolution on curves. Positive heat enters the solid,
opposite to the outward boundary flux convention in the design equations.
