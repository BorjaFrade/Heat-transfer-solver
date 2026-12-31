# HeatSim release packages

## Build all six packages on Apple Silicon

Use a native ARM64 terminal. Install the [build prerequisites](../README.md),
Xcode Command Line Tools and Docker Desktop for Apple Silicon with Buildx.
The script opens Docker Desktop if it is not running and waits up to three
minutes for its engine. Open it yourself the first time to accept its terms. If you use
Homebrew, the installation command is `brew install --cask docker-desktop`.
Docker needs access to the project directory for temporary file mounts.

Run these commands from the repository root.

```bash
bash package.sh --check
bash package.sh --all 1.2.3
```

Omit `1.2.3` to take the version from `core/Cargo.toml`. Development builds show
the same version. Versions must use
three numeric components without a leading `v`. The check reports missing
host tools and checks Docker connectivity. The first build needs internet
access for the base image, Debian packages, Rust targets, crates and NuGet
runtime packs. The check does not download these dependencies.

The script runs the clean Release build and tests once on the Mac. It builds
the macOS bundle locally and publishes the .NET application for the other
three targets. The ARM64 Linux image in [cross.Dockerfile](cross.Dockerfile)
builds the matching Rust libraries. It uses GCC for Linux ARM64, a GNU cross
compiler for Linux x64 and MinGW-w64 for Windows x64. These tools, RPM and
dpkg live inside the container. Neither a Windows VM nor an x64 emulator
is required. The packaging container runs offline, checks the executable
formats and writes its results to a temporary directory.

A large banner numbers each of the ten packaging steps and names its platform.
Set `NO_COLOR=1` to omit the colours. The `[1/6]` stages inside step 1
come from `run.sh`. If a step fails, the last line says which one.
Docker Desktop shows the build image as `heatsim-builder:linux-and-windows`.
While they work, the containers are `heatsim-linux-x64`, `heatsim-linux-arm64`
and `heatsim-windows-x64`. All three run Debian Linux and are removed when they finish.
Each run first deletes temporary `dist/.build.*` folders left by an interrupted
one. Finished packages in `dist/` are kept.

The script checks all six files and four SHA-256 manifests before moving
them into `dist/`. A failed build leaves earlier releases available.
Building the same version again replaces the corresponding files. No command
here creates a tag, pushes a commit or publishes a release. Test each
package on its target OS before distribution. Cross-compilation only runs
the unit tests on the host.

## Build for the current host

`bash package.sh [X.Y.Z]` builds only the current native target without Docker.
Use `bash run.sh --test-only` for the same clean build and tests without
packaging. Every package includes .NET, the Rust solver, examples and license
files. The end user does not need a Rust toolchain or .NET SDK.

After changing a NuGet package or a Rust crate, build once and run
`python3 packaging/notices.py`. It rewrites `THIRD-PARTY-NOTICES.txt` with the
versions and licenses in use. The tests on GitHub fail when the file lacks one.

| Target | Files for version 1.2.3 | How to run |
|---|---|---|
| Windows x64 | HeatSim-1.2.3-win-x64.zip | Extract the entire folder and run HeatSim.exe |
| Linux x64 | HeatSim-1.2.3-linux-x64.deb and .rpm | Install one package and run heatsim |
| Linux ARM64 | HeatSim-1.2.3-linux-arm64.deb and .rpm | Install one package and run heatsim |
| Apple Silicon | HeatSim-1.2.3-osx-arm64.zip | Extract with Archive Utility and open HeatSim.app |

Use the [build prerequisites](../README.md) plus Git Bash and Windows
bsdtar on Windows, or Xcode Command Line Tools on macOS. On Ubuntu
install both packaging tools with `sudo apt-get install dpkg-dev rpm`.
The Linux packages install the menu icon in the sizes from [icons](icons).
Regenerate them if the application icon changes.
Linux builds target glibc desktops with X11 or XWayland. DEB architectures
are amd64 and arm64. RPM architectures are x86_64 and aarch64.

Each target produces a SHA-256 manifest. From `dist/`, run
`shasum -a 256 -c HeatSim-1.2.3-osx-arm64.sha256` on macOS or
`sha256sum -c HeatSim-1.2.3-linux-x64.sha256` on Linux, adjusting the name.

## Build every platform with GitHub Actions

Run **Actions → HeatSim packages → Run workflow** on GitHub, or push a
version tag such as `v1.2.3`. After checking the extracted files, each native runner uploads its packages and
checksum manifest as a workflow artifact. Download and unpack the four
workflow artifacts before attaching the six packages and four manifests
to a GitHub Release. The workflow has read-only repository permissions
and does not create releases.

The macOS bundle is ad hoc signed locally. It has no Developer ID signature
or Apple notarization. Windows binaries have no Authenticode signature.
Operating systems may warn or block installation. Linux packages are unsigned.
The [installation steps](../README.md#install-a-release-package) explain how to open them.
