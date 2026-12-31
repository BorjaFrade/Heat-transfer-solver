#!/usr/bin/env bash
# Build self-contained packages for the host or every supported target.
set -euo pipefail
# The braces make Bash read the whole file first, so editing it during a run is safe.
{
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
export DOTNET_CLI_UI_LANGUAGE=en
usage() { echo "Usage: bash package.sh [--all | --check] [X.Y.Z]"; }
mode=native
case ${1:-} in --all|--check) mode=$1; shift ;; esac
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
if [[ $mode != native ]]; then
    [[ $rid == osx-arm64 ]] || { echo "The all-target build requires Apple Silicon. Use GitHub Actions on other hosts." >&2; exit 1; }
    missing=0
    # Docker Desktop does not always add its command-line tools to PATH.
    PATH="$PATH:/Applications/Docker.app/Contents/Resources/bin"
    for tool in cargo rustc dotnet clang docker "${tools[@]}"; do
        if command -v "$tool" >/dev/null; then echo "Found $tool"
        else echo "Missing $tool" >&2; missing=1; fi
    done
    if ! dotnet --list-sdks | grep '^10\.'; then echo "Install the .NET 10 SDK." >&2; missing=1; fi
    if command -v docker >/dev/null; then
        if ! docker info >/dev/null 2>&1; then
            echo "Starting Docker Desktop (waiting up to 3 minutes)..."
            if open -a Docker; then
                deadline=$((SECONDS + 180))
                until docker info >/dev/null 2>&1 || (( SECONDS >= deadline )); do sleep 2; done
            fi
        fi
        if ! docker_error=$(docker info 2>&1 >/dev/null); then
            echo "Docker is not responding: $docker_error" >&2
            echo "Open Docker Desktop, check that its engine is running and try again." >&2
            missing=1
        elif ! docker buildx version; then
            echo "Docker Buildx is missing. Update Docker Desktop." >&2
            missing=1
        fi
    else
        echo "Install Docker Desktop: brew install --cask docker-desktop" >&2
    fi
    if (( missing )); then exit 1; fi
    if [[ $mode == --check ]]; then exit 0; fi
fi
for tool in "${tools[@]}"; do
    command -v "$tool" >/dev/null || { echo "Missing packaging tool: $tool" >&2; exit 1; }
done

# Number the packaging steps and name the platform. The stages printed as
# [1/7] by run.sh belong to step 1.
label() {
    case "$1" in
        osx-arm64) echo "macOS Apple Silicon" ;;
        linux-x64) echo "Linux x64" ;;
        linux-arm64) echo "Linux ARM64" ;;
        win-x64) echo "Windows x64" ;;
    esac
}
# Use colour and the full window width in a terminal, plain text in a log.
blue= green= red= reset= width=72
if [[ -t 1 && -z ${NO_COLOR:-} ]]; then
    blue=$'\033[1;97;44m' green=$'\033[1;32m' red=$'\033[1;97;41m' reset=$'\033[0m'
    columns=$(tput cols 2>/dev/null || echo 72)
    if (( columns >= 40 )); then width=$columns; fi
fi
banner() {
    local colour=$1 bar line; shift
    bar=$(printf '%*s' "$width" '' | tr ' ' '#')
    printf '\n\n'
    for line in "$bar" "$bar" "" "$@" "" "$bar" "$bar"; do
        if [[ $line != "$bar" ]]; then line="     $line"; fi
        printf '%s%-*s%s\n' "$colour" "$width" "$line" "$reset"
    done
    printf '\n'
}
# Capital letters separated by spaces, to make the platform stand out.
large() { printf '%s' "$1" | tr '[:lower:]' '[:upper:]' | sed 's/./& /g'; }
elapsed() { echo "$(($1 / 60))m $(($1 % 60))s"; }
work= current= step_start=0
finish_step() { if [[ -n $current ]]; then printf '\n%s---- Done: %s (%s)%s\n' "$green" "$current" "$(elapsed $((SECONDS - step_start)))" "$reset"; fi; }
step() {
    finish_step
    current="[$1/$steps] $2"
    step_start=$SECONDS
    banner "$blue" "STEP $1 OF $steps" "" "$(large "${2%%: *}")" "" "${2#*: }  (HeatSim $version)"
}
on_exit() {
    local status=$?
    if [[ -n $work ]]; then rm -rf -- "$work"; fi
    if (( status )) && [[ -n $current ]]; then
        banner "$red" "FAILED IN STEP $current" "No new package was saved in dist/." >&2
    fi
}
trap on_exit EXIT
if [[ $mode == --all ]]; then
    steps=10
    echo "Building HeatSim $version for macOS Apple Silicon, Linux x64, Linux ARM64 and Windows x64"
else
    steps=3
    echo "Building HeatSim $version for $(label "$rid") only. Use --all on Apple Silicon for every platform."
fi

# Remove temporary folders left by interrupted runs. Stop if one is still in use.
mkdir -p dist
for old in dist/.build.*; do
    [[ -d $old ]] || continue
    pid=$(cat "$old/pid" 2>/dev/null || true)
    if [[ -n $pid ]] && ps -p "$pid" -o command= 2>/dev/null | grep -q 'package\.sh'; then
        echo "Another packaging run is in progress (process $pid). Wait for it to finish." >&2
        exit 1
    fi
    echo "Removing temporary files from a previous run: $old"
    rm -rf -- "$old"
done
work=$(mktemp -d "$PWD/dist/.build.XXXXXXXX")
echo "$$" > "$work/pid"

step 1 "All platforms: clean build and tests on this computer"
bash run.sh --test-only
out="$work/output"
payload="$work/HeatSim"
project=app/src/HeatEditor.App
mkdir "$out"
publish_app() {
    local target=$1 destination=$2 cross=$3
    dotnet publish "$project/HeatEditor.App.csproj" -c Release -r "$target" --self-contained true \
        -p:HeatSimCrossPublish="$cross" -p:Version="$version" -p:DebugType=None -p:DebugSymbols=false -o "$destination"
    cp LICENSE THIRD-PARTY-NOTICES.txt "$project/Assets/OFL.txt" "$destination/"
    for example in hole sink bridge; do test -s "$destination/examples/$example.json"; done
}
step 2 "$(label "$rid"): publish and package"
publish_app "$rid" "$payload" false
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
if [[ $mode == --all ]]; then
    mkdir "$work/inputs" "$work/foreign"
    number=2
    for target in linux-x64 linux-arm64 win-x64; do
        number=$((number + 1))
        step "$number" "$(label "$target"): publish the .NET application"
        publish_app "$target" "$work/inputs/$target" true
    done
    number=6
    step 6 "Linux + Windows: compile the Rust solver in Docker"
    # One Linux image cross-compiles for the three platforms. Replace the
    # image from the previous run instead of leaving it without a name.
    image=heatsim-builder:linux-and-windows
    old_image=$(docker image inspect --format '{{.Id}}' "$image" 2>/dev/null || true)
    docker buildx build --platform linux/arm64 --load -f packaging/cross.Dockerfile --tag "$image" .
    if [[ -n $old_image && $old_image != "$(docker image inspect --format '{{.Id}}' "$image")" ]]; then
        docker image rm "$old_image" >/dev/null 2>&1 || true
    fi
    for target in linux-x64 linux-arm64 win-x64; do
        number=$((number + 1))
        case "$target" in
            linux-*) formats=".rpm and .deb"; container="heatsim-$target" ;;
            win-x64) formats=.zip; container=heatsim-windows-x64 ;;
        esac
        step "$number" "$(label "$target"): create $formats"
        docker rm --force "$container" >/dev/null 2>&1 || true
        docker run --rm --name "$container" --platform linux/arm64 --network none \
            -v "$work/inputs:/inputs:ro" -v "$work/foreign:/output" "$image" "$version" "$target"
    done
    step 10 "All platforms: verify checksums and save"
    mv "$work/foreign/"* "$out/"
    (
        cd "$out"
        for rid in linux-x64 linux-arm64 win-x64 osx-arm64; do
            name="HeatSim-$version-$rid"
            if [[ $rid == linux-* ]]; then test -s "$name.deb"; test -s "$name.rpm"
            else test -s "$name.zip"; fi
            shasum -a 256 -c "$name.sha256"
        done
    )
fi
if [[ $mode != --all ]]; then step 3 "$(label "$rid"): save the package"; fi
names=("$out"/*)
mv "$out"/* dist/
finish_step
current=
banner "$blue" "$(large "Finished")" "" "HeatSim $version is ready in dist/ (total $(elapsed "$SECONDS"))"
for file in "${names[@]}"; do
    file="dist/${file##*/}"
    case "$file" in *.sha256) continue ;; esac
    printf '  %-6s %s\n' "$(du -h "$file" | cut -f1)" "$file"
done
exit
}
