# Numerical model

See [the numerical guide](../../heat-conduction.tex) for the cell balance
(Section 2), geometry (Sections 3–4), integration (Section 6), linear systems
(Section 7) and the [three-cell console example](../../examples/three-cell.json)
(Section 8). Section 5 discusses proposed mesh extensions.

The default plate has unit depth and square cells of side d = cell_mm / 1000 m.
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

Forward Euler evaluates all differences on the old field. The automatic step
is 0.9 min(C/ΣG) over positive sums. This leaves nonnegative weights
summing to one. When all sums vanish the step is 0.01 s and the field
immediately settles. The default UI stops below max |ΔT|/Δt = 0.002 K/s.
Steady analytical tests require 1e-8 K/s. The renderer extrapolates two
layers into holes to smooth the image, without modifying solver values.

## Other geometries

The same x-fastest layout supports bars (unit cross-section), plates
(unit depth) and blocks (cubic cells). For each Cartesian half-cell, resistance
is distance divided by conductivity and face area. A block extrudes
the material map along Z and has independent front and back faces.

Cylinder and sphere modes solve radial conduction only. For radii a < b,
volume is π(b²−a²) per metre of cylinder or 4π(b³−a³)/3 for a sphere.
Integrate dr/(k A(r)) between centre and face to get ln(b/a)/(2πk)
for the cylinder and (1/a−1/b)/(4πk) for the sphere, using the endpoints
of that half-cell. A face at zero radius has zero flux by symmetry.

## Time integration

With diagonal heat capacity M, conductance matrix K and boundary load f,
solve (M + θ Δt K) ΔT = Δt (f − K T) and add ΔT to the old field.
The desktop defaults to forward Euler with θ = 0. Backward Euler uses θ = 1 and Crank–Nicolson uses θ = 1/2.
A positive explicit step is capped at the automatic step. Implicit
schemes accept larger steps, which can reduce transient accuracy.
The last step is shortened to land on the requested final time.

Gauss–Seidel and diagonally preconditioned conjugate gradient check
the absolute residual per unit thermal mass against the tolerance in K.
Dense Householder QR accepts at most 400 cells. For N cells and half
bandwidth b, banded LU requires N(2b+1) ≤ 6 million and Nb² ≤ 200 million.
Direct factors can be reused while the time step stays constant.
The desktop grid limit is 250,000 cells.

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
1.8e-9 °C and the heat rate within 7e-8 W/m. For h = 2000 and ambient
20 °C, extrapolating across the final half-cell gave 75.38461536 °C
(error 1.5e-8 °C) and 110.76923072 W/m (error 4.9e-8 W/m).

The transient test subtracts the steady profile and expands the initial
difference in sine modes with coefficients −160/(nπ) and decay
exp(−α(nπ/L)²t). At the first time step reaching 0.5 s, the maximum
absolute errors against 100 modes were 0.12598, 0.02089 and 0.00712 °C
for d = 1, 0.5 and 0.25 mm. Times vary slightly with step size.

| Prototype regression | A °C | B °C | Largest deviation °C |
|---|---:|---:|---:|
| Hole, 40 s | 76.4434 | 20.7476 | 0.0476 |
| Hole, 90 s | 85.0560 | 27.2075 | 0.0560 |
| Sink, steady at 65.899 s | 87.8712 | 70.7414 | 0.0414 |

The ±0.2 °C regression limit checks compatibility. Separate tests check
conservation in insulated composite solids, flux balance, the maximum
principle, symmetry and isolation across a void.

## Additional checks

SimulationTests compares implicit solvers and checks radial conduction.
The desktop review moves probes after steady state, adds another probe
and checks that saved fields still supply historical samples.
