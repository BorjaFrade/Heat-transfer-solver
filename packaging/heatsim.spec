Name: heatsim
Version: %{release_version}
Release: 1
Summary: HeatSim transient heat conduction simulator
License: MIT
URL: https://github.com/BorjaFrade/Heat-transfer-solver
AutoReqProv: no
Requires: glibc, libgcc, libstdc++, zlib, openssl-libs, libicu, fontconfig, freetype
Requires: libX11, libICE, libSM, libXext, libXrandr, libXi, libXcursor, libXrender, libglvnd-glx
%global __os_install_post %{nil}
%global debug_package %{nil}
%global _build_id_links none

%description
Desktop finite-volume solver for Cartesian and radial geometries.

%install
mkdir -p "%{buildroot}"
cp -a "$HEATSIM_ROOT/." "%{buildroot}/"

%files
%defattr(-,root,root,-)
/opt/heatsim
/usr/bin/heatsim
/usr/share/applications/heatsim.desktop
/usr/share/icons/hicolor/1024x1024/apps/heatsim.png
