#!/bin/sh
# Assembles the Chromium (Chrome/Edge) and Firefox extension folders from common/ sources.
cd "$(dirname "$0")"
for b in chromium firefox; do mkdir -p dist/$b && cp -r common/* dist/$b/ && cp $b/manifest.json dist/$b/; done
(cd dist/firefox && zip -qr ../qdm-firefox-unsigned.xpi .)
(cd dist/chromium && zip -qr ../qdm-chromium.zip .)
echo done
