# Import a drawing

1. In AutoCAD work at full size in model space. Set UCS to World and use
   PLAN with World. Project tilted geometry onto XY on a copy. Set
   INSUNITS to the drawing unit. Use one closed exterior and put holes,
   inserts and material islands on separate layers. Keep each loop on
   one layer. Use OVERKILL to remove overlaps and PEDIT / JOIN to repair
   gaps. Save a DXF. For experimental DWG, export to DXF if anything is missing.
2. Choose Plate or Block before **Open**. A block keeps the selected depth
   and layer count. Select the drawing. For missing units enter mm per
   drawing unit (1 for mm, 25.4 for inches, 1000 for metres). Check the
   overall dimensions in mm after scaling. The origin moves to the upper
   left and Y changes sign so the part stays upright.
3. Layers that are off or frozen in the drawing start disabled. Disable
   construction layers too. By nesting alternates solid, hole and solid.
   Override the material or choose void per layer. Assign insulation,
   fixed temperature or convection to its edges. Positive applied heat
   in HeatSim enters the part. Text, dimensions, hatches and other unused
   entities are reported by type. Check reader warnings too.
4. Red endpoints indicate an open chain. Check the reported gap before
   adjusting the 0.01 mm join distance. If the open lines are centre marks or
   other annotations on the same layer as the part, select **Leave out open
   lines**. They turn orange. An open contour around the whole part still
   blocks the import. Repair crossings, branches and
   partial overlaps in CAD. Orange marks show the proposed removal of
   small loops and short chamfers or rounds between two straight edges.
   Use zero to disable cleanup. Check narrow ligaments before accepting.
5. Choose mesh detail and inspect the node count. Import replaces the
   current drawing and loads in one undo step. Edit sides, add loads and
   simulate as usual. Save the JSON to keep a self-contained editable case.

## Geometry limits

LINE, LWPOLYLINE, 2D POLYLINE, ARC, CIRCLE, ELLIPSE, SPLINE and nested
INSERT are supported. Reflected XY entities are supported. Circular arcs
and bulges stay analytic unless a transform changes their shape.
Ellipses, transformed circles and positive-weight spline spans use grouped
segments. Automatic chord error is one tenth of the nominal mesh target, or
less on small curves so that they follow their shape as closely as a circle does.
Keep the join distance smaller than the shortest segment. Tight curves,
near tangencies and intersections deserve visual inspection because
validation and display sample arcs. A mixed-layer chain takes its material
from the first traversed edge and keeps individual edge conditions.
A contour that crosses the outline is clipped by it, so a circle on an edge
makes a notch. Overlapping holes merge. Both cases show a warning.
Only one outer part is supported, 1–10000 mm per dimension, up to 10000
sides per loop. External references should be bound before export.

Block regions normally span the full depth. Set start and end in mm
from the front. A layer belongs to a region if its centre falls in
[start, end). Align range limits with layer boundaries, especially for
blind holes. Internal horizontal steps are insulated. Check the slices.
