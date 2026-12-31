# Numerical model

See [the numerical guide](../../heat-conduction.pdf) for the cell balance
(Section 2), geometry (Sections 3–4), integration (Section 6), linear systems
(Section 7), radiation, variable properties and contacts (Section 8) and the
[three-cell console example](../../examples/three-cell.json) (Section 9).
Section 5 describes the nodal Rust backend.

The retained Cartesian reference solver uses unit depth and nominally square cells. For equal X and Y spacings let d be the actual spacing in metres.
Cell p = x + nx (y + ny z), with z = 0 for plates, inherits the last shape containing
its centre. Each solid cell stores temperature in °C with thermal mass
C = ρc d² per metre of depth.

| Material | k (W/m K) | ρc (J/m³ K) |
|---|---:|---:|
| Steel | 45 | 3750000 |
| Copper | 400 | 3450000 |
| Aluminum | 205 | 2420000 |

## Heat balance

Integrating ρc ∂T/∂t = ∇·(k∇T) gives C dT/dt = Σ G(T_other − T).
For the unit-depth square grid, each internal face joins two half-cell resistances, giving G = 2k₁k₂/(k₁+k₂).
A fixed surface has G = 2k. Adding film resistance 1/(hd) in series gives
G = hd/(1 + hd/(2k)). Insulation and voids conduct no heat. Flux into the
domain is the sum of G(T_boundary − T_cell) on each side in W/m.

Forward Euler evaluates all differences on the old field. The explicit safety cap
is 0.9 min(C/ΣG) over positive sums. This leaves nonnegative weights
summing to one. When all sums vanish the step is 0.01 s and the field
immediately settles. The default UI stops below max |ΔT|/Δt = 0.002 K/s.
Steady analytical tests require 1e-8 K/s. The renderer extrapolates two
layers into holes to smooth the image, without modifying solver values.

## Other geometries

The same x-fastest layout supports bars (unit cross-section unless specified), plates
(unit depth) and blocks (rectangular cells). For each Cartesian half-cell, resistance
is distance divided by conductivity and face area. A block extrudes
the material map along Z and has independent lower and upper faces.

Radial conduction applies when the temperature can only depend on the radius.
The program checks this for every drawing. All contours must be concentric
circles, each surface needs one condition, the flat faces must be insulated and
heat sources must fill whole layers. A drawing on a plate or in a block then
uses cylindrical cells. A sphere uses spherical cells and must meet the same
rules. Any other round plate uses triangles.

The radius is divided into at least 100 cells (10 to 100 with Forward Euler)
that end at the layer interfaces. Results are returned at the nodes of the
triangles, so views and exports do not change. Probes read the radius directly.
Heat rates use exact circles, while triangles with 32 sides per turn lose
0.64 % of the area. For radii a < b,
volume is π(b²−a²) per metre of cylinder or 4π(b³−a³)/3 for a sphere.
Integrate dr/(k A(r)) between centre and face to get ln(b/a)/(2πk)
for the cylinder and (1/a−1/b)/(4πk) for the sphere, using the endpoints
of that half-cell. A face at zero radius has zero flux by symmetry.

## Time integration

The Rust session advances the system M dT/dt + K T = f. The default is
adaptive BDF2. Its first two backward Euler steps take at most half the minimum
free-cell C/D, where D is the sum of conductances. With no active
conductance the initial step is 0.01 s. The third divided difference
estimates local error. Reject an inaccurate trial without advancing the
history. Grow only by doubling, with a ceiling of 2¹⁷ times the initial
step to limit ill-conditioning near equilibrium.

All integrators support automatic steps, and every step meets the accuracy
preset. The first two steps have no history, so they use half the step times
the change in slope, like backward Euler. Forward Euler compares successive
increments and also respects its stability cap. Variable-step BDF3 differentiates
the cubic interpolant on the actual time grid. Its first post-startup
estimate uses the BDF2 indicator, then it uses fourth divided differences
and limits growth to a factor of 1.4 per step.

Fixed-step BDF2 starts with one backward Euler step. BDF3 starts with two
extrapolated levels, each using two half steps and one full backward Euler
step. A shortened final BDF2 step uses the actual step ratio. Fixed-step BDF3 uses
backward Euler for a shortened last step. Each run starts with clean
history.

### Heat sources that vary with time

Rust evaluates each curve ([profile.rs](../../core/src/profile.rs)) at the end of
an implicit step and at the start of an explicit one. A step always ends where
the power jumps or changes slope. After a jump the integrator restarts with its
first step, because its history no longer describes the solution. Automatic
steps cover at most 1/20 of a sine period and 1/5 of a ramp or time constant.
Long tables therefore need at least five steps per sloped row.

The steady-state stop waits until the last change. Sources that repeat never
settle, so these cases need a final time. Direct steady state uses the mean
power of a repeating source and the final power of the others.

Three pulses of 1.5 s over a base load released 256.0000 J of 256 J in an
insulated slab with all four integrators, even when a requested step was longer
than the pulse. The balance of every step closed within 1e-9 W.

The default steady criterion is max |ΔT|/Δt below 0.002 K/s. Adaptive
runs also check max |f − KT|/C at the accepted endpoint. The enabled
final time is reached exactly unless steady state stops the run first.
Check energy using Σ C(γT_new − T*)/Δt for BDF steps. Boundary heat input
is positive into the solid, opposite to the outward flux density in §1.

## Linear systems

The implicit solve uses the increment and the scaled matrix M + (Δt/γ)K.
Sparse Cholesky, LU and QR reuse symbolic analysis across a session and
reuse numerical factors for unchanged Δt/γ. The diagonally preconditioned
CG solver tests the maximum absolute residual divided by cell heat capacity
against 10⁻¹¹ K for the three accuracy presets. A failed CG solve retries
once at half the step. Both clients use the case settings.

Automatic (the default) picks a solver when a run starts. Bars and plates
use Cholesky. Blocks with several layers use CG with automatic time steps,
because each new step needs a new factor. With a fixed step they use
Cholesky up to 50,000 free nodes and CG above. Automatic also uses CG when
the estimated factor exceeds the memory limit. A solver chosen by name is
never replaced. The table compares 20 s runs of the
[block](../../examples/block.json) on a two-core Linux x64 machine, in
seconds of total wall time including meshing.

| Layers | Nodes | Automatic steps, Cholesky / CG | Fixed steps, Cholesky / CG |
|---:|---:|---:|---:|
| 1 | 33,473 | 2.28 / 3.76 | 0.78 / 4.39 |
| 5 | 21,285 | 2.66 / 1.22 | 0.73 / 1.26 |
| 12 | 26,700 | 4.92 / 1.31 | 0.80 / 1.29 |
| 30 | 33,150 | 13.67 / 1.42 | 1.56 / 1.58 |
| 30 | 66,750 | | 4.29 / 3.21 |

With fixed steps and few layers Cholesky stays faster on larger meshes, so
select it by name for long runs of thin blocks. The next table shows one local
Apple Silicon Release run at Δt G/C = 10. Later solves average five steps.
Run `cargo test --release --manifest-path core/Cargo.toml compare_cube_costs -- --nocapture`
to measure on another host.

| Cube | Cholesky first / later (ms) | CG first / later (ms) |
|---|---:|---:|
| 20³ | 21.2 / 0.55 | 4.3 / 3.56 |
| 24³ | 37.8 / 0.93 | 6.6 / 6.12 |
| 30³ | 146.0 / 2.90 | 14.4 / 12.99 |

Consider both first-step latency and repeated solve cost when choosing a solver.
A conservative estimate in [sparse.rs](../../core/src/sparse.rs) rejects
direct solvers above 1 GiB before factorisation (3 GiB for Cholesky in 2D). Actual fill depends on the mesh.
The desktop grid limit is 1,000,000 cells.

## Time accuracy on a 40-cell wall

The test diagonalises the same cell-centred operator to isolate time error
from spatial error. Maximum absolute errors in °C at 2 s follow.

| Steps | Backward Euler | BDF2 | BDF3 |
|---:|---:|---:|---:|
| 20 | 0.662781 | 0.0038023 | 0.0076783 |
| 40 | 0.332944 | 0.0009012 | 0.0009817 |
| 80 | 0.166843 | 0.0002139 | 0.0001243 |

The explicit kernel gives 0.0107024 °C at 1,250 steps. The requested
0.0016 s exceeds the 0.0015625 s safety limit. With substeps the error
is 0.0102127 °C. At 0.5 s the adaptive Low, Normal and High errors are
0.15445, 0.06255 and 0.02441 °C in 33, 53 and 88 accepted steps.
The three-cell test checks BDF energy balance to a relative error below
10⁻⁸. The measured maximum was 2.23 × 10⁻¹⁵ or less.

## Fixed cells

A fixed point prescribes the temperature of one solid cell from time zero.
Its update coefficients vanish, while adjacent cells retain the original
interface conductance. Only free cells constrain the time step. A fixed
cell can supply or absorb energy. The edge input display excludes these
internal exchanges. The physical area of each fixed point is one cell,
so changing the mesh changes the size of the prescribed region.

## Release test measurements

For a 10 mm steel wall held at 100 and 20 °C the exact profile is
100 − 80x/L. The test checks every centre to 1e-6 °C. With 5 mm of
steel and 5 mm of copper in series, q = 80/(0.005/45 + 0.005/400).
The joint temperature reconstructed from either half-cell was within
2e-9 °C and the heat rate within 7e-8 W/m. For h = 2000 and ambient
20 °C, extrapolating across the final half-cell gave 75.38461536 °C
(error 2.1e-8 °C) and 110.76923072 W/m (error 4.9e-8 W/m).

The transient test subtracts the steady profile and expands the initial
difference in sine modes with coefficients −160/(nπ) and decay
exp(−α(nπ/L)²t). At the first time step reaching 0.5 s, the maximum
absolute errors against 100 modes were 0.12598, 0.02089 and 0.00712 °C
for d = 1, 0.5 and 0.25 mm. Times vary slightly with step size.

| Forward Euler regression | A °C | B °C | Largest deviation °C |
|---|---:|---:|---:|
| Hole, 40 s | 76.4434 | 20.7476 | 0.0476 |
| Hole, 90 s | 85.0560 | 27.2075 | 0.0560 |
| Sink, steady at 65.899 s | 87.8712 | 70.7414 | 0.0414 |

Adaptive High on the hole gives 76.4756 / 20.7469 °C at 40 s and
85.0773 / 27.1966 °C at 90 s. The ±0.2 °C regression limit checks compatibility. Separate tests check
conservation in insulated composite solids, flux balance, the maximum
principle, symmetry and isolation across a void.

## Additional checks

SimulationTests compares implicit solvers and checks radial conduction.
The desktop review moves probes after steady state, adds another probe
and checks that saved fields still supply historical samples.

## Nodal triangles in the Rust library

The desktop uses nodal triangles for plates and extruded layers for blocks. The library
uses metres, seconds, °C and W. A plate defaults to 1 m thickness to
preserve the numerical value of historical W/m results. Divide power by
thickness in metres for W/m. A block uses identical meshes in layers of
thickness dz. Node i in layer z has index i + z times the in-plane node count.

The Normal target is the short side divided by 12, growth 0.20 and
32 chords per full turn. Coarse doubles spacing and halves the chord
count. Fine halves spacing and doubles the chord count. Target spacing
is a local scale, not a hard bound on the longest triangle edge. Narrow
opposing segments and point constraints further reduce spacing.
Coordinates within 1e-10 m are merged at insertion and counted.
Validation approximates arcs with chords. Inspect very close tangencies
and the returned minimum angle, especially around sharp corners and
interfaces. The angle target is 20 degrees. The default limits are
1,000,000 nodes and 10 seconds. These are cooperative limits.

Linear shape gradients give the symmetric stiffness in Section 5.
Each triangle contributes one third of its volume to each node.
Fixed temperatures remove both rows and columns. Distinct fixed tags
meeting at a node contribute equally to its temperature and share its
reaction equally. A single prescribed temperature prevails over a flux
or film condition. Applied heat is positive inward. Side and line
fluxes use W/m², region generation uses W/m³ and nodal loads use W.
Plate faces exchange heat over the nodal areas. Block faces include
the half-layer conduction resistance. The linear path has no contact resistance.

Model::step returns watts by port and the time-discrete storage rate.
Prescribed-node power comes from the full row residual. Forward Euler
uses the previous field. BDF storage uses the accepted history weights.
Extrapolated startup combines the two half-step loads minus the full-step
load. Model::explicit_limit is 0.9 times the smallest free-node C/D.
Prefer BDF2 when local refinement makes that global step too small.

### Release checks for the triangular solver

The static tests solve the reduced equations directly. The transient
tests advance the normal Rust session. The examples below reconstruct
the reference geometry in Rust. Additional .NET tests reopen the original
hole cases, check the v4 sink and run all three new examples via P/Invoke.

| Quantity | Normal | Fine |
|---|---:|---:|
| Eccentric circles, W | 12330.74 | 12283.82 |
| Convective annulus, W | 494.282 | 494.843 |
| Insulated hole peak, W/m² | 72858.69 | 72093.65 |
| Insulated hole nodes | 1294 | 3362 |
| Heat sink base, W | 27153.47 | 27126.56 |
| Heat sink A / B, °C | 78.993 / 37.499 | 79.012 / 37.486 |
| Disk maximum absolute error at 4 mm, °C | 0.04533 | 0.02282 |
| Hole A / B at 40 s, °C | 76.723 / 20.833 | 76.770 / 20.811 |
| Hole A / B at 90 s, °C | 85.123 / 27.520 | 85.181 / 27.457 |

For the uniformly heated wall, peak temperature errors were 0.018079,
0.004521 and 0.001130 °C from Coarse through Fine. The rotated linear
field and total heat rate had relative errors below 5e-15. The largest
relative energy imbalance in the mixed-load test was 2.93e-12 across
four integrators, fixed and automatic steps, and four solver settings.
These measurements do not guarantee a discrete maximum principle for
arbitrary constrained triangles or discontinuous material coefficients.

## Desktop validation through the planar ABI

Run the Validation tests with detailed console logging. For an 80 mm
square and cube with one hot side, relative centre errors on Coarse,
Normal and Fine were 0.08459%, 0.02520%, 0.00658% and 1.336%, 0.379%,
0.101% respectively. Effective orders over two nominal halvings were
1.842 and 1.863 (7, 13 and 25 layers for the cube). The maximum difference
from the 28 rounded ISO 10211 case 1 temperatures was 0.005953 °C on Fine.
At 32 s, centre and off-axis errors against the product of sine series
were 0.000084 and 0.001597 °C in 2D and 0.001503 and 0.000125 °C in 3D.
Uniform generation across 9 and 19 layers gave spatial order 2.000.
Uniform film cooling with 64 and 128 steps gave temporal orders 0.9953,
2.0074 and 2.9836 for backward Euler, BDF2 and BDF3.

Check mesh compares three presets, doubling layer count with refinement
and halving 1D spacing. For successive differences a and b it estimates
fine error as |b²/(a−b)| for monotone contraction, otherwise the larger
absolute change. The estimate includes time and sampling effects.
For eccentric circles with 10 s backward Euler steps and a 1e-10 K/s
stop, inward power was 12494.64, 12330.38 and 12283.21 W. The estimate
of 19.00 W underestimates the actual 38.24 W error against 12244.97 W.

## Direct steady state

The dedicated session removes mass terms and solves K T = f at time zero.
Every connected component needs a prescribed node or surface, or a film.
The error identifies a node in the offending region (one-based).
For chip, bracket and heater the maximum differences from backward Euler
at 1e-10 K/s were 1.0804e-8, 1.5324e-8 and 3.9543e-9 °C.
Net inward power divided by the sum of absolute rates was below 9e-14.

## Export verification

The three converted example field CSV files matched the desktop adapter
byte for byte on macOS. PyVista 0.49.3 read all three arrays in the
plate and block PVD collections (40 times each). The block had 2970
points and 4752 wedges, volume 0.000192 m³ and minimum scaled Jacobian
0.64051. The steady block VTU also opened independently.

For depth-limited regions, each layer classifies the shared triangles
at its centre. Voids contribute no capacity or coupling. A vertical
connection uses the two half-layer resistances in series over each
shared third-triangle area. Horizontal steps against void are insulated.
A variable-section VTU splits layers at their centres to keep vertical
material transitions and blind holes at the correct depth.

## Imported solids

The [solid workflow](import-3d.md) uses the cell engine. A BVH accelerates
three orthogonal sweeps and nearest-triangle queries. Half-open projected
edges avoid duplicate intersections. Rust counts cell indices with x
fastest. A surface uses the full half-cell resistance and projected film
area. Zone rates, internal generation, fixed reactions and storage are
reported separately. Automatic uses CG.

Generated validation cases on macOS arm64 gave the following results.

| Case | Result |
|---|---|
| Steel ring, 1.1 / 0.55 / 0.275 mm | Errors +25.47 / +25.54 / +26.38% before projection and −0.255 / +0.072 / −0.071% after projection |
| 40-cell sphere | Volume ratio 1.00124, raw area ratio 1.50879, projected area ratio 1.00241 |
| Hollow sphere, 10 and 20 mm, films 20 and 10 W/(m² K) | 1.342535 W against 1.338430 W |
| 40 mm cylinder rotated 30° twice, 0.625 mm | Area −0.877%, volume −0.396% relative to aligned |
| 20 mm cube versus triangular block, 20 layers | Maximum centreline difference 2.55e−9 °C |
| Two 10 mm layers, steel and copper | 161.797752809 W, net −5.51e−11 W |

At 0.65 mm the cylinder comparison gave −1.58% area and −1.41% volume.
The aligned height spans 61.54 cells. Rounding the caps affects the
reference itself. The 64-cell regression uses an integral aligned height
with the same 1% criterion. Projection does not correct lost volume.

## Time-dependent boundaries and nonlinear materials

The v9 path uses the Rust mesh and source weights, shared sparse solvers and
a separate time history. Older cases keep their original matrix and time
integrator. Positive heat enters the solid, opposite to outward boundary
flux in the design equations. Piecewise linear time tables hold their end
values or repeat. Euler samples the start for explicit integration and the
end for implicit integration. At a jump the arriving implicit step uses
the left limit. The next step uses the new law, clears BDF history and
starts at one quarter of the preceding step. The changing film enters the
boundary diagonal. Automatic chooses CG for a tabulated film. On a local
20-cell, 2,000-step ramp CG took 1.30 ms and repeated Cholesky took 5.01 ms.

For each nodal volume share V, the storage law is
`H(T) = V ρ ∫ c(u) du`. Linear segments integrate by trapezoids and both
tails use the nearest endpoint. The arbitrary integration constant cancels.
BDF weights a are derivatives of the Lagrange basis at the new time, using
the actual accepted time levels. The stored rate is
`Σ a_j [H(T_j) − H(T_old)]`. The two BDF3 startup levels extrapolate one
Euler step and two half steps in enthalpy, with the same weights on rates.
Automatic stepping compares each increment with the previous one, adjusted
for step ratio, and repeats the step when half the difference exceeds the
accuracy preset. The first step compares with the initial rate. Forward
Euler also bounds the step by 0.9 times the smallest free-node capacity divided by its diagonal.

At each iteration the solver forms the inward thermal rate minus the
stored rate and solves for a correction with diagonal storage derivative
`a_0 V ρ c(T)`. Conductivity uses Picard iteration. The stopping criterion
is the maximum absolute correction in °C, default 1e-9. A correction that
fails to shrink by 10% is damped by one half. The default limit is 80
iterations. A transient failure allows eight halvings before an error.
Steady solutions omit storage and sample variable laws at the selected
instant. Semi-implicit Euler freezes k, c and the radiation film at the old
temperature. Its balance still reports the actual enthalpy rate, so ΔQ
shows the resulting energy error. Temperature outside a material table
raises a range warning.

Each triangle uses the mean nodal temperature. Its off-diagonal stiffness is
`e (kx b_i b_j + ky c_i c_j)/(4 A)` in domain axes. With both directional
values and a table, each axis is scaled by k(T) divided by nominal k.
The two sides of a contact have distinct nodes, coupled by
`length × thickness / (2 Rc)` for each edge endpoint. Perfect-contact
copies in other layers share an unknown. Cells use
`G = A / (d1/k1 + Rc/f + d2/k2)` with properties evaluated at their own
temperatures and projected area ratio f on imported interfaces. Radial
half-shell resistances use the exact integrals in Sections 3–4.

### Surface radiation

For a small grey surface facing a large isothermal environment the net
inward radiative flux is `ε σ (T_env⁴ − T_s⁴)` in kelvin, with
σ = 5.670374419e-8 W/(m² K⁴). A nodal side uses the node temperature.
A cell solves `T_s − T_cell = R_half Q_in(T_s)` by bisection. The total
includes prescribed inward heat, convection and radiation over the projected
area. Implicit iteration uses the radiation tangent 4 ε σ T_s³. Semi-implicit
Euler uses ε σ (T_s² + T_env²)(T_s + T_env). There are no view factors,
mutual irradiation or reflections. Enclosed holes, opposing fins and
obstructed surfaces can lose far less heat than this model predicts.

### Validation on the development machine

| Check | Measured result |
| --- | --- |
| 20 kJ/(m² K), ε 0.9, 1000 K to 300 K for 600 s | Exact 569.677025503 K |
| 20 steps, explicit / semi-implicit / implicit Euler | −9.00995 / −1.60318 / +8.34449 K |
| Orders from 80 and 160 steps, same sequence | 1.007 / 1.007 / 0.993 |
| 2,000 steps, explicit / semi-implicit / implicit Euler | −0.0865 / −0.0154 / +0.0864 K |
| 200,000 steps, same sequence | −0.00086 / −0.00015 / +0.00087 K |
| 2,000 steps, BDF2 / BDF3 | 3.0e-5 / 6.6e-6 K |
| Automatic BDF2, normal (81 steps) / high accuracy (178 steps) | −0.066 / −0.014 K |
| Wall at 1000 °C with radiation, convection, k(T) and c(T), 15 / 45 / 135 cells and 1 s steps, against [Chebyshev collocation](validation/hot_slab.py) | 0.091 / 0.010 / 0.0012 K |
| BDF2 / BDF3 orders from 160 and 320 steps | 1.943 / 2.905 |
| One-cell wall, h = 0 and 80 W/(m² K), against independent bisection | ≤ 1.14e-13 K |
| Kirchhoff wall, 20 and 40 cells | 0.06318 and 0.016641 K maximum errors, 15000 W/m² |
| Isolated c(T) case, 1 and 0.01 s steps | ≤ 1.71e-13 K |
| Two-material contact, bar / triangles | Relative flux errors 2.34e-15 / 1.07e-13 |
| Directional plate, X / Y / interchanged | 25 / 5 / 25 W |
| Periodic bar | Relative amplitude error 0.675%, phase error 0.00488 rad |
| Combined thermal effects | Peak absolute balance residual 1.76e-9 W |

With more steps the lumped case settles 5.8e-6 K from the exact value. That
rest is the temperature drop of the half cell, not a time error.

The Release heater test
created a solver and ran 100 fixed 0.01 s steps with early stopping disabled.
Twelve alternating process pairs, each with three warmup groups and ten
measured groups of four runs, gave median times of 2.857 ms before and
2.854 ms after. These timings describe one workload and host.
