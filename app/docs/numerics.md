# Numerical model

The domain has unit depth and square cells of side d = cell_mm / 1000 m.
Cell p = x + nx (y + ny z), with z = 0, inherits the last shape containing
its centre. Each solid cell stores temperature in °C with thermal mass
C = ρc d² per metre of depth.

| Material | k (W/m K) | ρc (J/m³ K) |
|---|---:|---:|
| Steel | 45 | 3750000 |
| Copper | 400 | 3450000 |
| Aluminum | 205 | 2420000 |

## Heat balance

Integrating ρc ∂T/∂t = ∇·(k∇T) gives C dT/dt = Σ G(T_other − T).
Each internal face joins two half-cell resistances, giving G = 2k₁k₂/(k₁+k₂).
A fixed surface has G = 2k. Adding film resistance 1/(hd) in series gives
G = hd/(1 + hd/(2k)). Insulation and voids conduct no heat. Flux into the
domain is the sum of G(T_boundary − T_cell) on each side in W/m.

Forward Euler evaluates all differences on the old field. The global step
is 0.9 min(C/ΣG) over positive sums. This leaves nonnegative weights
summing to one. When all sums vanish the step is 0.01 s and the field
immediately settles. The UI stops below max |ΔT|/Δt = 0.002 K/s.
Steady analytical tests require 1e-8 K/s. The renderer extrapolates two
layers into holes to smooth the image, without modifying solver values.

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

## Desktop run

On the development Mac, a Release run of the default case with the live
chart and contours advanced 90.239 simulated seconds in 5.142 wall-clock
seconds (17.55×). The sink and bridge advanced just over 10 simulated
seconds each in about 0.59 seconds. This measures throughput on one machine,
not a guaranteed frame rate.
