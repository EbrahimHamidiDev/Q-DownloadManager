# Changelog

## [1.2.0] - 2026-12-18
- Download window: new "Hide" button in the title bar. The window goes away, the download keeps going.
- One QDM icon in the notification area shows hidden downloads: total progress bar (green running, amber paused, red error), count badge and a live tooltip
- Tray menu: new "Hidden downloads" section (up to 3 rows, the rest in a scrolling submenu); click a row to bring its window back where it was
- Taskbar button shows overall progress
- Settings: open new download windows hidden; show progress on the icon and taskbar; keep the computer awake while downloading
- Runtime: .NET 10 LTS (.NET 8 support ended on 2026-11-10)
- Engine split into QDM.Core and QDM.Platform.* for the coming Linux and macOS versions (no change in behaviour on Windows)

## [1.1.0] - 2026-12-17
- Video: fixed downloads stuck on "Connecting" (no progress from yt-dlp); live status while installing/reading/merging
- Video: auto-installs Deno for YouTube, self-updates yt-dlp, readable errors with fixes, "audio only (original)"
- VPN/anti-filter support: Windows proxy, PAC and local VPN ports (v2rayN, Nekoray, Hiddify, Clash, v2rayA) detected automatically; IPv4-only option; "Find my VPN" button
- 70+ video sites routed to the video window (Instagram, TikTok, X, Facebook, Threads, Reddit, Twitch, Kick, SoundCloud, Aparat…)
- Torrent downloads (MonoTorrent): magnet, .torrent URL/file, file selection, resume, seeding options; toolbar button next to Add URL, Ctrl+T
- Browser extension 1.1: floating media panel, video/audio/HLS/DASH detection, right-click for links/selected links/images/media, send to queue, magnet links
- Drag several finished files out of the list at once
- Installer: upgrades in place and keeps the download list and settings; optional clean start

## [1.0.0] - 2026-12-16
First public release.
- Multi-segment download engine (HTTP/HTTPS/FTP/FTPS), resume, auto-reconnect
- Queue Manager with schedules, categories, duplicate detection
- Chrome / Edge / Firefox extension with paired local bridge
- Video downloads via yt-dlp, site grabber, batch downloads
- IDM-style progress window, 14 themes, English and Persian (RTL)
- Installer and portable builds
