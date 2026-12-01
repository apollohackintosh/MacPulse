#!/bin/bash
# Builds dist/linpulse_amd64.deb and dist/linpulse.x86_64.rpm.
# Everything LinPulse needs (the .NET runtime, Skia and HarfBuzz) is inside the package; it only relies on
# the X11 and fontconfig libraries every Linux desktop already has.
# Usage: packaging/linux/build-packages.sh <version>     (on Ubuntu with the .NET 8 SDK, dpkg-deb and rpmbuild)

set -euo pipefail
cd "$(dirname "$0")/../.."

VERSION="${1:-1.0.0}"
PUB="build/linpulse-publish"
STAGE="build/linpulse-root"
rm -rf "$PUB" "$STAGE"
mkdir -p dist

echo "==> Publishing LinPulse $VERSION (self-contained, linux-x64)"
dotnet publish linux/LinPulse/LinPulse.csproj -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:Version="$VERSION" -o "$PUB"
ls -la "$PUB"

echo "==> Staging the file tree"
install -d "$STAGE/opt/linpulse" "$STAGE/usr/bin" "$STAGE/usr/share/applications" "$STAGE/etc/xdg/autostart" "$STAGE/usr/share/doc/linpulse"
cp -a "$PUB"/. "$STAGE/opt/linpulse/"
chmod 755 "$STAGE/opt/linpulse/linpulse"
ln -s /opt/linpulse/linpulse "$STAGE/usr/bin/linpulse"
for s in 128 256 512; do
  install -D -m 644 "packaging/icons/pulse-$s.png" "$STAGE/usr/share/icons/hicolor/${s}x${s}/apps/linpulse.png"
done
cat > "$STAGE/usr/share/applications/linpulse.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=LinPulse
GenericName=System Monitor
Comment=Live system dashboard that sits on your desktop
Exec=/opt/linpulse/linpulse
Icon=linpulse
Terminal=false
Categories=System;Monitor;
Keywords=cpu;gpu;memory;temperature;battery;network;disk;
StartupNotify=false
EOF
# start at login for everyone; each user can turn it off from the tray menu
sed -e 's/^Categories=.*/X-GNOME-Autostart-enabled=true\nX-GNOME-Autostart-Delay=5\nX-KDE-autostart-after=panel/' \
  "$STAGE/usr/share/applications/linpulse.desktop" > "$STAGE/etc/xdg/autostart/linpulse.desktop"
cat > "$STAGE/usr/share/doc/linpulse/copyright" <<EOF
LinPulse – © 2026 AI Minds Lab – MIT licence (see https://github.com/apollohackintosh/MacPulse)
Bundles the .NET runtime (MIT), Avalonia (MIT), SkiaSharp / Skia (MIT / BSD-3-Clause) and HarfBuzz (MIT).
EOF

# Shared maintainer scripts: start it for whoever is logged in, and stop it before removal.
POSTINST='#!/bin/sh
command -v update-desktop-database >/dev/null && update-desktop-database -q /usr/share/applications || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
# Launch LinPulse in every active graphical session so nothing else is needed (best effort).
if command -v loginctl >/dev/null && command -v systemd-run >/dev/null; then
  for s in $(loginctl list-sessions --no-legend 2>/dev/null | awk "{print \$1}"); do
    t=$(loginctl show-session "$s" -p Type --value 2>/dev/null)
    a=$(loginctl show-session "$s" -p Active --value 2>/dev/null)
    u=$(loginctl show-session "$s" -p Name --value 2>/dev/null)
    if [ "$a" = "yes" ] && { [ "$t" = "x11" ] || [ "$t" = "wayland" ]; } && [ -n "$u" ] && [ "$u" != "root" ]; then
      systemd-run --user --machine="$u@" --quiet --collect /opt/linpulse/linpulse >/dev/null 2>&1 || true
    fi
  done
fi
exit 0'
PRERM='#!/bin/sh
pkill -x linpulse >/dev/null 2>&1 || true
exit 0'

echo "==> .deb"
DEB="build/deb"
rm -rf "$DEB"; cp -a "$STAGE" "$DEB"
install -d "$DEB/DEBIAN"
SIZE_KB=$(du -sk "$DEB" | cut -f1)
cat > "$DEB/DEBIAN/control" <<EOF
Package: linpulse
Version: $VERSION
Section: utils
Priority: optional
Architecture: amd64
Installed-Size: $SIZE_KB
Depends: libx11-6, libxfixes3, libxrandr2, libxi6, libxcursor1, libice6, libsm6, libfontconfig1
Maintainer: AI Minds Lab <9867529+apollohackintosh@users.noreply.github.com>
Homepage: https://github.com/apollohackintosh/MacPulse
Description: Live system dashboard that sits on your desktop
 LinPulse shows CPU, GPU, memory, temperatures, fans, storage, network and
 battery as a see-through widget on the desktop, and starts at login.
 Linux version of MacPulse. Everything it needs is included.
EOF
printf '%s\n' "$POSTINST" > "$DEB/DEBIAN/postinst"; printf '%s\n' "$PRERM" > "$DEB/DEBIAN/prerm"
chmod 755 "$DEB/DEBIAN/postinst" "$DEB/DEBIAN/prerm"
dpkg-deb --build --root-owner-group -Zxz "$DEB" "dist/linpulse_amd64.deb"
dpkg-deb --info "dist/linpulse_amd64.deb" | head -n 12

echo "==> .rpm"
RPMTOP="$PWD/build/rpm"
rm -rf "$RPMTOP"; mkdir -p "$RPMTOP"/{BUILD,RPMS,SOURCES,SPECS,SRPMS,BUILDROOT}
RPMVER="${VERSION//-/_}"
cat > "$RPMTOP/SPECS/linpulse.spec" <<EOF
Name:           linpulse
Version:        $RPMVER
Release:        1
Summary:        Live system dashboard that sits on your desktop
License:        MIT
URL:            https://github.com/apollohackintosh/MacPulse
BuildArch:      x86_64
AutoReqProv:    no
Requires:       libX11.so.6()(64bit), libXfixes.so.3()(64bit), libXrandr.so.2()(64bit), libXi.so.6()(64bit)
Requires:       libXcursor.so.1()(64bit), libICE.so.6()(64bit), libSM.so.6()(64bit), libfontconfig.so.1()(64bit)
%global __os_install_post %{nil}
%global debug_package %{nil}
%global _build_id_links none

%description
LinPulse shows CPU, GPU, memory, temperatures, fans, storage, network and
battery as a see-through widget on the desktop, and starts at login.
Linux version of MacPulse. Everything it needs is included.

%install
cp -a $PWD/$STAGE/. %{buildroot}/

%post
$POSTINST

%preun
$PRERM

%files
/opt/linpulse
/usr/bin/linpulse
/usr/share/applications/linpulse.desktop
%config(noreplace) /etc/xdg/autostart/linpulse.desktop
/usr/share/icons/hicolor/128x128/apps/linpulse.png
/usr/share/icons/hicolor/256x256/apps/linpulse.png
/usr/share/icons/hicolor/512x512/apps/linpulse.png
%doc /usr/share/doc/linpulse/copyright
EOF
# the scriptlets carry their own #!/bin/sh line; rpm adds one, so drop ours
sed -i '/^%post$/{n;/^#!\/bin\/sh$/d}; /^%preun$/{n;/^#!\/bin\/sh$/d}' "$RPMTOP/SPECS/linpulse.spec"
rpmbuild --define "_topdir $RPMTOP" -bb "$RPMTOP/SPECS/linpulse.spec"
cp "$RPMTOP"/RPMS/x86_64/linpulse-*.rpm "dist/linpulse.x86_64.rpm"
rpm -qip "dist/linpulse.x86_64.rpm" | head -n 12
ls -lh dist/
