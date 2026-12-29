# HeatSim release packages

Run `bash package.sh` from the repository root on the target architecture.
It reads the version from `core/Cargo.toml`. Use `bash package.sh 1.2.3`
to override it. The script runs the clean Release build and all unit tests
through `bash run.sh --test-only`, then publishes the desktop app with
.NET, the native Rust solver, examples and license files. A failed build
or test stops packaging. Previous successful packages remain in `dist/`.

| Native host | Files for version 1.2.3 | How to run |
|---|---|---|
| Windows x64 | HeatSim-1.2.3-win-x64.zip | Extract the entire folder and run HeatSim.exe |
| Linux x64 | HeatSim-1.2.3-linux-x64.deb and .rpm | Install one package and run heatsim |
| Linux ARM64 | HeatSim-1.2.3-linux-arm64.deb and .rpm | Install one package and run heatsim |
| Apple Silicon | HeatSim-1.2.3-osx-arm64.zip | Extract with Archive Utility and open HeatSim.app |

Use the [build prerequisites](../README.md) plus Git Bash and Windows
bsdtar on Windows, or Xcode Command Line Tools on macOS. On Ubuntu
install both packaging tools with `sudo apt-get install dpkg-dev rpm`.
Linux builds target glibc desktops with X11 or XWayland. DEB architectures
are amd64 and arm64. RPM architectures are x86_64 and aarch64.

Each target produces a SHA-256 manifest. From `dist/`, run
`shasum -a 256 -c HeatSim-1.2.3-osx-arm64.sha256` on macOS or
`sha256sum -c HeatSim-1.2.3-linux-x64.sha256` on Linux, adjusting the name.

## Build every platform

Run **Actions → HeatSim packages → Run workflow** on GitHub, or push a
version tag such as `v1.2.3`. Each native runner uploads its packages and
checksum manifest as a workflow artifact. Download and unpack the four
workflow artifacts before attaching the six packages and four manifests
to a GitHub Release. The workflow has read-only repository permissions
and does not create releases.

The macOS bundle is ad hoc signed locally. It has no Developer ID signature
or Apple notarization. Windows binaries have no Authenticode signature.
Operating systems may warn or block installation. Linux packages are unsigned.
