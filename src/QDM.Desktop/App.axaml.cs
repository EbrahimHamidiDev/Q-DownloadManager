using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;
using QDM.Desktop.ViewModels;
using QDM.Desktop.Views;

namespace QDM.Desktop
{
    /// <summary>QDM for Linux and macOS: the shared QDM.Core engine with an Avalonia UI, tray / menu bar icon and browser bridge.</summary>
    public partial class App : Application
    {
        public static BrowserBridge Bridge { get; } = new BrowserBridge();
        public static MainWindow MainWin { get; private set; }
        static bool _exiting;
        public static bool Exiting => _exiting;
        static TrayIcon _tray;
        public static bool TrayAvailable => _tray != null && _tray.IsVisible;
        static IClassicDesktopStyleApplicationLifetime Desktop => Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (Desktop is { } d)
            {
                try { StartUp(d.Args ?? Array.Empty<string>()); }
                catch (Exception ex)
                {
                    Log.Error("Startup failed", ex);
                    try { File.WriteAllText(Path.Combine(Util.DataDir, "crash.txt"), $"QDM {Updater.Current}\n{Environment.OSVersion}\n{DateTime.Now:u}\n\n{ex}"); } catch { }
                    d.Shutdown(1);
                }
            }
            base.OnFrameworkInitializationCompleted();
        }

        void StartUp(string[] args)
        {
            // ---- connect the shared engine to this system and this UI
            CoreHost.Platform = QDM.Platform.Unix.UnixPlatform.Create(Util.DataDir, m => Log.Warn(m));
            CoreHost.Ui = new AvaloniaDispatcher();
            CoreHost.NotifyHandler = (t, m, e, click, item) => DownloadManager.Ui(() => ToastWindow.Show(t, m, e, click, item));
            CoreHost.ExitHandler = ExitApp;
            CoreHost.ShowMainHandler = ShowMain;
            CoreHost.ConfirmHandler = (msg, title) => Dialog.Confirm(msg, title, MainWin);
            CoreHost.PowerCountdownHandler = a => new CountdownWindow(a).Show();
            CoreHost.CategoryBrush = QTheme.ForCategory;
            DownloadManager.DetailViewsOpen = () => ProgressWindow.AnyOpen;

            bool firstRun = !File.Exists(Path.Combine(Util.DataDir, "settings.json"));
            Directory.CreateDirectory(Util.DataDir);
            CoreHost.Settings = Util.Load<AppSettings>("settings.json");
            var s = CoreHost.Settings;
            if (firstRun) { s.Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fa" ? "fa" : "en"; s.StartWithWindows = false; }
            if (s.Categories == null || s.Categories.Count == 0) s.Categories = AppSettings.CategoryDefaults();
            if (string.IsNullOrWhiteSpace(s.DefaultFolder) || !Path.IsPathRooted(s.DefaultFolder) || s.DefaultFolder.Contains('\\')) s.DefaultFolder = Util.DefaultDownloadFolder();
            Loc.SetLanguage(s.Language);
            Ui.Init();
            ThemeManager.Apply(s.Theme, s.AccentOverride);

            var m = new DownloadManager();
            m.ItemCompleted += i =>
            {
                if (i.OpenWhenDone) { i.OpenWhenDone = false; Util.OpenShell(i.FullPath); }
                if (s.ShowCompleteDialog) CoreHost.Notify(Loc.T("DownloadComplete"), i.FileName + (string.IsNullOrEmpty(i.ScanResult) ? "" : "\n" + i.ScanResult), false, () => Util.OpenShell(i.FullPath), i);
            };
            m.ItemFailed += i => { if (s.ShowCompleteDialog) CoreHost.Notify(Loc.T("st_Error"), i.FileName + "\n" + i.Error, true); };
            m.ItemStarted += i => { if (s.ShowProgressWindow) Dispatcher.UIThread.Post(() => ProgressWindow.ShowFor(i, false)); };

            Bridge.DownloadRequested += r => DownloadManager.Ui(() => OnBrowserDownload(r));
            Bridge.VideoRequested += r => DownloadManager.Ui(() => { if (SafeUrl(r?.pageUrl ?? r?.url)) VideoWindow.Open(r.pageUrl ?? r.url, r); });
            Bridge.LinksRequested += r => DownloadManager.Ui(() => GrabberWindow.Open(r));
            Bridge.QueueRequested += r => DownloadManager.Ui(() => AddToQueue(r));
            Bridge.TorrentRequested += r => DownloadManager.Ui(() => { if (r?.url != null && (TorrentEngine.IsMagnet(r.url) || SafeUrl(r.url))) { ShowMain(); TorrentWindow.Open(r.url); } });
            if (s.BrowserIntegration) Bridge.Start();

            SetupTray();
            Autostart.Apply(s.StartWithWindows);
            SingleInstance.Listen(a => Dispatcher.UIThread.Post(() => HandleArgs(a, true)), () => _exiting);

            MainWin = new MainWindow(new MainViewModel(m));
            if (Gallery.Requested) Gallery.Run();   // developer gallery of the shared UI (Infra/Gallery.cs)
            else if (!args.Any(a => a.Equals("/tray", StringComparison.OrdinalIgnoreCase)) || !TrayAvailable) MainWin.Show();
            Log.Info($"QDM {Updater.Current.ToString(3)} started on {CoreHost.Platform.Id}");
            HandleArgs(args);
            SystemTasks.Sync(m.Queues);
            _ = Updater.AutoCheckAsync();

            var keep = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            keep.Tick += (_, _) => UpdateTray();
            keep.Start();
            ProgressWindow.HiddenChanged += RebuildTrayMenu;
        }

        public static void ApplyLanguage(string lang)
        {
            CoreHost.Settings.Language = lang;
            Loc.SetLanguage(lang);
            MainWin?.Localize();
            RebuildTrayMenu();
        }

        /// <summary>Speed limiter changed outside the tray (main window switch / menu): refresh the tray menu's check.</summary>
        public static void RefreshTray() => RebuildTrayMenu();

        public static void ShowMain()
        {
            if (MainWin == null) return;
            Motion.AppVisible = true;
            DownloadManager.UiVisible = true;
            MainWin.Show();
            if (MainWin.WindowState == WindowState.Minimized) MainWin.WindowState = WindowState.Normal;
            MainWin.Activate();
        }

        public static bool SafeUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Any(char.IsControl)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            return (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeFtp) && !string.IsNullOrEmpty(u.Host);
        }

        /// <summary>Same rules as Windows: addresses are untrusted, only http/https/ftp, and the Add URL window confirms.</summary>
        public static void HandleArgs(string[] args, bool fromOther = false)
        {
            if (args == null) return;
            bool show = fromOther && args.Length == 0;
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i].Trim().Trim('"');
                if (a.Length == 0 || a.Length > 8192) continue;
                if (a.Equals("/show", StringComparison.OrdinalIgnoreCase)) show = true;
                else if (a.Equals("/tray", StringComparison.OrdinalIgnoreCase)) { }
                else if (a.StartsWith("/startqueue:", StringComparison.OrdinalIgnoreCase))
                {
                    var id = a.Substring(12);
                    var q = DownloadManager.Instance.Queues.FirstOrDefault(x => x.Id == id);
                    if (q != null && q.ScheduleEnabled && !q.Running)
                    {
                        q.LastStartFired = DateTime.Now;
                        DownloadManager.Instance.StartQueue(q);
                        CoreHost.Notify(Loc.T("Scheduler"), Loc.T("StartQueue") + ": " + q.Name);
                    }
                }
                else if (a.StartsWith("qdm:", StringComparison.OrdinalIgnoreCase))
                {
                    string url; try { url = Uri.UnescapeDataString(a.Substring(4).TrimStart('/')); } catch { url = null; }
                    if (url != null && System.Text.RegularExpressions.Regex.IsMatch(url, @"^(https?|ftp):/(?!/)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        url = url.Insert(url.IndexOf(':') + 2, "/");
                    if (url != null && TorrentEngine.IsMagnet(url)) TorrentWindow.Open(url);
                    else if (SafeUrl(url)) { if (TorrentWindow.IsTorrentAddress(url, null)) TorrentWindow.Open(url); else AddUrlWindow.Open(url); }
                }
                else if (TorrentEngine.IsMagnet(a)) TorrentWindow.Open(a);
                else if (a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) TorrentWindow.Open(Path.GetFullPath(a));
                else if (SafeUrl(a)) { if (TorrentWindow.IsTorrentAddress(a, null)) TorrentWindow.Open(a); else AddUrlWindow.Open(a); }
                else Log.Warn("Rejected command-line argument");
            }
            if (show) ShowMain();
        }

        // ------------------------------------------------------------ browser
        static void OnBrowserDownload(BrowserRequest r)
        {
            if (!SafeUrl(r.url)) return;
            if (TorrentWindow.IsTorrentAddress(r.url, r.filename)) { TorrentWindow.Open(r.url); return; }
            AddUrlWindow.Open(new DownloadItem
            {
                Url = r.url, Referer = r.referer, Cookies = r.cookies, UserAgent = r.userAgent, ContentType = r.mime,
                FileName = string.IsNullOrWhiteSpace(r.filename) ? null : Util.SanitizeFileName(Path.GetFileName(r.filename)),
                TotalSize = r.fileSize > 0 ? r.fileSize : -1
            });
        }

        static void AddToQueue(BrowserRequest r)
        {
            var m = DownloadManager.Instance;
            var urls = (r.links?.Select(l => l.url) ?? new[] { r.url }).Where(SafeUrl).Distinct().Take(2000).ToList();
            if (urls.Count == 0) return;
            var q = m.Queues.FirstOrDefault(x => x.Id == "main") ?? m.Queues.FirstOrDefault();
            foreach (var u in urls)
            {
                var video = VideoText.IsVideoSite(u);
                var it = new DownloadItem { Url = u, Referer = r.referer ?? r.pageUrl, Cookies = r.cookies, UserAgent = r.userAgent, QueueId = q?.Id ?? "main", Kind = video ? DownloadKind.Video : DownloadKind.Http };
                if (video) { it.FileName = Util.SanitizeFileName(string.IsNullOrWhiteSpace(r.title) ? Util.FileNameFromUrl(u) : r.title) + ".mp4"; it.VideoFormat = "bv*+ba/b"; }
                m.Add(it, false);
            }
            CoreHost.Notify(Loc.T("AddedToQueue"), Loc.F("AddedToQueueN", urls.Count, q?.Name ?? "Main"));
        }

        // ------------------------------------------------------------ tray (Linux: StatusNotifierItem / AppIndicator; macOS: menu bar)
        static WindowIcon _logo;

        void SetupTray()
        {
            try
            {
                _logo = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://QDM/Assets/qdm256.png")));
                _tray = new TrayIcon { Icon = _logo, ToolTipText = "QDM - Q Download Manager", IsVisible = true };
                _tray.Clicked += (_, _) => ShowMain();   // Windows / some Linux desktops; macOS opens the menu instead
                TrayIcon.SetIcons(this, new TrayIcons { _tray });
                RebuildTrayMenu();
            }
            catch (Exception ex) { Log.Warn("Tray icon not available: " + ex.Message); _tray = null; }
        }

        static NativeMenuItem Item(string text, Action a, bool enabled = true)
        {
            var mi = new NativeMenuItem(text) { IsEnabled = enabled };
            mi.Click += (_, _) => a();
            return mi;
        }

        /// <summary>Same menu as Windows: Open QDM, hidden downloads (3 rows + "All hidden downloads"), Add URL, Resume all, Stop all, speed limiter, Exit.</summary>
        public static void RebuildTrayMenu()
        {
            if (_tray == null) return;
            var m = DownloadManager.Instance; var s = CoreHost.Settings;
            var menu = new NativeMenu();
            menu.Add(Item(Loc.T("TrayOpen"), ShowMain));
            menu.Add(new NativeMenuItemSeparator());
            var hidden = ProgressWindow.HiddenItems;
            if (hidden.Count > 0)
            {
                menu.Add(new NativeMenuItem(Loc.T("HiddenDownloads") + " · " + Loc.F("HiddenCount", Loc.Num(hidden.Count))) { IsEnabled = false });
                foreach (var it in hidden.Take(3)) menu.Add(Item(RowText(it), () => ProgressWindow.Restore(it)));
                if (hidden.Count > 3)
                {
                    var all = new NativeMenuItem(Loc.F("AllHidden", Loc.Num(hidden.Count))) { Menu = new NativeMenu() };
                    foreach (var it in hidden) all.Menu.Add(Item(RowText(it), () => ProgressWindow.Restore(it)));
                    all.Menu.Add(new NativeMenuItemSeparator());
                    all.Menu.Add(Item(Loc.T("ShowAllHidden"), ProgressWindow.RestoreAll));
                    menu.Add(all);
                }
                menu.Add(new NativeMenuItemSeparator());
            }
            menu.Add(Item(Loc.T("AddUrl"), () => AddUrlWindow.Open("")));
            menu.Add(Item(Loc.T("ResumeAll"), () => m?.ResumeAll()));
            menu.Add(Item(Loc.T("StopAll"), () => m?.PauseAll()));
            var lim = new NativeMenuItem((s.SpeedLimitEnabled ? "✓ " : "") + Loc.T("SpeedPopup"));
            lim.Click += (_, _) => { s.SpeedLimitEnabled = !s.SpeedLimitEnabled; if (s.SpeedLimitEnabled && s.GlobalSpeedLimit <= 0) s.GlobalSpeedLimit = 512; m?.ApplyLimits(); m?.MarkDirty(); RebuildTrayMenu(); MainWin?.RefreshStats(); };
            menu.Add(lim);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(Item(Loc.T("Exit"), ExitApp));
            _tray.Menu = menu;
            _menuKey = MenuKey();
        }

        static string RowText(DownloadItem it)
        {
            var name = it.FileName?.Length > 40 ? it.FileName[..37] + "…" : it.FileName;
            var pct = it.TotalSize > 0 ? $"{it.Progress:0}%" : Util.FormatSize(it.Downloaded);
            var sp = DownloadManager.Instance.IsRunning(it) && it.Speed > 0 ? " · " + Util.FormatSize(it.Speed) + "/s" : it.Status == DownloadStatus.Error ? " · " + Loc.T("st_Error") : "";
            return $"{name}  —  {pct}{sp}";
        }

        static string _menuKey;
        static string MenuKey() => string.Join("|", ProgressWindow.HiddenItems.Select(RowText));

        /// <summary>Tooltip and hidden rows refresh every second. Native menus cannot draw a progress bar, so the rows carry the percentage.</summary>
        static void UpdateTray()
        {
            if (_tray == null || DownloadManager.Instance == null) return;
            var m = DownloadManager.Instance;
            var hidden = ProgressWindow.HiddenItems;
            string tip;
            if (hidden.Count > 0)
            {
                long done = 0, total = 0, speed = 0;
                foreach (var i in hidden) { if (i.TotalSize > 0) { total += i.TotalSize; done += Math.Min(i.Downloaded, i.TotalSize); } if (m.IsRunning(i)) speed += i.Speed; }
                tip = "QDM\n" + Loc.F("TrayTipHidden", Loc.Num(hidden.Count), Loc.Digits(((int)(total > 0 ? done * 100 / total : 0)).ToString()), Util.FormatSize(speed) + "/s");
            }
            else tip = m.ActiveCount > 0 ? "QDM\n" + Loc.F("TrayTipActive", Loc.Num(m.ActiveCount), Util.FormatSize(m.TotalSpeed) + "/s") : "QDM - Q Download Manager";
            if (_tray.ToolTipText != tip) _tray.ToolTipText = tip;
            if (hidden.Count > 0 && MenuKey() != _menuKey) RebuildTrayMenu();
        }

        public static void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            try { DownloadManager.Instance?.Shutdown(); } catch { }
            try { Bridge.Stop(); } catch { }
            try { CoreHost.Platform?.Power.KeepAwake(false); } catch { }
            try { TorrentEngine.ShutdownAsync().Wait(4000); } catch { }
            if (_tray != null) { _tray.IsVisible = false; _tray.Dispose(); _tray = null; }
            Desktop?.Shutdown();
        }
    }
}
