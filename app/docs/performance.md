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
