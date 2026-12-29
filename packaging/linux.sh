#!/usr/bin/env bash
# Called by package.sh with a private staging directory and native architecture.
set -euo pipefail
work=$1
version=$2
deb=$3
rpm_arch=$4
name=$5
root="$work/root"
out="$work/output"
mkdir -p "$root/opt" "$root/usr/bin"
mv "$work/HeatSim" "$root/opt/heatsim"
chmod 755 "$root/opt/heatsim/HeatSim"
ln -s /opt/heatsim/HeatSim "$root/usr/bin/heatsim"
# Desktops only search the sizes listed by the hicolor theme, up to 512x512.
for icon in packaging/icons/*.png; do
    size=$(basename "$icon" .png)
    install -Dm644 "$icon" "$root/usr/share/icons/hicolor/$size/apps/heatsim.png"
done
install -Dm644 packaging/heatsim.desktop "$root/usr/share/applications/heatsim.desktop"

# Use the same payload for both formats. Keep the .NET runtime binaries intact.
export HEATSIM_ROOT="$root"
rpmbuild -bb --target "${rpm_arch}-linux" --define "_topdir $work/rpm" --define "release_version $version" packaging/heatsim.spec
mv "$work/rpm/RPMS/$rpm_arch/heatsim-$version-1.$rpm_arch.rpm" "$out/$name.rpm"
test "$(rpm -qp --qf '%{ARCH}' "$out/$name.rpm")" = "$rpm_arch"

mkdir "$root/DEBIAN"
cat > "$root/DEBIAN/control" <<CONTROL
Package: heatsim
Version: $version-1
Architecture: $deb
Section: science
Priority: optional
Maintainer: BorjaFrade <BorjaFrade@users.noreply.github.com>
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, libfontconfig1, libfreetype6, libx11-6, libice6, libsm6, libxext6, libxrandr2, libxi6, libxcursor1, libxrender1, libgl1
Description: HeatSim transient heat conduction simulator
 Desktop finite-volume solver for Cartesian and radial geometries.
CONTROL
dpkg-deb --root-owner-group --build "$root" "$out/$name.deb"
test "$(dpkg-deb -f "$out/$name.deb" Architecture)" = "$deb"
