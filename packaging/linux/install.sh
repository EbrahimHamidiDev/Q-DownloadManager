#!/bin/sh
# Installs QDM from this folder like a normal app. Run:  ./install.sh   (or: sudo ./install.sh for all users)
# Uninstall:  ./install.sh --uninstall
set -e
here="$(cd "$(dirname "$0")" && pwd)"
if [ "$(id -u)" = 0 ]; then opt=/opt/qdm; bin=/usr/local/bin; apps=/usr/share/applications; icons=/usr/share/icons/hicolor
else opt="$HOME/.local/opt/qdm"; bin="$HOME/.local/bin"; apps="$HOME/.local/share/applications"; icons="$HOME/.local/share/icons/hicolor"; fi
if [ "$1" = "--uninstall" ]; then
  rm -rf "$opt" "$bin/qdm" "$apps/qdm.desktop" "$icons/256x256/apps/qdm.png"
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$apps" 2>/dev/null || true
  echo "QDM removed (your downloads and settings in ~/.config/QDM are kept)."; exit 0
fi
mkdir -p "$opt" "$bin" "$apps" "$icons/256x256/apps"
cp -a "$here/." "$opt/"
chmod +x "$opt/QDM"
ln -sf "$opt/QDM" "$bin/qdm"
sed "s#^Exec=.*#Exec=$opt/QDM %u#" "$here/qdm.desktop" > "$apps/qdm.desktop"
cp "$here/qdm.png" "$icons/256x256/apps/qdm.png"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$apps" 2>/dev/null || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q "$icons" 2>/dev/null || true
command -v xdg-mime >/dev/null 2>&1 && { xdg-mime default qdm.desktop x-scheme-handler/qdm; xdg-mime default qdm.desktop x-scheme-handler/magnet; } 2>/dev/null || true
echo "QDM installed. Open it from your applications menu, or run: qdm"
