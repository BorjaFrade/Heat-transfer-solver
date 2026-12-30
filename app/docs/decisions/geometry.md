# Imported geometry decisions

Run the standalone probes under probes with dotnet run -c Release and
cargo run --release. They are outside the solution and product dependencies.

## Surface display

On macOS arm64 with Avalonia 12.2.2 platform detection, OpenGlControlBase
did not receive a render callback in 750 ms. Requiring a GL context would
exclude that working configuration. The Skia lease reported GPU access.
One million synthetic triangles (500000 adjacent unit quads, 100 batches)
took 105 ms to submit cold and roughly 8 ms warm. Four frame intervals
averaged 19.69 and 21.86 ms in two runs with a 20 ms timer. Flush measures
submission, not GPU completion. Projecting the same number of face centres
into a CPU index buffer took 0.60 ms per pass over 50 runs. This excludes
occlusion and filling. These are different stages, not comparable frame rates.

Use exposed faces only, orthographic projection and CPU visibility/picking
with Skia presentation. This also permits software fallback without a second
graphics API. Windows and Linux timing remains unverified.

## STEP gate

The minimal dynamic STEPCAF reader compiled and linked with clang++ -std=c++17
against the extracted macOS Homebrew OCCT 8.0.2 bottle (TKDESTEP, TKXCAF,
TKCAF, TKLCAF, TKernel, TKXSBase and TKCDF). The full lib directory alone
was 71 MiB before selecting dependencies. The bottle needs relocation and
TBB, which was absent. No runtime transfer was established. OCCT offers
XCAF assembly support but would require separate dynamic packaging, notices
and exception review on win-x64, linux-x64, linux-arm64 and osx-arm64.

The Apache-2.0 truck-stepio 0.4.0 probe built in 18.32 s with a 1.7 MiB
release executable. It decoded a point but put the complex millimetre unit
into the dummy table. Assembly support alone does not ensure reliable unit
conversion. Size excludes tessellation. Neither route established faithful
units, positioned assemblies and face identity across the package matrix.
Defer STEP entirely. Use CAD tessellation to STL or OBJ.
