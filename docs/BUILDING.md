# Building and releasing QDM

## 1. Prerequisites (Windows)
- .NET 8 SDK — `dotnet --version` should print 8.x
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
  "url": "https://github.com/OWNER/REPO/releases/download/v1.0.1/QDM-Setup-1.0.1.exe",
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
