#!/usr/bin/env bash
# The container receives only the three published application directories.
set -euo pipefail
version=$1
for rid in linux-x64 linux-arm64 win-x64; do
    case "$rid" in
        linux-x64) target=x86_64-unknown-linux-gnu; deb=amd64; arch=x86_64; machine=x86-64 ;;
        linux-arm64) target=aarch64-unknown-linux-gnu; deb=arm64; arch=aarch64; machine=aarch64 ;;
        win-x64) target=x86_64-pc-windows-gnu ;;
    esac
    work=$(mktemp -d)
    mkdir "$work/output"
    cp -R "/inputs/$rid" "$work/HeatSim"
    payload="$work/HeatSim"
    name="HeatSim-$version-$rid"
    native="core/target/$target/release"
    if [[ $rid == win-x64 ]]; then
        cp "$native/heat_solver_rs.dll" "$payload/"
        for file in HeatSim.exe heat_solver_rs.dll coreclr.dll; do
            file "$payload/$file" | grep -E 'PE32\+.*x86-64'
        done
        (cd "$work" && zip -qTr "output/$name.zip" HeatSim)
    else
        cp "$native/libheat_solver_rs.so" "$payload/"
        for file in HeatSim libheat_solver_rs.so libcoreclr.so; do
            file "$payload/$file" | grep -E "ELF 64-bit.*$machine"
        done
        bash packaging/linux.sh "$work" "$version" "$deb" "$arch" "$name"
    fi
    (cd "$work/output" && sha256sum ./* > "$name.sha256")
    cp "$work/output/"* /output/
done
