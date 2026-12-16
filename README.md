
<p align="center">
  <img src="src/QDM/Assets/qdm256.png" width="112" alt="QDM Logo">
</p>

<h1 align="center">🚀 QDM — Q Download Manager</h1>

<p align="center">
  <strong>A fast, powerful, and modern download manager for Windows.</strong>
  <br>
  Designed for speed, reliability, and a smooth downloading experience.
  <br><br>
  🤖 <strong>Developed with the assistance of AI tools.</strong>
</p>

<p align="center">
  <a href="README.md">🇬🇧 English</a> |
  <a href="README.fa.md">🇮🇷 فارسی</a>
</p>

<p align="center">
  <img src="https://img.shields.io/github/v/release/OWNER/REPO?style=for-the-badge&color=2563EB&label=Latest%20Release" alt="Latest Release">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?style=for-the-badge" alt="Windows">
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge" alt=".NET 8">
  <img src="https://img.shields.io/badge/License-MIT-16A34A?style=for-the-badge" alt="MIT License">
</p>

<p align="center">
  <a href="../../releases/latest">📥 Download Latest Version</a>
  &nbsp; • &nbsp;
  <a href="../../issues">🐛 Report a Bug</a>
  &nbsp; • &nbsp;
  <a href="../../releases">📋 Release History</a>
</p>

---

## ✨ About QDM

**QDM (Q Download Manager)** is a modern, feature-rich download manager built for Windows using WPF and .NET 8.

It combines an efficient multi-connection download engine, intelligent queue management, browser integration, media downloading, and a customizable interface in one desktop application.

Whether you're downloading large files, videos, documents, or multiple files simultaneously, QDM is designed to make the process faster, easier, and more reliable.

---

## 🖼️ Screenshots

<p align="center">
  <strong>🏠 Main Window</strong>
</p>

<p align="center">
  <img src="docs/screenshots/main-midnight.png" width="90%" alt="QDM Main Window">
</p>

<table>
  <tr>
    <td width="50%" align="center">
      <strong>⚡ Download Progress</strong>
      <br><br>
      <img src="docs/screenshots/progress.png" width="100%" alt="Download Progress">
    </td>
    <td width="50%" align="center">
      <strong>🕹️ Classic Download Progress</strong>
      <br><br>
      <img src="docs/screenshots/progress-classic.png" width="100%" alt="Classic Download Progress">
    </td>
  </tr>
</table>

<table>
  <tr>
    <td width="50%" align="center">
      <strong>➕ Add Download</strong>
      <br><br>
      <img src="docs/screenshots/add-url.png" width="100%" alt="Add Download">
    </td>
    <td width="50%" align="center">
      <strong>🎨 Themes & Appearance</strong>
      <br><br>
      <img src="docs/screenshots/settings-themes.png" width="100%" alt="Themes and Appearance">
    </td>
  </tr>
</table>

---

## 🚀 Features

### ⚡ Download Engine

- Multi-segment downloading with dynamic re-splitting.
- Up to **32 connections per file**.
- Pause and resume downloads, even after restarting the application.
- Automatic reconnection with intelligent retry delays.
- Adaptive connection management for HTTP 429 and 503 responses.
- Disk-space verification before downloading.
- Atomic file saving to help prevent incomplete files.
- HTTP, HTTPS, FTP, and FTPS support.
- Global and per-download speed limits.
- Download quotas based on configurable time windows.

### 📂 Download Organization

- Automatic file categorization:
  - 🎬 Videos
  - 🎵 Music
  - 📄 Documents
  - 📦 Compressed Files
  - 💻 Programs
  - 🖼️ Images
- Editable download categories.
- Unlimited download queues.
- Strict sequential downloading.
- Configurable parallel downloads for each queue.
- Scheduled queue start and stop.
- Windows Task Scheduler integration, including when QDM is closed.
- Duplicate download detection.
- Search, filtering, and sorting by any column.
- Drag completed files directly into File Explorer or other applications.

### 🌐 Browser Integration

- Browser extension support for:
  - Google Chrome
  - Microsoft Edge
  - Mozilla Firefox
- Manifest V3 architecture.
- Secure local communication bridge with token-based pairing.
- Clipboard monitoring.
- Drag-and-drop download links.
- Custom `qdm://` protocol.
- Command-line support.
- Refresh expired download links directly from the browser without losing existing progress.

### 🎬 Video & Media Downloads

- Download videos from YouTube and over 1,000 supported websites through `yt-dlp`.
- Automatic download of `yt-dlp` when required.
- FFmpeg integration for HD video and audio merging.
- Automatic retrieval of FFmpeg when needed.
- Site Grabber for collecting downloadable links.
- Batch downloading with support for:
  - Numbered file patterns such as `file[001-120].jpg`
  - Numeric ranges
  - Pasted URL lists

### 🛡️ Security & Reliability

- Antivirus scanning after downloads.
- MD5, SHA-1, and SHA-256 checksum verification.
- Site and proxy passwords encrypted using Windows DPAPI.
- SHA-256 verification for updates.
- Authenticode signature verification when available.
- Proxy support:
  - System Proxy
  - HTTP / HTTPS
  - SOCKS5
- Automatic proxy detection.
- Built-in proxy connection testing.

### 🎨 User Interface & Experience

- English and Persian language support.
- Full right-to-left layout for Persian.
- Vazirmatn font for Persian and Inter for Latin text.
- **14 built-in themes.**
- Custom accent colors.
- Midnight theme enabled by default.
- Advanced download progress window featuring:
  - Real-time speed graph.
  - Download segment visualization.
  - Connection status table.
- Automatic system actions after downloads:
  - Shut down
  - Sleep
  - Hibernate
- Cancelable countdown before system actions.
- System tray integration.
- Desktop toast notifications.
- Built-in log viewer.

---

## 💻 System Requirements

| Component | Requirement |
|:---|:---|
| Operating System | Windows 10 (1809+) / Windows 11 |
| Architecture | x64 |
| Framework | .NET 8 |
| Runtime | Not required for official self-contained releases |
| Optional Tools | yt-dlp and FFmpeg (downloaded automatically when needed) |

**Building from source requires:**

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [NSIS 3](https://nsis.sourceforge.io/) — required only for building the installer.

---

## 📥 Installation

### Option 1 — WinGet

```powershell
winget install EbrahimHamidiMehr.QDM
```

### Option 2 — Scoop

```powershell
scoop bucket add qdm https://github.com/OWNER/QDM
scoop install qdm/qdm
```

### Option 3 — Manual Installation

1. Visit the [Latest Releases](../../releases/latest) page.
2. Download the package you need.
3. Follow the instructions below.

| Package | Description |
|:---|:---|
| `QDM-Setup-x.y.z.exe` | Standard installer. Installs per-user without requiring administrator privileges. |
| `QDM-Portable-x.y.z.zip` | Portable version. Extract and run `QDM.exe`. Settings are stored in the adjacent `Data` folder. |
| `QDM-Browser-Extension-x.y.z.zip` | Browser extension for Chrome, Edge, and Firefox. |
| `SHA256SUMS.txt` | SHA-256 checksums for release files. |

> ⚠️ **Windows SmartScreen Notice**
>
> The installer is not currently code-signed, so Windows SmartScreen may display a warning when you run it.
>
> If you trust the source, select **More info → Run anyway**. For additional verification, compare the downloaded file's SHA-256 hash with `SHA256SUMS.txt`.

---

## 🧩 Browser Extension Setup

1. Open QDM and navigate to **Settings → Browser & Sites**.
2. Select your browser. QDM will open the extension folder and the browser's extension management page.

**Google Chrome / Microsoft Edge**

1. Enable **Developer mode** on the extensions page.
2. Select **Load unpacked**.
3. Choose the `chromium` folder inside the extracted extension directory.

**Mozilla Firefox**

1. Open `about:debugging#/runtime/this-firefox`.
2. Select **Load Temporary Add-on**.
3. Choose `firefox/manifest.json`.

4. The extension automatically pairs with QDM when it first connects.

---

## 🛠️ Building from Source

Clone the repository:

```powershell
git clone https://github.com/OWNER/REPO.git
cd REPO
```

Build the application, browser extensions, installer, and portable package:

```powershell
./build.ps1
```

Run the application directly without packaging:

```powershell
dotnet run --project src/QDM/QDM.csproj
```

For detailed instructions, see:

📖 [Build & Release Guide](docs/BUILDING.md)

---

## 📁 Project Structure

```text
QDM/
│
├── src/
│   └── QDM/
│       ├── Core/          # Download engine, queues, bridge, grabber,
│       │                  # themes, and localization
│       ├── Views/         # Application windows and interface
│       └── Assets/        # Icons, images, and fonts
│
├── extension/
│   ├── common/            # Shared extension source code
│   ├── chromium/          # Chrome and Edge manifests
│   └── firefox/           # Firefox manifest
│
├── installer/             # NSIS installer scripts and artwork
├── docs/                  # Documentation and screenshots
├── build.ps1              # Automated build script
├── LICENSE                # MIT License
└── README.md
```

---

## 💾 Data & Storage Locations

| Installation Type | Data Location |
|:---|:---|
| Installed | `%APPDATA%\QDM` |
| Portable | `Data\` next to `QDM.exe` |

The portable edition keeps its application data alongside the executable, making it easier to move or back up the entire application.

---

## 🤝 Contributing

Contributions, suggestions, bug reports, and pull requests are welcome!

If you encounter a problem:

1. Check the existing [Issues](../../issues).
2. Open a new issue if the problem has not been reported.
3. Include your Windows version and a clear description of the issue.
4. Attach the application log when possible:

   **Help → Log → `qdm.log`**

Every contribution helps make QDM better. ❤️

---

## 🙏 Acknowledgements

A special thank you to **[AB Download Manager](https://abdownloadmanager.com/)** for inspiring aspects of QDM's design.

QDM is an independent project, and this acknowledgment is intended to recognize design inspiration only.

We also acknowledge the developers and maintainers of the open-source technologies used by QDM, including:

- [.NET](https://dotnet.microsoft.com/)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp)
- [FFmpeg](https://ffmpeg.org/)
- [Inter Font](https://rsms.me/inter/)
- [Vazirmatn Font](https://github.com/rastikerdar/vazirmatn)

---
## ☕ Support QDM Development

Enjoying QDM? If you find this software useful, consider buying me a coffee to support its development! ❤️

Your support motivates me to keep improving QDM, adding new features, and growing the project.

<p align="center">   <strong>₿ Bitcoin (BTC)</strong>   <br>   <code>bc1qx6tcwg04xwe02quhj4nrltarh07a3e3h3vlakj</code>   <br><br>   <strong>🔺 Tron (TRC20)</strong>   <br>   <code>TZCFMEPqoKXRCBLYZnNMb2NQ9xssdPFBqz</code> </p>

<p align="center">   Thank you for your support! ❤️ </p>

---
## 📜 License

QDM is released under the **MIT License**.

See the [LICENSE](LICENSE) file for details.

Third-party components and their respective licenses:

| Component | License |
|:---|:---|
| Inter Font | SIL Open Font License 1.1 |
| Vazirmatn Font | SIL Open Font License 1.1 |
| .NET Runtime | MIT |
| yt-dlp | Unlicense |
| FFmpeg | LGPL / GPL (depending on build configuration) |

`yt-dlp` and FFmpeg are downloaded on demand and are not bundled with QDM.

---

<p align="center">
  <img src="src/QDM/Assets/qdm256.png" width="64" alt="QDM">
  <br><br>
  <strong>QDM — Download Smarter. Download Faster.</strong>
  <br>
  Built with ❤️ for Windows.
  <br><br>
  <a href="../../releases/latest">📥 Get QDM</a>
  &nbsp; • &nbsp;
  <a href="../../issues">💬 Get Support</a>
</p>
