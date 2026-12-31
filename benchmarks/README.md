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
| Highest temperature | More than 0.01 °C away, in either direction |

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

This runs each case ten times, writes a file in `results` and updates the tables below.
Commit both. If a value got worse, the command refuses to save it until you say why.

```bash
python3 benchmarks/benchmark.py --save --reason "Higher accuracy needs a second solve"
```

The reason stays in the file and in this page. A computer without saved values only checks
the time steps and temperatures. GitHub does the same, because its machines
change between runs.

## Results

<!-- results -->

No values saved yet.

<!-- end -->
