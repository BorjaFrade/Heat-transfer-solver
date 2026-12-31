# Performance

This benchmark runs every example and five larger cases, each in its own process. It
takes the median CPU time and peak memory of several runs and compares them with the
values saved for the same computer.

**A change must not make them worse without a written reason.**

```bash
python3 benchmarks/benchmark.py
```

`bash run.sh` and `bash run.sh --test-only` also run it after the tests. It needs macOS or
Linux and Python 3.9 or later. Plug in the computer and close other programs.

## What counts as worse

| Value | Limit |
|---|---|
| CPU time | More than 10 % and 0.05 s above the saved value |
| Peak memory | More than 5 % and 5 MB above it |
| Time steps | More than 2 % and one step above it |
| Highest temperature | More than 0.01 °C away in either direction, or 0.05 °C between different computers |

A case above a limit runs again. It only fails if the second measurement is also above.
CPU time adds the work of all the cores. The elapsed time is only shown. Using more cores can
shorten it and raise the CPU time, which is a good reason to accept the second. Both include
starting .NET, which takes most of the time in the small examples. The `fine` and `solid` cases show the
solver better.

## Save new values

Save them on each computer you use, when you release a version or after an improvement.

```bash
python3 benchmarks/benchmark.py --save
```

This runs each case ten times, writes a file in `results` and updates the tables below and
the appendix of the [user guide](../guide/user-guide.pdf). Rebuild the PDF and commit
everything. If a value got worse, the command refuses to save it until you say why.

```bash
python3 benchmarks/benchmark.py --save --reason "Higher accuracy needs a second solve"
```

The reason stays in the file and in this page. A computer without saved values only checks
the time steps and temperatures. GitHub does the same, because its machines
change between runs.

## Results

<!-- results -->

### Apple M5, 10 cores, macOS

- **1.0.0**: 2026-12-31, commit `e8eff81`, median of 10 runs.

| Case | Values | 1.0.0 time [s] | 1.0.0 CPU [s] | 1.0.0 memory [MB] | 1.0.0 steps |
|---|---:|---:|---:|---:|---:|
| ball | 321 | 0.11 | 0.11 | 62 | 115 |
| bar | 100 | 0.08 | 0.08 | 57 | 200 |
| block | 2,376 | 0.10 | 0.10 | 64 | 40 |
| bracket | 993 | 0.10 | 0.10 | 60 | 60 |
| bridge | 7,080 | 0.21 | 0.20 | 79 | 202 |
| chip | 692 | 0.09 | 0.09 | 59 | 42 |
| fuel-rod | 17,453 | 0.37 | 0.43 | 99 | 1,087 |
| heated-rod | 321 | 0.10 | 0.10 | 60 | 42 |
| heater | 637 | 0.09 | 0.09 | 58 | 44 |
| hole | 10,426 | 0.32 | 0.32 | 88 | 147 |
| hollow-sphere | 298 | 0.10 | 0.10 | 61 | 73 |
| insulated-pipe | 1,094 | 0.11 | 0.10 | 63 | 91 |
| pebble | 1,103 | 0.11 | 0.11 | 64 | 94 |
| pipe | 446 | 0.10 | 0.10 | 61 | 66 |
| plate | 1,105 | 0.09 | 0.08 | 60 | 40 |
| processor | 7,653 | 1.24 | 1.30 | 86 | 2,465 |
| radiative-plate | 1,105 | 0.57 | 0.60 | 68 | 300 |
| rod | 316 | 0.10 | 0.10 | 62 | 109 |
| sink | 768 | 0.09 | 0.09 | 60 | 79 |
| thermal-cycle | 100 | 0.09 | 0.09 | 62 | 1,200 |
| three-cell | 3 | 0.07 | 0.07 | 56 | 2 |
| fine: plate | 66,177 | 1.85 | 2.11 | 240 | 92 |
| fine: block | 106,425 | 1.24 | 9.44 | 129 | 80 |
| fine: radiative-plate | 8,417 | 1.91 | 1.98 | 98 | 93 |
| solid: pin-fin | 110,304 | 1.51 | 12.25 | 229 | 15 |
| solid: pin-fin, steady | 110,304 | 0.69 | 4.57 | 185 | 0 |

<!-- end -->
