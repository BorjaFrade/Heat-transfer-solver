#!/usr/bin/env bash
# Build native, self-contained release packages on the target OS and CPU.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
export DOTNET_CLI_UI_LANGUAGE=en
usage() { echo "Usage: bash package.sh [X.Y.Z]"; }
case ${1:-} in -h|--help) usage; exit 0 ;; esac
version=${1-$(awk -F '"' '/^version = / {print $2; exit}' core/Cargo.toml)}
if (( $# > 1 )) || [[ ! $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]; then
    usage >&2
    exit 2
fi

case "$(uname -s)-$(uname -m)" in
    Darwin-arm64) rid=osx-arm64; tools=(ditto plutil codesign shasum) ;;
    MINGW*-x86_64|MSYS*-x86_64) rid=win-x64; tools=(/c/Windows/System32/tar.exe sha256sum) ;;
    Linux-x86_64) rid=linux-x64; deb=amd64; rpm_arch=x86_64 ;;
    Linux-aarch64|Linux-arm64) rid=linux-arm64; deb=arm64; rpm_arch=aarch64 ;;
    *) echo "Unsupported build host: $(uname -sm)" >&2; exit 1 ;;
esac
if [[ $rid == linux-* ]]; then tools=(dpkg-deb rpmbuild rpm sha256sum); fi
for tool in "${tools[@]}"; do
    command -v "$tool" >/dev/null || { echo "Missing packaging tool: $tool" >&2; exit 1; }
done

echo "Building HeatSim $version for $rid"
bash run.sh --test-only
mkdir -p dist
work=$(mktemp -d "$PWD/dist/.build.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
out="$work/output"
payload="$work/HeatSim"
project=app/src/HeatEditor.App
mkdir "$out"
dotnet publish "$project/HeatEditor.App.csproj" -c Release -r "$rid" --self-contained true \
    -p:Version="$version" -p:DebugType=None -p:DebugSymbols=false -o "$payload"
cp LICENSE "$project/Assets/OFL.txt" "$payload/"
for example in hole sink bridge; do test -s "$payload/examples/$example.json"; done
name="HeatSim-$version-$rid"
case "$rid" in
    osx-arm64)
        test -s "$payload/libheat_solver_rs.dylib"
        bundle="$work/HeatSim.app"
        mkdir -p "$bundle/Contents/Resources"
        mv "$payload" "$bundle/Contents/MacOS"
        cp "$project/Assets/HeatSim.icns" "$bundle/Contents/Resources/"
        plist="$bundle/Contents/Info.plist"
        cp "$project/Info.plist" "$plist"
        plutil -replace CFBundleVersion -string "$version" "$plist"
        plutil -insert CFBundleShortVersionString -string "$version" "$plist"
        # macOS treats MacOS/ as native code. Keep managed assemblies and
        # data in Resources/ with relative links for .NET's app-base lookup.
        (
            cd "$bundle/Contents/MacOS"
            for file in *; do
                case "$file" in HeatSim|createdump|*.dylib) continue ;; esac
                mv "$file" ../Resources/
                ln -s "../Resources/$file" "$file"
            done
            codesign --force --sign - *.dylib createdump
            # The host resolves HeatSim.dll to Resources before loading the runtime.
            for file in *.dylib createdump; do
                ln -s "../MacOS/$file" "../Resources/$file"
            done
        )
        codesign --force --sign - "$bundle"
        codesign --verify --strict "$bundle"
        ditto -c -k --keepParent "$bundle" "$out/$name.zip"
        ;;
    win-x64)
        test -s "$payload/HeatSim.exe"
        test -s "$payload/heat_solver_rs.dll"
        # Use Windows bsdtar, which supports ZIP creation in Git Bash.
        (cd "$work" && /c/Windows/System32/tar.exe -acf "output/$name.zip" HeatSim && /c/Windows/System32/tar.exe -tf "output/$name.zip" >/dev/null)
        ;;
    linux-*)
        test -s "$payload/libheat_solver_rs.so"
        bash packaging/linux.sh "$work" "$version" "$deb" "$rpm_arch" "$name"
        ;;
esac

(
    cd "$out"
    if [[ $rid == osx-arm64 ]]; then
        shasum -a 256 ./*.zip > "$name.sha256"
    else
        sha256sum ./* > "$name.sha256"
    fi
    cat "$name.sha256"
)
mv "$out"/* dist/
