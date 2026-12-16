# Builds QDM on Windows: app, browser extensions, installer, portable zip and checksums.
# Requirements: .NET 8 SDK, NSIS 3 (makensis in PATH). Output: out\release
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
[xml]$proj = Get-Content "$root\src\QDM\QDM.csproj"
$ver = $proj.Project.PropertyGroup.Version | Select-Object -First 1
$out = "$root\out"; $rel = "$out\release"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $rel | Out-Null

dotnet publish "$root\src\QDM\QDM.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=None -o "$out\publish"
if ($LASTEXITCODE) { throw "dotnet publish failed" }

# Optional code signing: set QDM_CERT_PFX (path) and QDM_CERT_PASS. Skipped when not set.
function Sign($file) {
  if (-not $env:QDM_CERT_PFX) { return }
  signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $env:QDM_CERT_PFX /p $env:QDM_CERT_PASS $file
  if ($LASTEXITCODE) { throw "signing failed: $file" }
}
Sign "$out\publish\QDM.exe"

foreach ($b in "chromium","firefox") {
  $d = "$out\extensions\$b"; New-Item -ItemType Directory -Force $d | Out-Null
  Copy-Item "$root\extension\common\*" $d -Recurse -Force
  Copy-Item "$root\extension\$b\manifest.json" $d -Force
}
Compress-Archive "$out\extensions\*" "$rel\QDM-Browser-Extension-$ver.zip" -Force

Push-Location "$root\installer"
makensis -DVERSION=$ver -DSRC="$out\publish" -DEXT="$out\extensions" QDM.nsi
if ($LASTEXITCODE) { Pop-Location; throw "makensis failed" }
Sign "QDM-Setup-$ver.exe"
Move-Item "QDM-Setup-$ver.exe" $rel -Force
Pop-Location

$p = "$out\portable\QDM-Portable"; New-Item -ItemType Directory -Force $p | Out-Null
Copy-Item "$out\publish\*" $p -Recurse -Force
Copy-Item "$out\extensions" "$p\Extensions" -Recurse -Force
Copy-Item "$root\installer\qdm.ico" $p -Force
New-Item -ItemType File "$p\portable" -Force | Out-Null
Compress-Archive "$out\portable\QDM-Portable" "$rel\QDM-Portable-$ver.zip" -Force

Get-ChildItem $rel -File | Get-FileHash -Algorithm SHA256 |
  ForEach-Object { "{0}  {1}" -f $_.Hash.ToLower(), (Split-Path $_.Path -Leaf) } |
  Set-Content "$rel\SHA256SUMS.txt" -Encoding ascii
Write-Host "Done: $rel"
