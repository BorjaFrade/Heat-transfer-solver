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
