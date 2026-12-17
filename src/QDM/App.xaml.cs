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
        public static AppSettings Settings { get; private set; } = new AppSettings();
        public static DownloadManager Manager { get; private set; }
        public static BrowserBridge Bridge { get; } = new BrowserBridge();
        public static ClipboardMonitor ClipMonitor { get; private set; }
        public static MainWindow MainWin { get; private set; }
        private static System.Windows.Forms.NotifyIcon _tray;
        private static Mutex _mutex;
        private const string PipeName = "QDM_SingleInstance_Pipe";
        private static bool _exiting;
        public static bool Exiting => _exiting;

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Any(x => x.Equals("/cleanup", StringComparison.OrdinalIgnoreCase)))
            {
                // called by the uninstaller: remove the Windows Task Scheduler entries QDM created
                try { foreach (var q in Util.Load<DownloadManager.StoreData>("downloads.json").Queues) WinTasks.RemoveNow(q.Id); } catch { }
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
            Manager.ItemStarted += i => { if (Settings.ShowProgressWindow) Dispatcher.BeginInvoke(new Action(() => ProgressWindow.ShowFor(i))); };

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
            StartupReg.Apply(Settings.StartWithWindows);
            StartPipeServer();

            MainWin = new MainWindow();
            bool tray = e.Args.Any(a => a.Equals("/tray", StringComparison.OrdinalIgnoreCase));
            if (!tray) MainWin.Show();
            Log.Info($"QDM {Updater.Current.ToString(3)} started");
            HandleArgs(e.Args);
            WinTasks.Sync(Manager.Queues);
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
            var m = new System.Windows.Controls.ContextMenu { FlowDirection = Loc.Instance.Flow };
            var open = Mi("TrayOpen", ShowMain, "\uE8A7"); open.FontWeight = FontWeights.SemiBold;
            m.Items.Add(open);
            m.Items.Add(new System.Windows.Controls.Separator());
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
            m.Closed += (_, _) => _trayHost?.Hide();
            _trayMenu = m;
            m.IsOpen = true;
        }

        public static void ExitApp()
        {
            _exiting = true;
            try { Manager?.Shutdown(); } catch { }
            try { Bridge.Stop(); } catch { }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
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
