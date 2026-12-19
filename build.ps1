# Builds QDM: app, browser extensions, installer, portable zip and checksums.
# Requirements: .NET 10 SDK, NSIS 3 (makensis in PATH). Output: out/release
#
#   ./build.ps1                    version comes from src/QDM/QDM.csproj <Version>
#   ./build.ps1 -Version 1.2.0     override (GitHub Actions passes the tag, e.g. v1.2.0)
#
# NSIS needs two forms of the version:
#   VERSION   1.1.0     shown to users, used in file names (QDM-Setup-1.1.0.exe)
#   VERSION4  1.1.0.0   numeric X.X.X.X required by VIProductVersion
param([string]$Version = "")

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$csproj = Join-Path $root "src/QDM/QDM.csproj"

# ---------------------------------------------------------------- version
if (-not $Version) {
  $node = Select-Xml -Path $csproj -XPath "//Version" | Select-Object -First 1
  if (-not $node) { throw "No <Version> in $csproj" }
  $Version = $node.Node.InnerText
}
$Version = $Version.Trim().TrimStart("v", "V")
if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?(?:-[0-9A-Za-z.-]+)?$') {
  throw "Invalid version '$Version'. Use 1.2.3, 1.2.3.4 or 1.2.3-beta.1"
}
$Version4 = "{0}.{1}.{2}.{3}" -f $Matches[1], $Matches[2], $Matches[3], ($(if ($Matches[4]) { $Matches[4] } else { "0" }))
Write-Host "QDM version $Version (file version $Version4)"

$out = Join-Path $root "out"
$rel = Join-Path $out "release"
$publish = Join-Path $out "publish"
$extOut = Join-Path $out "extensions"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $rel | Out-Null

# ---------------------------------------------------------------- app
# the same version goes into QDM.exe, so the installer, the exe and the in-app updater always agree
$publishArgs = @(
  "publish", $csproj, "-c", "Release", "-r", "win-x64", "--self-contained", "true",
  "-p:DebugType=None", "-p:EnableWindowsTargeting=true",
  "-p:Version=$Version", "-p:AssemblyVersion=$Version4", "-p:FileVersion=$Version4",
  "-o", $publish
)
& dotnet @publishArgs
if ($LASTEXITCODE) { throw "dotnet publish failed" }

# Optional code signing: set QDM_CERT_PFX (path) and QDM_CERT_PASS. Skipped when not set.
function Sign($file) {
  if (-not $env:QDM_CERT_PFX) { return }
  & signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $env:QDM_CERT_PFX /p $env:QDM_CERT_PASS $file
  if ($LASTEXITCODE) { throw "signing failed: $file" }
}
Sign (Join-Path $publish "QDM.exe")

# ---------------------------------------------------------------- browser extensions
foreach ($b in "chromium", "firefox") {
  $d = Join-Path $extOut $b
  New-Item -ItemType Directory -Force $d | Out-Null
  Copy-Item (Join-Path $root "extension/common/*") $d -Recurse -Force
  Copy-Item (Join-Path $root "extension/$b/manifest.json") $d -Force
}
Compress-Archive -Path (Join-Path $extOut "*") -DestinationPath (Join-Path $rel "QDM-Browser-Extension-$Version.zip") -Force

# ---------------------------------------------------------------- installer
# Every -D argument is one quoted string. Written as -DVERSION=$ver PowerShell passes the
# text "$ver" unexpanded, which is what produced: unknown variable "ver" / invalid VIProductVersion.
$nsisArgs = @(
  "-DVERSION=$Version",
  "-DVERSION4=$Version4",
  "-DSRC=$publish",
  "-DEXT=$extOut",
  "QDM.nsi"
)
Push-Location (Join-Path $root "installer")
try {
  & makensis @nsisArgs
  if ($LASTEXITCODE) { throw "makensis failed" }
  $setup = "QDM-Setup-$Version.exe"
  Sign $setup
  Move-Item $setup $rel -Force
}
finally { Pop-Location }

# ---------------------------------------------------------------- portable
$p = Join-Path $out "portable/QDM-Portable"
New-Item -ItemType Directory -Force $p | Out-Null
Copy-Item (Join-Path $publish "*") $p -Recurse -Force
Copy-Item $extOut (Join-Path $p "Extensions") -Recurse -Force
Copy-Item (Join-Path $root "installer/qdm.ico") $p -Force
Set-Content (Join-Path $p "portable") "QDM portable mode: settings and download list are kept in the Data folder next to QDM.exe." -Encoding ascii
Compress-Archive -Path (Join-Path $out "portable/QDM-Portable") -DestinationPath (Join-Path $rel "QDM-Portable-$Version.zip") -Force

# ---------------------------------------------------------------- checksums
Get-ChildItem $rel -File | Where-Object Name -ne "SHA256SUMS.txt" | Get-FileHash -Algorithm SHA256 |
  ForEach-Object { "{0}  {1}" -f $_.Hash.ToLower(), (Split-Path $_.Path -Leaf) } |
  Set-Content (Join-Path $rel "SHA256SUMS.txt") -Encoding ascii
Write-Host "Done: $rel"
