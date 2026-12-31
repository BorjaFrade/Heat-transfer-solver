#!/usr/bin/env bash
set -euo pipefail

case "${1:-}" in
    ""|--build-only|--test-only) ;;
    -h|--help) echo "Usage: bash run.sh [--build-only|--test-only]"; exit 0 ;;
    *) echo "Usage: bash run.sh [--build-only|--test-only]" >&2; exit 2 ;;
esac
if (( $# > 1 )); then
    echo "Usage: bash run.sh [--build-only|--test-only]" >&2
    exit 2
fi

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
export DOTNET_CLI_UI_LANGUAGE=en
for tool in cargo dotnet; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "Missing $tool. Install stable Rust and the .NET 10 SDK, then check PATH." >&2
        exit 1
    fi
done

case "$(uname -s)" in
    Darwin) library=libheat_solver_rs.dylib ;;
    Linux) library=libheat_solver_rs.so ;;
    MINGW*|MSYS*) library=heat_solver_rs.dll ;;
    *) echo "Unsupported platform. On Windows, use Git Bash." >&2; exit 1 ;;
esac

stages=7
if [[ ${1:-} == --build-only ]]; then
    stages=3
fi

printf '\n[1/%s] Cleaning Rust and .NET build outputs and test artifacts\n' "$stages"
cargo clean --manifest-path core/Cargo.toml --target-dir core/target
# Remove stale files that MSBuild may no longer track, including the copied
# native library. The app root also contains outputs from the original CLI.
for project in app app/cli app/src/HeatEditor.App app/src/HeatEditor.Core app/tests/HeatEditor.Core.Tests; do
    printf 'Cleaning %s build directories\n' "$project"
    rm -rf -- "$project/bin" "$project/obj" "$project/TestResults" "$project/.avalonia-build-tasks"
done

printf '\n[2/%s] Building Rust solver (release)\n' "$stages"
cargo build --release --locked --manifest-path core/Cargo.toml --target-dir core/target

printf '\n[3/%s] Building C# editor and CLI (Release)\n' "$stages"
dotnet build app/HeatEditor.sln --configuration Release --verbosity normal
dotnet build app/cli/Heat.csproj --configuration Release --verbosity normal

if [[ $library == libheat_solver_rs.dylib && ${1:-} != --test-only ]]; then
    # The Dock reads the application icon from the macOS bundle.
    project=app/src/HeatEditor.App
    bundle="$project/bin/Release/HeatSim.app/Contents"
    mkdir -p "$bundle/MacOS" "$bundle/Resources"
    cp "$project/Info.plist" "$bundle/"
    cp "$project/Assets/HeatSim.icns" "$bundle/Resources/"
    cp -R "$project/bin/Release/net10.0/." "$bundle/MacOS/"
fi
if [[ ${1:-} == --build-only ]]; then
    printf '\nRelease build complete. Tests and launch skipped.\n'
    exit 0
fi

printf '\n[4/7] Running Rust tests (release)\n'
cargo test --release --locked --manifest-path core/Cargo.toml --target-dir core/target

printf '\n[5/7] Running C# tests (Release)\n'
dotnet test app/HeatEditor.sln --configuration Release --no-build --logger "console;verbosity=normal"

printf '\n[6/7] Comparing CPU time and memory with the saved values\n'
if [[ $library == *.dll ]] || ! command -v python3 >/dev/null 2>&1; then
    echo "Skipped. The benchmark needs macOS or Linux and Python 3."
elif [[ -n ${CI:-} ]]; then
    # The machines on GitHub change between runs, so their times mean nothing.
    python3 benchmarks/benchmark.py --quick
else
    python3 benchmarks/benchmark.py
fi

if [[ ${1:-} == --test-only ]]; then
    exit 0
fi

printf '\n[7/7] All tests passed. Starting HeatSim (Release)\n'
if [[ -n ${bundle:-} && $library == libheat_solver_rs.dylib ]]; then
    exec "$bundle/MacOS/HeatSim"
fi
exec dotnet run --project app/src/HeatEditor.App/HeatEditor.App.csproj --configuration Release --no-build
