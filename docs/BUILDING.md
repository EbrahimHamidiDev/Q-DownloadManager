# Building and releasing QDM

## 1. Prerequisites (Windows)
- .NET 10 SDK — `dotnet --version` should print 10.x (QDM 1.2 moved from .NET 8, whose support ended on 2026-11-10)
- NSIS 3 with `makensis` on PATH (installer only)
- PowerShell 5.1 or 7+

## 2. Development build
```powershell
dotnet build src/QDM/QDM.csproj -c Debug
dotnet run   --project src/QDM/QDM.csproj
```
Tip: create an empty file named `portable` next to the built `QDM.exe` so your test data stays in
`bin\...\Data` instead of `%APPDATA%\QDM`.

## 3. Release build
```powershell
./build.ps1
```
The script:
1. `dotnet publish -c Release -r win-x64 --self-contained true -p:DebugType=None -o out/publish`
2. Assembles the extension into `out/extensions/chromium` and `out/extensions/firefox` (same as `extension/build.sh`)
3. Runs `makensis -DSRC=out/publish -DEXT=out/extensions installer/QDM.nsi` → `QDM-Setup-x.y.z.exe`
4. Copies `out/publish` + `Extensions` + an empty `portable` marker into `QDM-Portable` and zips it
5. Zips the extension folders and writes `SHA256SUMS.txt`

All outputs go to `out/release` and are ignored by git. The version is read from `QDM.csproj`.

## 4. Versioning
Bump the version in **all** of these places (Semantic Versioning, e.g. 1.0.1):

| File | Field |
|---|---|
| `src/QDM/QDM.csproj` | `Version`, `AssemblyVersion`, `FileVersion` |
| `src/QDM.Desktop/QDM.Desktop.csproj`, `src/Directory.Build.props` | `Version` (Linux / macOS app; build-unix.sh also passes it) |
| `installer/QDM.nsi` | `!define VERSION` |
| `extension/chromium/manifest.json`, `extension/firefox/manifest.json` | `"version"` |

## 5. Publishing a GitHub Release
1. Update `CHANGELOG.md`, commit, then tag:
   ```bash
   git tag -a v1.0.1 -m "QDM 1.0.1"
   git push origin v1.0.1
   ```
2. Create a release from the tag and attach:
   `QDM-Setup-1.0.1.exe`, `QDM-Portable-1.0.1.zip`, `QDM-Browser-Extension-1.0.1.zip`, `SHA256SUMS.txt`
3. Update the update feed (`update.json`, see below) **after** the files are online.

## 6. In-app update feed
QDM reads a JSON file over HTTPS (default URL in `AppSettings.UpdateUrl`). An update is installed only
when the URL is https and the SHA-256 matches:
```json
{
  "version": "1.0.1",
  "url": "https://github.com/EbrahimHamidiDev/Q-DownloadManager/releases/download/v1.0.1/QDM-Setup-1.0.1.exe",
  "sha256": "<64-hex SHA-256 of the installer>",
  "notes": "Short release notes"
}
```

## 7. Code signing (recommended)
Unsigned installers trigger SmartScreen. With a certificate:
```powershell
signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f cert.pfx /p $env:CERT_PASS out\publish\QDM.exe
signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f cert.pfx /p $env:CERT_PASS QDM-Setup-1.0.1.exe
```
Keep `cert.pfx` and its password out of the repository (GitHub Actions secrets if automated).

## 8. Optional: GitHub Actions
A `windows-latest` workflow triggered on `v*` tags can run `build.ps1` and upload the four files to the
release automatically (`softprops/action-gh-release`).


## Source layout (since 1.2)
| Project | Target | What it holds |
|---|---|---|
| `src/QDM.Core` | net10.0 | Download engine: HTTP/FTP/video/torrent, queues, scheduler, settings, browser bridge, texts (Loc) |
| `src/QDM.Platform.Abstractions` | net10.0 | Interfaces for everything system-specific (secrets, autostart, scheduled starts, power, proxy, tools, antivirus, updates) |
| `src/QDM.Platform.Windows` | net10.0-windows | DPAPI, registry, Task Scheduler, Explorer, Defender, NSIS update (same behaviour as 1.1) |
| `src/QDM.Platform.Unix` | net10.0 | Linux (Secret Service, ~/.config/autostart, systemd user timers, xdg-open, systemd-inhibit) and macOS (Keychain, LaunchAgents, open -R, caffeinate) |
| `src/QDM` | net10.0-windows | Windows app (WPF), unchanged UI; builds `QDM.exe` and the installer |
| `src/QDM.Desktop` | net10.0 | Linux / macOS app (Avalonia 12) |
| `tests/QDM.Core.SmokeTest` | net10.0 | Headless real download, run by CI on all three systems |

The engine finds the UI through `CoreHost` (dispatcher, notifications, dialogs) and the system through `CoreHost.Platform`.

## Linux and macOS
Requirements: .NET 10 SDK; for an AppImage `appimagetool` on PATH; for a DMG a Mac (hdiutil).
```bash
./build-unix.sh            # version from src/QDM/QDM.csproj, Linux + macOS
./build-unix.sh 1.2.0 linux
./build-unix.sh 1.2.0 macos
```
Output in `out/unix` (run it after `build.ps1`, which empties `out/`). Linux: `QDM-<ver>-linux-x64.tar.gz`,
`-linux-arm64.tar.gz` (+ AppImage). macOS: `QDM-<ver>-macos-arm64.zip` / `-x64.zip` (+ DMG on a Mac).

Data folder: Linux `~/.config/QDM`, macOS `~/Library/Application Support/QDM`, Windows `%APPDATA%\QDM` (unchanged).

macOS signing (optional): set `QDM_MAC_IDENTITY` ("Developer ID Application: ...") and `QDM_NOTARY_PROFILE`
(a `notarytool store-credentials` profile). Without them the app is unsigned and macOS asks the user to allow it
(right-click › Open, or System Settings › Privacy & Security › Open Anyway).

CI: `.github/workflows/desktop.yml` (separate from `release.yml`) runs the smoke test on Ubuntu, macOS and Windows,
builds Linux and macOS, and on a `v*` tag adds the files to the same GitHub Release. Secrets for macOS signing:
`MAC_CERT_P12_BASE64`, `MAC_CERT_PASS`, `MAC_SIGN_IDENTITY`, and for notarization `APPLE_ID`, `APPLE_TEAM_ID`, `APPLE_APP_PASSWORD`.

What the Linux / macOS app has in 1.2.0: download list, Add URL, download window with Hide, tray / menu bar menu
with hidden downloads, settings (language, theme, folder, connections, speed limit, autostart, keep awake, browser
bridge), browser extension (same local bridge, no Native Messaging needed), video downloads (best quality),
scheduled queues (run from the existing settings). Not yet: queue manager window, grabber, batch, video format picker,
torrent window, the 14 themes.
