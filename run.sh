#!/usr/bin/env bash
set -euo pipefail

case "${1:-}" in
    ""|--build-only) ;;
    -h|--help) echo "Usage: bash run.sh [--build-only]"; exit 0 ;;
    *) echo "Usage: bash run.sh [--build-only]" >&2; exit 2 ;;
esac
if (( $# > 1 )); then
    echo "Usage: bash run.sh [--build-only]" >&2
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

stages=5
if [[ ${1:-} == --build-only ]]; then
    stages=2
fi

printf '\n[1/%s] Building Rust solver (release)\n' "$stages"
cargo build --release --locked --manifest-path core/Cargo.toml --target-dir core/target

printf '\n[2/%s] Building C# editor and CLI (Release)\n' "$stages"
dotnet build app/HeatEditor.sln --configuration Release --verbosity normal
dotnet build app/cli/Heat.csproj --configuration Release --verbosity normal

# Only the console app uses P/Invoke. Keep the native library next to Heat.dll.
cp "core/target/release/$library" app/cli/bin/Release/net10.0/
if [[ ${1:-} == --build-only ]]; then
    printf '\nRelease build complete. Tests and launch skipped.\n'
    exit 0
fi

printf '\n[3/5] Running Rust tests (release)\n'
cargo test --release --locked --manifest-path core/Cargo.toml --target-dir core/target

printf '\n[4/5] Running C# tests (Release)\n'
dotnet test app/HeatEditor.sln --configuration Release --no-build --logger "console;verbosity=normal"

printf '\n[5/5] All tests passed. Starting Thermal Editor (Release)\n'
exec dotnet run --project app/src/HeatEditor.App/HeatEditor.App.csproj --configuration Release --no-build
