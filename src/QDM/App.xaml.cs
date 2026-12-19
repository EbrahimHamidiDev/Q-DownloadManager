using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Media;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using QDM.Core;
using QDM.Views;

namespace QDM
{
    public partial class App : Application
    {
        /// <summary>The settings live in QDM.Core (shared with the Linux / macOS app).</summary>
        public static AppSettings Settings { get => CoreHost.Settings; private set => CoreHost.Settings = value; }
        public static DownloadManager Manager { get; private set; }
        public static BrowserBridge Bridge { get; } = new BrowserBridge();
        public static ClipboardMonitor ClipMonitor { get; private set; }
        public static MainWindow MainWin { get; private set; }
        private static System.Windows.Forms.NotifyIcon _tray;
        private static Mutex _mutex;
        private const string PipeName = "QDM_SingleInstance_Pipe";
        private static bool _exiting;
        public static bool Exiting => _exiting;

        /// <summary>Connects the shared engine to Windows and to this WPF UI. Runs before anything touches QDM.Core.</summary>
        static void ConnectCore()
        {
            CoreHost.Platform = new QDM.Platform.Windows.WindowsPlatform(Util.TempDir, m => Log.Warn(m));
            CoreHost.Ui = new WpfDispatcher();
            CoreHost.NotifyHandler = Notify;
            CoreHost.ExitHandler = ExitApp;
            CoreHost.ShowMainHandler = ShowMain;
            CoreHost.ConfirmHandler = (msg, title) => Task.FromResult(Dialog.Confirm(msg, title));
            CoreHost.PowerCountdownHandler = a => new CountdownWindow(a).Show();
            CoreHost.CategoryBrush = key => FileColors.For(key);
            DownloadManager.DetailViewsOpen = () => ProgressWindow.AnyOpen || QueueWindow.AnyOpen;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            ConnectCore();
            SelfTest = e.Args.Any(x => x.Equals("/selftest", StringComparison.OrdinalIgnoreCase));
            if (e.Args.Any(x => x.Equals("/cleanup", StringComparison.OrdinalIgnoreCase)))
            {
                // called by the uninstaller: remove the Windows Task Scheduler entries QDM created
                try { foreach (var q in Util.Load<DownloadManager.StoreData>("downloads.json").Queues) SystemTasks.RemoveNow(q.Id); } catch { }
                Shutdown(); return;
            }
            _mutex = new Mutex(true, "QDM_SingleInstance_Mutex", out bool first);
            if (!first)
            {
                // a running copy answers on the pipe; a stuck copy that never opened its window does not,
                // and then this launch carries on instead of quitting silently
                if (SendToRunningInstance(e.Args)) { Shutdown(); return; }
                KillStuckCopies();
            }
            base.OnStartup(e);
            DispatcherUnhandledException += (_, ex) =>
            {
                ex.Handled = true; LogError(ex.Exception);
                if (!_started) Fatal(ex.Exception);
            };
            try { StartUp(e); _started = true; }
            catch (Exception ex) { LogError(ex); Fatal(ex); }
        }

        static bool _started;
        /// <summary>/selftest: start normally, check the main window loaded, exit 0 (used by CI on the installed and portable copies).</summary>
        public static bool SelfTest;

        /// <summary>Startup failed: say so, keep a report the user can send, and exit so no hidden copy stays behind.</summary>
        static void Fatal(Exception ex)
        {
            string report = "";
            try
            {
                report = Path.Combine(Util.DataDir, "crash.txt");
                Directory.CreateDirectory(Util.DataDir);
                File.WriteAllText(report, $"QDM {Updater.Current}\r\n{Environment.OSVersion}\r\n{DateTime.Now:u}\r\n\r\n{ex}");
            }
            catch { }
            if (SelfTest) { Console.WriteLine("QDM selftest FAILED: " + ex); Environment.Exit(1); }
            try
            {
                MessageBox.Show("QDM could not start / QDM باز نشد\n\n" + Root(ex).Message + "\n\n" + report, "QDM", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
            Environment.Exit(1);
        }

        static Exception Root(Exception ex) { while (ex.InnerException != null) ex = ex.InnerException; return ex; }

        static void KillStuckCopies()
        {
            try
            {
                var me = System.Diagnostics.Process.GetCurrentProcess();
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                    if (p.Id != me.Id && p.MainWindowHandle == IntPtr.Zero) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
            }
            catch { }
        }

        void StartUp(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, ex) => LogError(ex.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, ex) => { ex.SetObserved(); };

            bool firstRun = !System.IO.File.Exists(System.IO.Path.Combine(Util.DataDir, "settings.json"));
            Settings = Util.Load<AppSettings>("settings.json");
            if (firstRun && Util.Portable) Settings.StartWithWindows = false; // portable copy leaves no trace in Windows startup
            if (ThemeManager.Themes.Find(t => t.Key == Settings.Theme) == null) Settings.Theme = "Midnight";
            Ui.Init();
            if (Settings.Categories == null || Settings.Categories.Count == 0) Settings.Categories = AppSettings.CategoryDefaults();
            if (string.IsNullOrWhiteSpace(Settings.DefaultFolder)) Settings.DefaultFolder = Util.DefaultDownloadFolder();
            ApplyLanguage(Settings.Language);
            ThemeManager.Apply(Settings.Theme, Settings.AccentOverride);

            Manager = new DownloadManager();
            Manager.ItemCompleted += OnCompleted;
            Manager.ItemFailed += i => { if (Settings.ShowCompleteDialog) Notify(Loc.T("st_Error"), i.FileName + "\n" + i.Error, true); };
            Manager.ItemStarted += i => { if (Settings.ShowProgressWindow) Dispatcher.BeginInvoke(new Action(() => ProgressWindow.ShowFor(i, false))); };

            Bridge.DownloadRequested += OnBrowserDownload;
            Bridge.VideoRequested += r => VideoWindow.Open(r.pageUrl ?? r.url, r);
            Bridge.LinksRequested += r => new GrabberWindow(r).Show();
            Bridge.QueueRequested += OnBrowserQueue;
            Bridge.TorrentRequested += r => { if (r?.url != null && (TorrentEngine.IsMagnet(r.url) || SafeUrl(r.url))) { ShowMain(); TorrentWindow.Open(r.url); } };
            if (Settings.BrowserIntegration) Bridge.Start();

            ClipMonitor = new ClipboardMonitor();
            ClipMonitor.UrlCopied += url => Notify(Loc.T("ClipboardFound"), url, false, () => AddUrlWindow.Open(url));
            ClipMonitor.Start();

            SetupTray();
            Autostart.Apply(Settings.StartWithWindows);
            StartPipeServer();

            MainWin = new MainWindow();
            bool tray = e.Args.Any(a => a.Equals("/tray", StringComparison.OrdinalIgnoreCase));
            if (!tray) MainWin.Show();
            if (SelfTest)
            {
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                t.Tick += (_, _) => { t.Stop(); bool ok = MainWin.IsLoaded; try { System.IO.File.WriteAllText(System.IO.Path.Combine(Util.DataDir, "selftest.txt"), ok ? "OK" : "FAILED"); } catch { } Environment.Exit(ok ? 0 : 2); };
                t.Start();
            }
            Log.Info($"QDM {Updater.Current.ToString(3)} started");
            HandleArgs(e.Args);
            SystemTasks.Sync(Manager.Queues);
            _ = Updater.AutoCheckAsync();
        }

        public static void ApplyLanguage(string lang)
        {
            Settings.Language = lang;
            Loc.SetLanguage(lang);
            Current.Resources["AppFont"] = Ui.AppFont;
            foreach (Window w in Current.Windows) Ui.ApplyFlow(w);
            if (_tray != null) BuildTrayMenu();
        }

        // ------------------------------------------------------------ single instance / command line
        static bool SendToRunningInstance(string[] args)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                c.Connect(2000);
                var data = Encoding.UTF8.GetBytes(string.Join("\n", args.Length == 0 ? new[] { "/show" } : args));
                c.Write(data, 0, data.Length);
                return true;
            }
            catch { return false; }
        }

        void StartPipeServer()
        {
            Task.Run(async () =>
            {
                while (!_exiting)
                {
                    try
                    {
                        using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await s.WaitForConnectionAsync();
                        using var r = new StreamReader(s, Encoding.UTF8);
                        var args = (await r.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                        Dispatcher.Invoke(() => HandleArgs(args, true));
                    }
                    catch { await Task.Delay(500); }
                }
            });
        }

        /// <summary>
        /// Command line and qdm:// links can come from any program or web page, so they are treated as untrusted:
        /// only http/https/ftp addresses are accepted and the user always confirms in the Add URL window
        /// (nothing starts on its own). Anything else is rejected and logged.
        /// </summary>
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
                    // fired by Windows Task Scheduler at the queue's start time
                    var id = a.Substring(12);
                    var q = Manager.Queues.FirstOrDefault(x => x.Id == id);
                    if (q != null && q.ScheduleEnabled && !q.Running)
                    {
                        q.LastStartFired = DateTime.Now;
                        Manager.StartQueue(q);
                        Log.Info("Queue started by Windows Task Scheduler: " + q.Name);
                        Notify(Loc.T("Scheduler"), Loc.T("StartQueue") + ": " + q.Name);
                    }
                }
                else if (a.Equals("/d", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) OpenExternal(args[++i]);
                else if (a.StartsWith("qdm:", StringComparison.OrdinalIgnoreCase))
                {
                    string url;
                    try { url = Uri.UnescapeDataString(a.Substring(4).TrimStart('/')); } catch { url = null; }
                    if (url != null && System.Text.RegularExpressions.Regex.IsMatch(url, @"^(https?|ftp):/(?!/)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        url = url.Insert(url.IndexOf(':') + 2, "/"); // "https:/x" after TrimStart -> "https://x"
                    OpenExternal(url);
                }
                else OpenExternal(a);
            }
            if (show) ShowMain();
        }

        static void OpenExternal(string url)
        {
            url = url?.Trim();
            // magnet links and .torrent files (from the browser, Explorer "Open with", or the command line); the torrent window is the confirmation
            if (url != null && (url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && !url.Any(char.IsControl)
                || url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(url)))
            { Log.Info("Torrent request"); ShowMain(); TorrentWindow.Open(url); return; }
            if (!SafeUrl(url))
            {
                Log.Warn("Rejected external download request: " + (url == null ? "(empty)" : url.Length > 200 ? url[..200] : url));
                Notify("QDM", Loc.T("InvalidUrl"), true);
                return;
            }
            Log.Info("External download request: " + url);
            AddUrlWindow.Open(url); // the Add URL window is the confirmation: nothing downloads until the user presses Start
        }

        public static bool SafeUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Any(char.IsControl)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            return (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeFtp) && !string.IsNullOrEmpty(u.Host);
        }

        public static void ShowMain()
        {
            if (MainWin == null) return;
            MainWin.Show();
            if (MainWin.WindowState == WindowState.Minimized) MainWin.WindowState = WindowState.Normal;
            MainWin.Activate(); MainWin.Topmost = true; MainWin.Topmost = false;
        }

        // ------------------------------------------------------------ browser
        void OnBrowserDownload(BrowserRequest r)
        {
            var item = new DownloadItem
            {
                Url = r.url,
                FileName = string.IsNullOrWhiteSpace(r.filename) ? null : Util.SanitizeFileName(Path.GetFileName(r.filename)),
                Referer = r.referer,
                Cookies = r.cookies,
                UserAgent = r.userAgent,
                TotalSize = r.fileSize > 0 ? r.fileSize : -1,
                ContentType = r.mime
            };
            if (r.video) item.Kind = DownloadKind.Http;
            if (TorrentWindow.IsTorrentAddress(item.Url, item.FileName)) { ShowMain(); TorrentWindow.Open(item.Url, item); return; }
            if (!SafeUrl(item.Url)) { Log.Warn("Browser sent an unsupported address"); return; }

            // Expired link: the same file (name and, when known, size) is already in the list unfinished.
            // Offer to continue it with the fresh link instead of starting over.
            var name = item.FileName ?? Util.FileNameFromUrl(item.Url);
            var old = Manager.Items.FirstOrDefault(x => x.Status != DownloadStatus.Completed && !Manager.IsRunning(x) && x.Downloaded > 0
                        && string.Equals(x.FileName, name, StringComparison.OrdinalIgnoreCase)
                        && (item.TotalSize <= 0 || x.TotalSize <= 0 || x.TotalSize == item.TotalSize));
            if (old != null && Dialog.Confirm(Loc.F("LinkRefreshFound", old.FileName), Loc.T("RefreshAddress")))
            {
                old.Url = item.Url; old.Referer = item.Referer ?? old.Referer; old.Cookies = item.Cookies ?? old.Cookies;
                if (!string.IsNullOrEmpty(item.UserAgent)) old.UserAgent = item.UserAgent;
                old.Error = null; old.RetryCount = 0;
                Log.Info("Link refreshed from browser: " + old.FileName);
                Manager.MarkDirty(); Manager.Start(old);
                return;
            }
            AddUrlWindow.Open(item);
        }

        /// <summary>"Add to queue" from the browser: links go straight into the main queue (paused until the queue runs).</summary>
        void OnBrowserQueue(BrowserRequest r)
        {
            var urls = (r.links?.Select(l => l.url) ?? new[] { r.url }).Where(SafeUrl).Distinct().Take(2000).ToList();
            if (urls.Count == 0) return;
            var q = Manager.Queues.FirstOrDefault(x => x.Id == "main") ?? Manager.Queues.FirstOrDefault();
            foreach (var u in urls)
            {
                var video = VideoText.IsVideoSite(u);
                var it = new DownloadItem
                {
                    Url = u, Referer = r.referer ?? r.pageUrl, Cookies = r.cookies, UserAgent = r.userAgent,
                    FileName = urls.Count == 1 && !string.IsNullOrWhiteSpace(r.filename) ? Util.SanitizeFileName(Path.GetFileName(r.filename)) : null,
                    QueueId = q?.Id ?? "main", Kind = video ? DownloadKind.Video : DownloadKind.Http
                };
                if (video) { it.FileName = Util.SanitizeFileName(string.IsNullOrWhiteSpace(r.title) ? Util.FileNameFromUrl(u) : r.title) + ".mp4"; it.VideoFormat = "bv*+ba/b"; }
                Manager.Add(it, false);
            }
            Notify(Loc.T("AddedToQueue"), Loc.F("AddedToQueueN", urls.Count, q?.Name ?? "Main"));
        }

        void OnCompleted(DownloadItem i)
        {
            if (i.OpenWhenDone) { i.OpenWhenDone = false; Util.OpenShell(i.FullPath); }
            if (Settings.PlaySound) try { SystemSounds.Asterisk.Play(); } catch { }
            if (Settings.ShowCompleteDialog)
                Notify(Loc.T("DownloadComplete"), i.FileName + (string.IsNullOrEmpty(i.ScanResult) ? "" : "\n" + i.ScanResult), false, () => Util.OpenShell(i.FullPath), i);
        }

        // ------------------------------------------------------------ notifications & tray
        public static void Notify(string title, string msg, bool error = false, Action onClick = null, DownloadItem item = null)
        {
            DownloadManager.Ui(() => ToastWindow.Show(title, msg, error, onClick, item));
        }

        void SetupTray()
        {
            _tray = new System.Windows.Forms.NotifyIcon { Text = "QDM - Q Download Manager", Visible = true };
            try
            {
                var s = GetResourceStream(new Uri("pack://application:,,,/Assets/qdm.ico"))?.Stream;
                _tray.Icon = s != null ? new System.Drawing.Icon(s) : System.Drawing.SystemIcons.Application;
            }
            catch { _tray.Icon = System.Drawing.SystemIcons.Application; }
            _tray.DoubleClick += (_, _) => ShowMain();
            _tray.MouseUp += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Right) Current.Dispatcher.BeginInvoke(ShowTrayMenu); };
            try
            {
                var logo = GetResourceStream(new Uri("pack://application:,,,/Assets/qdm256.png"))?.Stream;
                if (logo != null) _trayRender = new TrayIconRenderer(logo);
            }
            catch { }
            ProgressWindow.HiddenChanged += () => Current.Dispatcher.BeginInvoke(new Action(UpdateTrayStatus));
            _trayTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _trayTimer.Tick += (_, _) => UpdateTrayStatus();
            _trayTimer.Start();
        }

        // ------------------------------------------------------------ 1.2: live tray icon, tooltip and taskbar progress
        static TrayIconRenderer _trayRender;
        static System.Windows.Threading.DispatcherTimer _trayTimer;
        static System.Drawing.Icon _baseIcon;
        static bool _trayCustom;
        static string _tipText;

        /// <summary>True while the notification-area icon exists, so a hidden window can always be found again.</summary>
        public static bool TrayAvailable => _tray != null && _tray.Visible;

        static (double pct, TrayIconRenderer.State state, long speed) Aggregate(IList<DownloadItem> items)
        {
            long done = 0, total = 0, speed = 0; bool anyRun = false, anyErr = false;
            foreach (var i in items)
            {
                if (i.TotalSize > 0) { total += i.TotalSize; done += Math.Min(i.Downloaded, i.TotalSize); }
                if (Manager.IsRunning(i)) { anyRun = true; speed += i.Speed; }
                if (i.Status == DownloadStatus.Error) anyErr = true;
            }
            var st = anyErr ? TrayIconRenderer.State.Error : anyRun ? TrayIconRenderer.State.Running : TrayIconRenderer.State.Paused;
            return (total > 0 ? done * 100.0 / total : 0, st, speed);
        }

        static void UpdateTrayStatus()
        {
            if (_tray == null || Manager == null) return;
            try
            {
                var hidden = ProgressWindow.HiddenItems;
                string tip;
                if (hidden.Count > 0)
                {
                    var a = Aggregate(hidden);
                    tip = "QDM\n" + Loc.F("TrayTipHidden", Loc.Num(hidden.Count), Loc.Digits(((int)a.pct).ToString()), Util.FormatSize(a.speed) + "/s");
                    if (Settings.TrayProgress && _trayRender != null)
                    {
                        _baseIcon ??= _tray.Icon;
                        int size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
                        var ic = _trayRender.Render(size, hidden.Count, a.pct, a.state);
                        if (ic != null) _tray.Icon = ic;
                        _trayCustom = true;
                    }
                    else ResetTrayIcon();
                }
                else
                {
                    ResetTrayIcon();
                    tip = Manager.ActiveCount > 0 ? "QDM - Q Download Manager\n" + Loc.F("TrayTipActive", Loc.Num(Manager.ActiveCount), Util.FormatSize(Manager.TotalSpeed) + "/s") : "QDM - Q Download Manager";
                }
                if (tip.Length > 127) tip = tip[..127];   // Windows limit for the icon's tooltip
                if (tip != _tipText) { _tipText = tip; _tray.Text = tip; }
                UpdateTaskbar();
            }
            catch (Exception ex) { Log.Warn("Tray update: " + ex.Message); }
        }

        static void ResetTrayIcon()
        {
            if (!_trayCustom) return;
            _trayCustom = false;
            if (_baseIcon != null) _tray.Icon = _baseIcon;
            _trayRender?.Reset();
        }

        /// <summary>Overall progress of everything downloading on the QDM taskbar button, like Explorer's copy progress.</summary>
        static void UpdateTaskbar()
        {
            if (MainWin == null) return;
            var tb = MainWin.TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
            var active = Manager.Items.Where(i => Manager.IsRunning(i) || ProgressWindow.IsHidden(i) && i.Status != DownloadStatus.Completed).ToList();
            if (!Settings.TrayProgress || active.Count == 0)
            {
                if (tb.ProgressState != System.Windows.Shell.TaskbarItemProgressState.None) tb.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                return;
            }
            var a = Aggregate(active);
            tb.ProgressState = a.state switch
            {
                TrayIconRenderer.State.Error => System.Windows.Shell.TaskbarItemProgressState.Error,
                TrayIconRenderer.State.Paused => System.Windows.Shell.TaskbarItemProgressState.Paused,
                _ => a.pct > 0 ? System.Windows.Shell.TaskbarItemProgressState.Normal : System.Windows.Shell.TaskbarItemProgressState.Indeterminate
            };
            tb.ProgressValue = a.pct / 100.0;
        }

        public static void RefreshTray() { if (_tray != null) BuildTrayMenu(); }

        /// <summary>Tray menu is a WPF ContextMenu, so it uses the app theme, fonts and RTL like every other menu.</summary>
        static void BuildTrayMenu() { /* built on demand in ShowTrayMenu so it always reflects current state */ }

        static System.Windows.Controls.ContextMenu _trayMenu;
        static Window _trayHost;

        static void ShowTrayMenu()
        {
            if (_trayMenu != null && _trayMenu.IsOpen) { _trayMenu.IsOpen = false; return; }
            System.Windows.Controls.MenuItem Mi(string key, Action a, string glyph = null, bool enabled = true)
            {
                var mi = new System.Windows.Controls.MenuItem { Header = Loc.T(key), IsEnabled = enabled, Tag = glyph ?? "" };
                mi.Click += (_, _) => a();
                return mi;
            }
            var m = new System.Windows.Controls.ContextMenu { FlowDirection = Ui.Flow };
            var open = Mi("TrayOpen", ShowMain, "\uE8A7"); open.FontWeight = FontWeights.SemiBold;
            m.Items.Add(open);
            m.Items.Add(new System.Windows.Controls.Separator());
            AddHiddenSection(m);
            m.Items.Add(Mi("AddUrl", () => AddUrlWindow.Open(""), "\uE710"));
            m.Items.Add(Mi("ResumeAll", () => Manager.ResumeAll(), "\uE768"));
            m.Items.Add(Mi("StopAll", () => Manager.PauseAll(), "\uE769", Manager.ActiveCount > 0));
            var sl = new System.Windows.Controls.MenuItem { Header = Loc.T("SpeedPopup"), IsCheckable = true, IsChecked = Settings.SpeedLimitEnabled, Tag = "\uEC4A" };
            sl.Click += (_, _) => { Settings.SpeedLimitEnabled = sl.IsChecked; Manager.ApplyLimits(); Manager.MarkDirty(); };
            m.Items.Add(sl);
            var after = new System.Windows.Controls.MenuItem { Header = Loc.T("AfterAllDone"), Tag = "\uE7E8" };
            foreach (PostAction p in Enum.GetValues(typeof(PostAction)))
            {
                var pp = p;
                var it = new System.Windows.Controls.MenuItem { Header = Loc.T("pa_" + p), IsCheckable = true, IsChecked = Manager.AfterAllDone == p };
                it.Click += (_, _) => Manager.AfterAllDone = pp;
                after.Items.Add(it);
            }
            m.Items.Add(after);
            m.Items.Add(new System.Windows.Controls.Separator());
            m.Items.Add(Mi("Exit", ExitApp, "\uE8BB"));

            // A ContextMenu needs a focused owner window to close when the user clicks elsewhere.
            _trayHost ??= new Window { Width = 0, Height = 0, WindowStyle = WindowStyle.None, ShowInTaskbar = false, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowActivated = true };
            _trayHost.Left = -10000; _trayHost.Top = -10000;
            _trayHost.Show(); _trayHost.Activate();
            m.PlacementTarget = _trayHost;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
            var pt = System.Windows.Forms.Control.MousePosition;
            var src = PresentationSource.FromVisual(_trayHost);
            double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
            m.HorizontalOffset = pt.X * sx; m.VerticalOffset = pt.Y * sy;
            m.Closed += (_, _) => { _trayHost?.Hide(); _menuTimer?.Stop(); };
            _trayMenu = m;
            m.IsOpen = true;
        }

        // ------------------------------------------------------------ 1.2: hidden downloads inside the tray menu
        static System.Windows.Threading.DispatcherTimer _menuTimer;
        static readonly List<(DownloadItem item, System.Windows.Controls.ProgressBar bar, System.Windows.Controls.TextBlock info)> _menuRows = new();

        /// <summary>Up to three hidden downloads right in the menu, the rest in a scrolling submenu. Clicking one
        /// brings its window back where it was. Nothing is added when no window is hidden.</summary>
        static void AddHiddenSection(System.Windows.Controls.ContextMenu m)
        {
            _menuRows.Clear();
            var hidden = ProgressWindow.HiddenItems;
            if (hidden.Count == 0) return;
            var head = new System.Windows.Controls.DockPanel { LastChildFill = false, MinWidth = 250 };
            var count = new System.Windows.Controls.TextBlock { Text = Loc.F("HiddenCount", Loc.Num(hidden.Count)), FontSize = 11.5, Foreground = (Brush)Current.FindResource("AccentBrush"), FontWeight = FontWeights.SemiBold };
            System.Windows.Controls.DockPanel.SetDock(count, System.Windows.Controls.Dock.Right);
            head.Children.Add(count);
            head.Children.Add(new System.Windows.Controls.TextBlock { Text = Loc.T("HiddenDownloads"), FontSize = 11.5, Foreground = (Brush)Current.FindResource("TextDimBrush") });
            m.Items.Add(new System.Windows.Controls.MenuItem { Header = head, IsHitTestVisible = false, Focusable = false, Tag = "" });
            foreach (var it in hidden.Take(3)) m.Items.Add(HiddenRow(it));
            if (hidden.Count > 3)
            {
                var all = new System.Windows.Controls.MenuItem { Header = Loc.F("AllHidden", Loc.Num(hidden.Count)), Tag = "\uE8FD" };
                foreach (var it in hidden) all.Items.Add(HiddenRow(it));
                all.Items.Add(new System.Windows.Controls.Separator());
                var showAll = new System.Windows.Controls.MenuItem { Header = Loc.T("ShowAllHidden"), Tag = "\uE8A7" };
                showAll.Click += (_, _) => ProgressWindow.RestoreAll();
                all.Items.Add(showAll);
                m.Items.Add(all);
            }
            m.Items.Add(new System.Windows.Controls.Separator());
            _menuTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _menuTimer.Tick -= MenuTick; _menuTimer.Tick += MenuTick;
            _menuTimer.Start();
        }

        static System.Windows.Controls.MenuItem HiddenRow(DownloadItem it)
        {
            var name = new System.Windows.Controls.TextBlock { Text = it.FileName, FontSize = 12.5, MaxWidth = 250, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = Loc.IsFa ? HorizontalAlignment.Right : HorizontalAlignment.Left };
            var bar = new System.Windows.Controls.ProgressBar { Height = 4, Maximum = 100, Width = 150, Margin = new Thickness(0, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
            var info = new System.Windows.Controls.TextBlock { FontSize = 10.5, Foreground = (Brush)Current.FindResource("TextDimBrush"), FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
            var line = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            line.Children.Add(bar); line.Children.Add(info);
            var box = new System.Windows.Controls.StackPanel { MinWidth = 250 };
            box.Children.Add(name); box.Children.Add(line);
            var mi = new System.Windows.Controls.MenuItem { Header = box, Tag = KindGlyph(it), ToolTip = it.FileName };
            mi.Click += (_, _) => ProgressWindow.Restore(it);
            _menuRows.Add((it, bar, info));
            FillRow(it, bar, info);
            return mi;
        }

        static string KindGlyph(DownloadItem it) => it.Kind == DownloadKind.Video || it.Category == "Video" ? "\uE714"
            : it.Kind == DownloadKind.Torrent ? "\uE896" : it.Category == "Music" ? "\uE8D6" : it.Category == "Compressed" ? "\uF012" : "\uE8A5";

        static void FillRow(DownloadItem it, System.Windows.Controls.ProgressBar bar, System.Windows.Controls.TextBlock info)
        {
            bar.Value = it.Progress;
            bar.Foreground = (Brush)Current.FindResource(it.Status == DownloadStatus.Error ? "ErrorBrush" : Manager.IsRunning(it) ? "SuccessBrush" : "WarningBrush");
            info.Text = (it.TotalSize > 0 ? $"{it.Progress:0}%" : Util.FormatSize(it.Downloaded)) + (Manager.IsRunning(it) && it.Speed > 0 ? " · " + Util.FormatSize(it.Speed) + "/s" : it.Status == DownloadStatus.Error ? " · " + Loc.T("st_Error") : "");
        }

        static void MenuTick(object s, EventArgs e)
        {
            if (_trayMenu == null || !_trayMenu.IsOpen) { _menuTimer?.Stop(); return; }
            foreach (var r in _menuRows) FillRow(r.item, r.bar, r.info);
        }

        public static void ExitApp()
        {
            _exiting = true;
            try { Manager?.Shutdown(); } catch { }
            try { Bridge.Stop(); } catch { }
            try { _trayTimer?.Stop(); } catch { }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            try { _trayRender?.Dispose(); } catch { }
            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { TorrentEngine.ShutdownAsync().Wait(4000); } catch { }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            base.OnExit(e);
        }

        static void LogError(Exception ex)
        {
            if (ex == null) return;
            Log.Error("Unhandled: " + ex);
        }
    }
}
