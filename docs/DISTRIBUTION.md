# Distribution: GitHub Releases, WinGet, Scoop

Run `./scripts/set-owner.ps1 -Owner <your GitHub username>` once to fill in the OWNER placeholder everywhere.

## 1. GitHub Releases (every version)
`git tag -a v1.0.1 -m "QDM 1.0.1" && git push origin v1.0.1` → the **Release** workflow builds
Setup, Portable, Extension and `SHA256SUMS.txt` and publishes the release.

## 2. WinGet
**First version (manual, once):**
1. Publish the v1.2.0 release so the installer URL in `manifests/winget/1.2.0/` works.
2. Install the tool: `winget install Microsoft.WingetCreate`
3. Validate locally: `winget validate manifests\winget\1.1.0` and test `winget install --manifest manifests\winget\1.1.0`
4. Submit: `wingetcreate submit manifests\winget\1.1.0 --token <GitHub PAT>`
   (or fork `microsoft/winget-pkgs`, copy the three files to
   `manifests/e/EbrahimHamidiMehr/QDM/1.2.0/` and open a pull request).
5. Wait for the automated checks and a moderator review. Then users run `winget install EbrahimHamidiMehr.QDM` or `winget install qdm`.

**Later versions (automatic):** create a classic PAT with `public_repo` scope, save it as secret
`WINGET_TOKEN`, and set repository variable `WINGET_ENABLED` = `true`. Each tag then opens the winget PR for you.

> Unsigned installers can be flagged by the winget antivirus checks; a reviewer may ask questions. Signing helps.

## 3. Scoop
This repository is also a Scoop bucket (`bucket/qdm.json`, portable build; data persists in `Data`).
```
scoop bucket add qdm https://github.com/EbrahimHamidiDev/Q-DownloadManager
scoop install qdm/qdm
```
The Release workflow updates version and hash in `bucket/qdm.json` after each release.
Later you can also propose it to the official `ScoopInstaller/Extras` bucket.

## 4. SHA-256
Every release carries `SHA256SUMS.txt`. Verify: `Get-FileHash QDM-Setup-1.0.1.exe -Algorithm SHA256`.

## 5. Signing (when you have a certificate)
Always sign with the **same publisher name** so SmartScreen reputation carries over between versions.
- Local: set `QDM_CERT_PFX` and `QDM_CERT_PASS`, then `./build.ps1` signs `QDM.exe` and the installer.
- CI: secrets `CERT_PFX_BASE64` (base64 of the .pfx) and `CERT_PASS`.
  Cloud/HSM certificates (Azure Artifact Signing, SSL.com eSigner) need their own signing step instead of the .pfx.
Never commit the certificate.
