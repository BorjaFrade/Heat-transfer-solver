# Release measurements

## Direct steady state

SteadyTests.Block on macOS arm64, one end-to-end solve including mesh
and interop. The cube is 40 mm across, with opposite prescribed sides.

| Nodes | Cholesky ms | Diagonal CG ms | Iterations |
|---:|---:|---:|---:|
|50|0.172|0.113|9|
|147|0.250|0.176|35|
|1188|2.278|1.156|42|
|2376|4.249|1.875|56|
|11050|43.334|10.110|103|

No crossover was observed. Use CG for multilayer blocks and Cholesky
otherwise. The diagonal preconditioner reached a relative infinity
residual of 1e-11 within 103 iterations here. Highly anisotropic blocks
may need stronger preconditioning. Timings are indicative single runs.

## Automatic integration at High accuracy

IntegratorTests uses 1 s of simulated time, a 2048-step BDF3 reference
on the same mesh and the maximum absolute nodal error. Total wall time
includes creating the solver. The last case uses a 1 mm target and
diffusivities of 0.133 and 115.94 mm²/s. The four-layer heater uses
the original plate thickness. FE and BE denote forward and backward Euler.

| Example | Nodes | Method | Error °C | Steps | Factors | ms |
|---|---:|---|---:|---:|---:|---:|
|Chip|692|FE|.0027183|77|0|6.013|
|Chip|692|BE|.021864|12|6|3.606|
|Chip|692|BDF2|.0040083|13|11|3.737|
|Chip|692|BDF3|.0023074|14|16|4.145|
|Heater|637|FE|.031832|19|0|2.550|
|Heater|637|BE|.035349|24|7|3.253|
|Heater|637|BDF2|.0055832|14|7|3.019|
|Heater|637|BDF3|.0042332|13|14|3.268|
|Heater 3D|2548|FE|.013069|46|0|3.826|
|Heater 3D|2548|BE|.035191|25|5|14.781|
|Heater 3D|2548|BDF2|.007429|18|10|16.421|
|Heater 3D|2548|BDF3|.004135|16|18|24.655|
|Bracket|993|FE|.00063882|550|0|14.452|
|Bracket|993|BE|.023822|33|9|8.742|
|Bracket|993|BDF2|.0050373|27|17|9.397|
|Bracket|993|BDF3|.0033811|24|26|10.449|
|High contrast|12001|BDF2|.007571|17|16|173.116|
|High contrast|12001|BDF3|.00078292|26|28|254.714|

BDF2 met the 0.02 °C local target after startup in these tests and the
largest final error was 0.007571 °C. Keep its growth policy. BDF3 gave
smaller final errors but required more factorizations and wall time.

## Parallel CG

Apple M5, 10 cores, 32 GB RAM, macOS arm64. Release build. One warm-up followed by five
backward Euler steps with diagonal CG on a Cartesian cube. The table records
one comparison, so its timing code is not part of the test suite. The
reproducible_parallel_cg test checks the parallel path.

| Nodes | Before s/step | Before steps/s | After s/step | After steps/s |
|---:|---:|---:|---:|---:|
|27000|.014921|67.02|.016370|61.09|
|125000|.070370|14.21|.055184|18.12|
|238328|.140729|7.11|.115452|8.66|

Below 32768 entries the kernels stay serial. The smaller case shows
some overhead from the new kernels. The larger cases benefit from
parallelism. Matrix products keep each row in its original order.
Dot products sum blocks of 2048 entries and combine partial sums in
index order. No reordering was applied to the already structured cube.
The mesh assembles independent element contributions in parallel and
scatters them serially for reproducibility.

Meshing looks up nearby walls in bounding-box trees instead of scanning every
segment. The meshes are identical to those of a full scan. A 100 mm square with
an n × n grid of holes took these times on a two-core Linux x64 machine, with
the Normal preset.

| Holes | Nodes | Full scan s | Trees s |
|---:|---:|---:|---:|
| 9 | 2675 | 0.25 | 0.03 |
| 25 | 7338 | 1.69 | 0.09 |
| 49 | 14260 | 7.41 | 0.20 |
| 100 | 29202 | over 10 (rejected) | 0.51 |
| 400 | 116593 | over 10 (rejected) | 3.06 |

With HEATSIM_LARGE=1 the LargePlate test solved 529995 nodes in 2.226 s
including meshing, Cholesky and field transfer. The 2D Cholesky allocation
estimate allows 3 GiB. Other direct solvers retain the 1 GiB estimate.
Cancelling CG during its fourth iteration took 1.17 ms on the smaller
test plate. Native Cholesky has no interruption point during factorization.

## Desktop and capacity checks

The opt-in Avalonia review with HEATSIM_LARGE=1 stopped the large plate
during setup in 1.69 ms of UI time. The second run completed with 39
dispatcher continuations and a 15 °C centre probe on 529995 nodes.
Stop discards the session immediately. Worker cleanup is asynchronous.
The CLI also advanced one explicit step of 1e-8 s on a 1000000-cell bar
and a 904-layer block with 1105 vertices per layer (998920 nodes).
These two checks exercise storage and indexing only.
