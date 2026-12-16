# Replaces the OWNER placeholder with your GitHub username in all docs and manifests.
# Usage: ./scripts/set-owner.ps1 -Owner yourname
param([Parameter(Mandatory)][string]$Owner)
$root = Split-Path $PSScriptRoot
Get-ChildItem $root -Recurse -File -Include *.md,*.json,*.yaml |
  Where-Object { $_.FullName -notmatch '\\(out|\.git)\\' } |
  ForEach-Object {
    $t = Get-Content $_.FullName -Raw
    if ($t -match 'OWNER') { ($t -replace 'OWNER/REPO', "$Owner/QDM" -replace 'OWNER', $Owner) | Set-Content $_.FullName -NoNewline -Encoding utf8; Write-Host "updated $($_.Name)" }
  }
