#!/usr/bin/env bash
# Builds QDM for Linux and macOS (Avalonia, src/QDM.Desktop). Windows keeps using build.ps1.
#   ./build-unix.sh                 version from src/QDM/QDM.csproj, all targets this machine can build
#   ./build-unix.sh 1.2.0 linux     only Linux (x64 + arm64)
#   ./build-unix.sh 1.2.0 macos     only macOS (arm64 + x64); a DMG needs macOS (hdiutil)
# Output: out/unix/  qdm_<ver>_amd64.deb / _arm64.deb, QDM-<ver>-linux-x86_64.rpm / -aarch64.rpm, QDM-<ver>-linux-x64.tar.gz (with install.sh), -linux-arm64.tar.gz, QDM-<ver>-x86_64.AppImage (when appimagetool
# is on PATH), QDM-<ver>-macos-arm64.zip / .dmg, -macos-x64.zip / .dmg, SHA256SUMS-unix.txt
# Optional macOS signing: QDM_MAC_IDENTITY ("Developer ID Application: ..."), notarization: QDM_NOTARY_PROFILE
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
ver="${1:-}"
what="${2:-all}"
if [ -z "$ver" ]; then ver="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/src/QDM/QDM.csproj" | head -n1)"; fi
ver="${ver#v}"
[[ "$ver" =~ ^[0-9]+\.[0-9]+\.[0-9]+ ]] || { echo "bad version $ver"; exit 1; }
v4="$(echo "$ver" | sed -E 's/^([0-9]+\.[0-9]+\.[0-9]+).*/\1/').0"
out="$root/out/unix"; rm -rf "$out"; mkdir -p "$out"
proj="$root/src/QDM.Desktop/QDM.Desktop.csproj"

publish() { # rid dir
  dotnet publish "$proj" -c Release -r "$1" --self-contained true -p:DebugType=None \
    -p:Version="$ver" -p:AssemblyVersion="$v4" -p:FileVersion="$v4" -o "$2"
}

linux_pkg() { # dir arch -> .deb and .rpm that install to /opt/qdm with a menu entry
  local d="$1" arch="$2" deba rpma
  [ "$arch" = x64 ] && { deba=amd64; rpma=x86_64; } || { deba=arm64; rpma=aarch64; }
  local stage="$out/pkg-$arch"; rm -rf "$stage"; mkdir -p "$stage/opt/qdm" "$stage/usr/bin" "$stage/usr/share/applications" "$stage/usr/share/icons/hicolor/256x256/apps"
  cp -a "$d/." "$stage/opt/qdm/"; rm -f "$stage/opt/qdm/install.sh"
  ln -s /opt/qdm/QDM "$stage/usr/bin/qdm"
  sed 's#^Exec=.*#Exec=/opt/qdm/QDM %u#' "$root/packaging/linux/qdm.desktop" > "$stage/usr/share/applications/qdm.desktop"
  cp "$root/src/QDM.Desktop/Assets/qdm256.png" "$stage/usr/share/icons/hicolor/256x256/apps/qdm.png"
  if command -v dpkg-deb >/dev/null 2>&1; then
    mkdir -p "$stage/DEBIAN"
    cat > "$stage/DEBIAN/control" <<CTL
Package: qdm
Version: $ver
Architecture: $deba
Maintainer: Ebrahim Hamidi Mehr <ebrahimhamidimehr1@gmail.com>
Section: net
Priority: optional
Homepage: https://github.com/EbrahimHamidiDev/Q-DownloadManager
Depends: libc6, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67, libfontconfig1, libx11-6, libice6, libsm6
Recommends: ffmpeg, libsecret-tools
Installed-Size: $(du -sk "$stage" | cut -f1)
Description: QDM - Q Download Manager
 Fast multi-connection download manager with browser integration,
 queues and scheduler, video and torrent downloads, 15 themes.
CTL
    printf '#!/bin/sh\nupdate-desktop-database -q /usr/share/applications 2>/dev/null || true\ngtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true\nexit 0\n' > "$stage/DEBIAN/postinst"
    cp "$stage/DEBIAN/postinst" "$stage/DEBIAN/postrm"; chmod 755 "$stage/DEBIAN/postinst" "$stage/DEBIAN/postrm"
    dpkg-deb --root-owner-group -Zxz --build "$stage" "$out/qdm_${ver}_${deba}.deb" >/dev/null
    rm -rf "$stage/DEBIAN"
  fi
  if command -v rpmbuild >/dev/null 2>&1; then
    local top="$out/rpmtop-$arch"; rm -rf "$top"; mkdir -p "$top/SPECS" "$top/RPMS"
    cat > "$top/SPECS/qdm.spec" <<SPEC
Name: qdm
Version: $(echo "$ver" | tr '-' '~')
Release: 1
Summary: QDM - Q Download Manager
License: MIT
URL: https://github.com/EbrahimHamidiDev/Q-DownloadManager
AutoReqProv: no
Requires: fontconfig, libX11
%description
Fast multi-connection download manager with browser integration, queues and scheduler, video and torrent downloads.
%install
cp -a $stage/. %{buildroot}/
%files
/opt/qdm
/usr/bin/qdm
/usr/share/applications/qdm.desktop
/usr/share/icons/hicolor/256x256/apps/qdm.png
%post
update-desktop-database -q /usr/share/applications 2>/dev/null || true
%postun
update-desktop-database -q /usr/share/applications 2>/dev/null || true
SPEC
    rpmbuild -bb --quiet --target "$rpma" --define "_topdir $top" --define "_build_id_links none" --define "__strip /bin/true" --define "_binary_payload w9.xzdio" "$top/SPECS/qdm.spec" >/dev/null 2>&1 || echo "rpm build failed for $arch"
    find "$top/RPMS" -name '*.rpm' -exec cp {} "$out/QDM-$ver-linux-$rpma.rpm" \;
    rm -rf "$top"
  fi
  rm -rf "$stage"
}

linux() {
  for arch in x64 arm64; do
    local d="$out/QDM-$ver-linux-$arch"
    publish "linux-$arch" "$d"
    cp "$root/packaging/linux/qdm.desktop" "$d/"
    cp "$root/src/QDM.Desktop/Assets/qdm256.png" "$d/qdm.png"
    cp "$root/LICENSE" "$d/" 2>/dev/null || true
    chmod +x "$d/QDM"
    cp "$root/packaging/linux/install.sh" "$d/"; chmod +x "$d/install.sh"
    tar -C "$out" -czf "$out/QDM-$ver-linux-$arch.tar.gz" "QDM-$ver-linux-$arch"
    linux_pkg "$d" "$arch"
    if command -v appimagetool >/dev/null 2>&1; then
      local app="$out/AppDir-$arch"; rm -rf "$app"; mkdir -p "$app/usr/bin"
      cp -a "$d/." "$app/usr/bin/"
      cp "$root/packaging/linux/qdm.desktop" "$app/qdm.desktop"
      cp "$root/src/QDM.Desktop/Assets/qdm256.png" "$app/qdm.png"
      printf '#!/bin/sh\nexec "$(dirname "$(readlink -f "$0")")/usr/bin/QDM" "$@"\n' > "$app/AppRun"; chmod +x "$app/AppRun"
      local a; [ "$arch" = x64 ] && a=x86_64 || a=aarch64
      ARCH=$a appimagetool "$app" "$out/QDM-$ver-$a.AppImage"
      rm -rf "$app"
    fi
    rm -rf "$d"
  done
}

macos() {
  for arch in arm64 x64; do
    local pub="$out/pub-osx-$arch" app="$out/QDM-$ver-macos-$arch/QDM.app"
    publish "osx-$arch" "$pub"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp -a "$pub/." "$app/Contents/MacOS/"
    sed "s/@VERSION@/$ver/g" "$root/packaging/macos/Info.plist" > "$app/Contents/Info.plist"
    if command -v iconutil >/dev/null 2>&1 && command -v sips >/dev/null 2>&1; then
      local set="$out/qdm.iconset"; mkdir -p "$set"
      for s in 16 32 128 256; do sips -z $s $s "$root/src/QDM.Desktop/Assets/qdm256.png" --out "$set/icon_${s}x${s}.png" >/dev/null; done
      iconutil -c icns "$set" -o "$app/Contents/Resources/qdm.icns"; rm -rf "$set"
    fi
    chmod +x "$app/Contents/MacOS/QDM"
    if [ -n "${QDM_MAC_IDENTITY:-}" ]; then
      codesign --force --deep --options runtime --timestamp --entitlements "$root/packaging/macos/entitlements.plist" --sign "$QDM_MAC_IDENTITY" "$app"
    fi
    (cd "$out/QDM-$ver-macos-$arch" && zip -qry "$out/QDM-$ver-macos-$arch.zip" QDM.app)
    tar -C "$out/QDM-$ver-macos-$arch" -czf "$out/QDM-$ver-macos-$arch.tar.gz" QDM.app
    if ! command -v hdiutil >/dev/null 2>&1 && command -v genisoimage >/dev/null 2>&1; then
      # no macOS here: ISO image with Rock Ridge (keeps the executable bits), which macOS mounts like a DMG; CI on macOS makes a real UDZO DMG
      ln -s /Applications "$out/QDM-$ver-macos-$arch/Applications"
      genisoimage -quiet -V "QDM $ver" -D -R -no-pad -o "$out/QDM-$ver-macos-$arch.dmg" "$out/QDM-$ver-macos-$arch"
    fi
    if command -v hdiutil >/dev/null 2>&1; then
      ln -s /Applications "$out/QDM-$ver-macos-$arch/Applications"
      hdiutil create -volname "QDM $ver" -srcfolder "$out/QDM-$ver-macos-$arch" -ov -format UDZO "$out/QDM-$ver-macos-$arch.dmg"
      if [ -n "${QDM_MAC_IDENTITY:-}" ] && [ -n "${QDM_NOTARY_PROFILE:-}" ]; then
        codesign --sign "$QDM_MAC_IDENTITY" --timestamp "$out/QDM-$ver-macos-$arch.dmg"
        xcrun notarytool submit "$out/QDM-$ver-macos-$arch.dmg" --keychain-profile "$QDM_NOTARY_PROFILE" --wait
        xcrun stapler staple "$out/QDM-$ver-macos-$arch.dmg"
      fi
    fi
    rm -rf "$pub" "$out/QDM-$ver-macos-$arch"
  done
}

case "$what" in
  linux) linux ;;
  macos) macos ;;
  all) linux; macos ;;
  *) echo "usage: build-unix.sh [version] [linux|macos|all]"; exit 1 ;;
esac
(cd "$out" && sha256sum QDM-* qdm_* 2>/dev/null > SHA256SUMS-unix.txt || shasum -a 256 QDM-* qdm_* > SHA256SUMS-unix.txt)
echo "QDM $ver for Linux / macOS:"; ls -la "$out"
