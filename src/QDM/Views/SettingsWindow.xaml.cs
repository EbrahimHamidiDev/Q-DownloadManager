using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QDM.Core;

namespace QDM.Views
{
    public partial class SettingsWindow : QWindow
    {
        AppSettings S => App.Settings;
        private string _theme, _accent;
        private readonly ObservableCollection<SiteLogin> _sites;
        private readonly ObservableCollection<CategoryDef> _cats;
        static readonly string[] Accents = { "", "#2563EB", "#7C3AED", "#E11D48", "#EA580C", "#16A34A", "#0891B2", "#CA8A04", "#DB2777", "#64748B" };

        public SettingsWindow()
        {
            InitializeComponent();
            _theme = S.Theme; _accent = S.AccentOverride;
            // general
            StartWin.IsChecked = S.StartWithWindows; ToTray.IsChecked = S.MinimizeToTray; ClipChk.IsChecked = S.MonitorClipboard;
            Notif.IsChecked = S.ShowCompleteDialog; ProgWin.IsChecked = S.ShowProgressWindow; Sound.IsChecked = S.PlaySound;
            StartHiddenChk.IsChecked = S.StartDownloadWindowsHidden; TrayProgChk.IsChecked = S.TrayProgress; SleepChk.IsChecked = S.PreventSleep;
            DupBox.ItemsSource = new[] { "rename", "overwrite", "ask" }.Select(k => new Option { Key = k, Label = Loc.T("dup_" + k) }).ToList();
            DupBox.SelectedItem = ((System.Collections.Generic.List<Option>)DupBox.ItemsSource).FirstOrDefault(o => o.Key == S.DuplicateAction);
            // appearance
            LangFa.IsChecked = Loc.IsFa; LangEn.IsChecked = !Loc.IsFa;
            AnimChk.IsChecked = S.Animations; CatsChk.IsChecked = S.ShowCategories; SegMapChk.IsChecked = S.ShowSegmentMap; GraphChk.IsChecked = S.ShowSpeedGraph;
            BuildThemes(); BuildAccents();
            // connection
            ConnBox.ItemsSource = new[] { 1, 2, 4, 6, 8, 12, 16, 24, 32 }; ConnBox.SelectedItem = S.DefaultConnections;
            MaxBox.ItemsSource = Enumerable.Range(1, 12).ToList(); MaxBox.SelectedItem = Math.Clamp(S.MaxConcurrentDownloads, 1, 12);
            RetryBox.Text = S.RetryCount.ToString();
            DelayBox.Text = S.RetryDelaySeconds > 0 ? S.RetryDelaySeconds.ToString() : ""; TimeoutBox.Text = S.TimeoutSeconds > 0 ? S.TimeoutSeconds.ToString() : "";
            Hint(DelayBox, Loc.T("Auto")); Hint(TimeoutBox, Loc.T("Auto")); Hint(UaBox, Loc.T("Auto"));
            LimitCheck.IsChecked = S.SpeedLimitEnabled; LimitBox.Text = Math.Max(16, S.GlobalSpeedLimit).ToString(); LimitSlider.Value = Math.Max(16, S.GlobalSpeedLimit);
            LimitBox.TextChanged += (_, _) => { if (long.TryParse(LimitBox.Text, out var v) && Math.Abs(LimitSlider.Value - v) > 1) LimitSlider.Value = v; };
            QuotaCheck.IsChecked = S.QuotaEnabled; QuotaMB.Text = S.QuotaMB.ToString(); QuotaHours.Text = S.QuotaHours.ToString();
            QuotaUsed.Text = Loc.F("QuotaUsed", Util.FormatSize(S.QuotaUsedBytes));
            UaBox.Text = S.UserAgent;
            // proxy
            PxNone.IsChecked = S.ProxyMode == ProxyMode.None; PxSys.IsChecked = S.ProxyMode == ProxyMode.System;
            PxHttp.IsChecked = S.ProxyMode == ProxyMode.Http; PxSocks.IsChecked = S.ProxyMode == ProxyMode.Socks5;
            PxHost.Text = S.ProxyHost; PxPort.Text = S.ProxyPort.ToString(); PxUser.Text = S.ProxyUser; PxPass.Password = S.ProxyPassword ?? "";
            PxDetected.Text = Net.DescribeSystemProxy();
            AutoVpnChk.IsChecked = S.AutoVpnProxy;
            Ipv4Chk.IsChecked = S.VideoForceIPv4;
            var cookieOpts = new[] { ("", Loc.T("CookiesNone")), ("firefox", "Firefox"), ("chrome", "Chrome"), ("edge", "Edge"), ("brave", "Brave"), ("opera", "Opera"), ("vivaldi", "Vivaldi") };
            CookieBox.ItemsSource = cookieOpts.Select(o => o.Item2).ToList();
            CookieBox.SelectedIndex = Math.Max(0, Array.FindIndex(cookieOpts, o => o.Item1 == (S.VideoCookiesBrowser ?? "")));
            CookieBox.Tag = cookieOpts.Select(o => o.Item1).ToArray();
            TorSeedChk.IsChecked = S.TorrentSeed; TorDhtChk.IsChecked = S.TorrentDht; TorEncChk.IsChecked = S.TorrentEncryption;
            TorUpBox.Text = S.TorrentUploadLimitKB.ToString(); TorPortBox.Text = S.TorrentPort.ToString();
            ShowPaired();
            // files
            FolderBox.Text = S.DefaultFolder; CatFolders.IsChecked = S.UseCategoryFolders;
            CgName.Header = Loc.T("Name"); CgExt.Header = Loc.T("Extensions"); CgFolder.Header = Loc.T("Folder");
            _cats = new ObservableCollection<CategoryDef>(S.Categories.Select(c => new CategoryDef { Name = c.Name, Extensions = c.Extensions, Folder = c.Folder, Icon = c.Icon }));
            CatGrid.ItemsSource = _cats;
            // browser
            BrowserOn.IsChecked = S.BrowserIntegration; VideoBtn.IsChecked = S.ShowVideoButton;
            CaptureBox.Text = S.CaptureExtensions; ExceptBox.Text = string.Join(Environment.NewLine, S.SiteExceptions);
            MinCapBox.Text = S.MinCaptureSizeKB.ToString();
            // sites
            _sites = new ObservableCollection<SiteLogin>(S.SiteLogins);
            SiteList.ItemsSource = _sites;
            // antivirus
            AvOn.IsChecked = S.AntivirusEnabled; AvDef.IsChecked = S.UseDefender; AvCustom.IsChecked = !S.UseDefender;
            AvPath.Text = S.AntivirusPath; AvArgs.Text = S.AntivirusArgs; AvTypes.Text = S.AntivirusExtensions;
            // video
            RefreshTools();
            // updates
            VerText.Text = Loc.F("CurrentVersion", Updater.Current.ToString(3));
            AutoUpd.IsChecked = S.AutoCheckUpdates;
        }

        /// <summary>Grey placeholder text inside an empty TextBox ("Automatic").</summary>
        /// <summary>Grey placeholder shown by the TextBox template while the box is empty.</summary>
        static void Hint(TextBox box, string text) => box.Tag = text;

        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source != Tabs || !IsLoaded) return;
            if (Tabs.Template?.FindName("Page", Tabs) is UIElement page) Ui.Entrance(page, 6, 180);
            if (Tabs.Template?.FindName("PageScroll", Tabs) is ScrollViewer sv) sv.ScrollToTop();
        }

        void BuildThemes()
        {
            ThemePanel.Children.Clear();
            Color C(string h) => (Color)ColorConverter.ConvertFromString(h);
            Brush Br(string h) { var b = new SolidColorBrush(C(h)); b.Freeze(); return b; }
            foreach (var t in ThemeManager.Themes)
            {
                bool sel = t.Key == _theme;
                var accent = sel && !string.IsNullOrEmpty(_accent) ? _accent : t.Accent;
                // mini window: sidebar on the left, a title line in the accent colour and three list lines
                var preview = new Grid { Height = 64, Background = Br(t.Bg) };
                preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                preview.ColumnDefinitions.Add(new ColumnDefinition());
                preview.Children.Add(new Border { Background = Br(t.Sidebar), BorderBrush = Br(t.Border), BorderThickness = new Thickness(0, 0, 1, 0) });
                var lines = new StackPanel { Margin = new Thickness(9, 9, 9, 0) };
                lines.Children.Add(new Border { Height = 5, Width = 54, CornerRadius = new CornerRadius(3), Background = Br(accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });
                foreach (var w in new[] { 84.0, 66, 76 })
                    lines.Children.Add(new Border { Height = 4, Width = w, CornerRadius = new CornerRadius(2), Background = Br(t.Border), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5) });
                Grid.SetColumn(lines, 1); preview.Children.Add(lines);
                var name = new Grid { Margin = new Thickness(9, 6, 9, 7) };
                name.Children.Add(new TextBlock { Text = t.DisplayName, FontSize = 12 });
                if (sel) name.Children.Add(new TextBlock { Text = "\uE73E", Style = (Style)FindResource("Icon"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, Foreground = (Brush)FindResource("AccentBrush") });
                var wrap = new StackPanel(); wrap.Children.Add(preview); wrap.Children.Add(name);
                var b = new Border
                {
                    Child = wrap, Width = 148, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(8), ClipToBounds = true,
                    Background = (Brush)FindResource("SurfaceBrush"), Cursor = System.Windows.Input.Cursors.Hand,
                    BorderThickness = new Thickness(sel ? 2 : 1), BorderBrush = (Brush)FindResource(sel ? "AccentBrush" : "BorderBrush"),
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
                };
                b.MouseEnter += (_, _) => Ui.Scale(b, 1.03);
                b.MouseLeave += (_, _) => Ui.Scale(b, 1.0);
                var key = t.Key;
                b.MouseLeftButtonUp += (_, _) => { _theme = key; _accent = null; Motion.CrossFade(() => ThemeManager.Apply(_theme, _accent)); BuildThemes(); BuildAccents(); Motion.Pop(ThemePanel.Children.OfType<Border>().FirstOrDefault(x => x.BorderThickness.Left == 2), 1.05); };
                ThemePanel.Children.Add(b);
            }
        }

        void BuildAccents()
        {
            AccentPanel.Children.Clear();
            foreach (var a in Accents)
            {
                Brush fill = string.IsNullOrEmpty(a)
                    ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(ThemeManager.Themes.Find(x => x.Key == _theme)?.Accent ?? "#2563EB"))
                    : new SolidColorBrush((Color)ColorConverter.ConvertFromString(a));
                bool sel = a == (_accent ?? "");
                var e = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = fill, Margin = new Thickness(0, 0, 10, 6), Cursor = System.Windows.Input.Cursors.Hand,
                    BorderThickness = new Thickness(sel ? 3 : 0), BorderBrush = (Brush)FindResource("SurfaceBrush"),
                    ToolTip = string.IsNullOrEmpty(a) ? Loc.T("AccentDefault") : a
                };
                var ring = new Border { CornerRadius = new CornerRadius(15), Padding = new Thickness(sel ? 0 : 2), BorderThickness = new Thickness(sel ? 2 : 0), BorderBrush = (Brush)FindResource("TextBrush"), Child = e, Margin = new Thickness(0, 0, 4, 4) };
                e.Margin = new Thickness(0);
                var val = a;
                ring.MouseLeftButtonUp += (_, _) => { _accent = string.IsNullOrEmpty(val) ? null : val; Motion.CrossFade(() => ThemeManager.Apply(_theme, _accent)); BuildAccents(); BuildThemes(); };
                AccentPanel.Children.Add(ring);
            }
        }

        void LimitSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LimitBox == null) return;
            var v = ((long)e.NewValue).ToString();
            if (LimitBox.Text != v) LimitBox.Text = v;
        }

        void ResetQuota_Click(object sender, RoutedEventArgs e) { QuotaManager.Reset(); QuotaUsed.Text = Loc.F("QuotaUsed", Util.FormatSize(0)); }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderBox.Text = d.SelectedPath;
        }

        void AvBrowse_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe" };
            if (d.ShowDialog() == true) AvPath.Text = d.FileName;
        }

        void AddSite_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SiteBox.Text)) return;
            _sites.Add(new SiteLogin { Pattern = SiteBox.Text.Trim(), Username = SiteUser.Text, Password = SitePass.Password });
            SiteBox.Text = SiteUser.Text = ""; SitePass.Password = "";
        }
        void RemoveSite_Click(object sender, RoutedEventArgs e) { if (SiteList.SelectedItem is SiteLogin s) _sites.Remove(s); }

        ProxyMode SelectedProxy() => PxNone.IsChecked == true ? ProxyMode.None : PxHttp.IsChecked == true ? ProxyMode.Http : PxSocks.IsChecked == true ? ProxyMode.Socks5 : ProxyMode.System;

        async void TestProxy_Click(object sender, RoutedEventArgs e)
        {
            var mode = SelectedProxy();
            if (mode is ProxyMode.Http or ProxyMode.Socks5)
            {
                if (string.IsNullOrWhiteSpace(PxHost.Text)) { ProxyResult(false, Loc.T("px_NoHost")); return; }
                if (!int.TryParse(PxPort.Text, out var pp) || pp < 1 || pp > 65535) { ProxyResult(false, Loc.T("px_BadPort")); return; }
            }
            var tmp = new AppSettings { ProxyMode = mode, ProxyHost = PxHost.Text, ProxyPort = int.TryParse(PxPort.Text, out var p) ? p : 1080, ProxyUser = PxUser.Text, ProxyPassword = PxPass.Password, TimeoutSeconds = 15 };
            PxResult.Text = Loc.T("px_Testing"); PxResult.Foreground = (Brush)FindResource("TextDimBrush");
            var sw = Stopwatch.StartNew();
            try
            {
                using var c = new HttpClient(Net.BuildHandler(tmp)) { Timeout = TimeSpan.FromSeconds(15) };
                using var r = await c.GetAsync("http://www.gstatic.com/generate_204");
                if ((int)r.StatusCode == 407) { ProxyResult(false, Loc.T("px_Auth")); return; }
                ProxyResult(true, Loc.F("ProxyOk", sw.ElapsedMilliseconds));
            }
            catch (Exception ex)
            {
                Log.Warn("Proxy test failed: " + (ex.InnerException?.Message ?? ex.Message));
                ProxyResult(false, Net.DescribeProxyError(ex, tmp));
            }
        }

        void ProxyResult(bool ok, string text)
        {
            PxResult.Text = ok ? text : Loc.F("ProxyFail", text);
            PxResult.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "ErrorBrush");
        }

        void ShowPaired()
        {
            var list = S.PairedBrowsers;
            PairedList.Text = list.Count == 0 ? Loc.T("PairNone") : string.Join("، ", list.Select(b => $"{b.Name} ({b.Added:yyyy/MM/dd})"));
            UnpairBtn.IsEnabled = list.Count > 0;
        }

        void Unpair_Click(object sender, RoutedEventArgs e)
        {
            if (!Dialog.Confirm(Loc.T("UnpairAsk"))) return;
            S.PairedBrowsers.Clear(); App.Manager.Save(); ShowPaired();
        }

        // ---------------- browser extensions
        static string ExtDir(string name)
        {
            var d = Path.Combine(AppContext.BaseDirectory, "Extensions", name);
            return Directory.Exists(d) ? d : Path.Combine(AppContext.BaseDirectory, "Extensions");
        }

        void OpenExt(string folder, string exe, string page)
        {
            App.ClipMonitor.Suppress = true;
            try { Clipboard.SetText(folder); } catch { }
            Util.OpenShell(folder);
            try { Process.Start(new ProcessStartInfo(exe, page) { UseShellExecute = true }); } catch { }
        }
        void ExtChrome_Click(object s, RoutedEventArgs e) => OpenExt(ExtDir("chromium"), "chrome.exe", "chrome://extensions");
        void ExtEdge_Click(object s, RoutedEventArgs e) => OpenExt(ExtDir("chromium"), "msedge.exe", "edge://extensions");
        void ExtFirefox_Click(object s, RoutedEventArgs e)
        {
            var xpi = Path.Combine(AppContext.BaseDirectory, "Extensions", "qdm-firefox.xpi");
            if (File.Exists(xpi)) { try { Process.Start(new ProcessStartInfo("firefox.exe", $"\"{xpi}\"") { UseShellExecute = true }); return; } catch { } }
            OpenExt(ExtDir("firefox"), "firefox.exe", "about:debugging#/runtime/this-firefox");
        }

        // ---------------- tools
        void RefreshTools()
        {
            YtStatus.Text = (VideoDownloader.HasYtDlp ? Loc.F("YtDlpStatus", "yt-dlp") : Loc.T("YtDlpMissing")) + "   •   FFmpeg: " + (VideoDownloader.HasFfmpeg ? Loc.T("Installed") : Loc.T("AutoInstall")) + "   •   Deno: " + (VideoDownloader.HasDeno ? Loc.T("Installed") : Loc.T("AutoInstall"));
        }

        async void YtDlp_Click(object sender, RoutedEventArgs e) => await RunTool(() => VideoDownloader.EnsureYtDlpAsync(new Progress<double>(p => ToolProg.Value = p), CancellationToken.None, true));

        async void Deno_Click(object sender, RoutedEventArgs e) => await RunTool(() => VideoDownloader.EnsureDenoAsync(new Progress<double>(p => ToolProg.Value = p), CancellationToken.None, true));

        async void DetectVpn_Click(object sender, RoutedEventArgs e)
        {
            PxResult.Text = "…";
            var found = await ProxyResolver.DetectVpnAsync();
            var f = found.FirstOrDefault();
            if (f == null) { PxResult.Text = Loc.T("VpnNotFound"); PxResult.Foreground = (Brush)FindResource("TextDimBrush"); return; }
            (f.Socks ? PxSocks : PxHttp).IsChecked = true;
            PxHost.Text = "127.0.0.1"; PxPort.Text = f.Port.ToString(); PxUser.Text = ""; PxPass.Password = "";
            ProxyResult(true, Loc.F("VpnFound", f.App + (f.Socks ? " (SOCKS5)" : " (HTTP)"), f.Port));
        }

        async void Ffmpeg_Click(object sender, RoutedEventArgs e) => await RunTool(() => VideoDownloader.EnsureFfmpegAsync(new Progress<double>(p => ToolProg.Value = p), CancellationToken.None, true));

        async Task RunTool(Func<Task> f)
        {
            YtBtn.IsEnabled = FfBtn.IsEnabled = DenoBtn.IsEnabled = false; ToolProg.Visibility = Visibility.Visible; ToolProg.Value = 0;
            try { await f(); } catch (Exception ex) { Dialog.Info(ex.Message); }
            finally { ToolProg.Visibility = Visibility.Collapsed; YtBtn.IsEnabled = FfBtn.IsEnabled = DenoBtn.IsEnabled = true; RefreshTools(); }
        }

        async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            UpdResult.Text = "…";
            try
            {
                var u = await Updater.CheckAsync();
                if (u == null) UpdResult.Text = Loc.T("UpToDate");
                else if (Dialog.Confirm(Loc.F("UpdateAvailable", u.version))) Updater.Install(u);
            }
            catch (Exception ex) { UpdResult.Text = Loc.F("UpdateFail", ex.Message); }
        }

        // ---------------- save / cancel
        void Save_Click(object sender, RoutedEventArgs e)
        {
            int I(string t, int d) => int.TryParse(t, out var v) ? v : d;
            long Lg(string t, long d) => long.TryParse(t, out var v) ? v : d;
            S.StartWithWindows = StartWin.IsChecked == true; S.MinimizeToTray = ToTray.IsChecked == true; S.MonitorClipboard = ClipChk.IsChecked == true;
            S.ShowCompleteDialog = Notif.IsChecked == true; S.ShowProgressWindow = ProgWin.IsChecked == true; S.PlaySound = Sound.IsChecked == true;
            S.StartDownloadWindowsHidden = StartHiddenChk.IsChecked == true; S.TrayProgress = TrayProgChk.IsChecked == true; S.PreventSleep = SleepChk.IsChecked == true;
            S.DuplicateAction = (DupBox.SelectedItem as Option)?.Key ?? "rename";
            S.Theme = _theme; S.AccentOverride = _accent;
            S.ShowSegmentMap = SegMapChk.IsChecked == true; S.ShowSpeedGraph = GraphChk.IsChecked == true; ProgressWindow.ApplyVisualsToAll();
            S.Animations = AnimChk.IsChecked == true;   // 83: also off automatically when Windows animations are off
            bool catsChanged = S.ShowCategories != (CatsChk.IsChecked == true); S.ShowCategories = CatsChk.IsChecked == true;
            S.DefaultConnections = ConnBox.SelectedItem is int c ? c : 16;
            S.MaxConcurrentDownloads = MaxBox.SelectedItem is int m ? m : 4;
            S.RetryCount = Math.Max(0, I(RetryBox.Text, 20));
            S.RetryDelaySeconds = Math.Clamp(I(DelayBox.Text.Trim(), 0), 0, 600); S.TimeoutSeconds = I(TimeoutBox.Text.Trim(), 0) is var to && to > 0 ? Math.Clamp(to, 5, 600) : 0;
            S.SpeedLimitEnabled = LimitCheck.IsChecked == true; S.GlobalSpeedLimit = Math.Max(1, Lg(LimitBox.Text, 512));
            S.QuotaEnabled = QuotaCheck.IsChecked == true; S.QuotaMB = Math.Max(1, Lg(QuotaMB.Text, 2048)); S.QuotaHours = Math.Max(1, I(QuotaHours.Text, 24));
            S.UserAgent = UaBox.Text.Trim();
            S.ProxyMode = SelectedProxy(); S.ProxyHost = PxHost.Text.Trim(); S.ProxyPort = I(PxPort.Text, 1080); S.ProxyUser = PxUser.Text; S.ProxyPassword = PxPass.Password;
            S.DefaultFolder = FolderBox.Text.Trim(); S.UseCategoryFolders = CatFolders.IsChecked == true;
            S.Categories = _cats.ToList();
            bool bridgeChanged = S.BrowserIntegration != (BrowserOn.IsChecked == true);
            S.BrowserIntegration = BrowserOn.IsChecked == true; S.ShowVideoButton = VideoBtn.IsChecked == true;
            S.CaptureExtensions = CaptureBox.Text.Trim();
            S.SiteExceptions = ExceptBox.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            S.MinCaptureSizeKB = Math.Max(0, I(MinCapBox.Text, 0));
            S.SiteLogins = _sites.ToList();
            S.AntivirusEnabled = AvOn.IsChecked == true; S.UseDefender = AvDef.IsChecked == true; S.AntivirusPath = AvPath.Text.Trim(); S.AntivirusArgs = AvArgs.Text; S.AntivirusExtensions = AvTypes.Text;
            S.AutoCheckUpdates = AutoUpd.IsChecked == true;
            S.AutoVpnProxy = AutoVpnChk.IsChecked == true; S.VideoForceIPv4 = Ipv4Chk.IsChecked == true;
            S.VideoCookiesBrowser = CookieBox.Tag is string[] ck && CookieBox.SelectedIndex >= 0 ? ck[CookieBox.SelectedIndex] : "";
            S.TorrentSeed = TorSeedChk.IsChecked == true; S.TorrentDht = TorDhtChk.IsChecked == true; S.TorrentEncryption = TorEncChk.IsChecked == true;
            S.TorrentUploadLimitKB = Math.Max(0, I(TorUpBox.Text, 0)); S.TorrentPort = Math.Clamp(I(TorPortBox.Text, 0), 0, 65535);
            _ = TorrentEngine.ApplySettingsAsync();

            var lang = LangEn.IsChecked == true ? "en" : "fa";
            if (lang != Loc.Lang) App.ApplyLanguage(lang);
            ThemeManager.Apply(S.Theme, S.AccentOverride);
            Autostart.Apply(S.StartWithWindows);
            if (bridgeChanged) { if (S.BrowserIntegration) App.Bridge.Start(); else App.Bridge.Stop(); }
            if (catsChanged) App.MainWin?.ApplyLayoutSettings();
            try { Directory.CreateDirectory(S.DefaultFolder); } catch { }
            App.Manager.ApplyLimits();
            App.Manager.Save();
            (Owner as MainWindow ?? Application.Current.MainWindow as MainWindow)?.Flash(Loc.T("SettingsSaved"));   // 49
            DialogResult = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            if (DialogResult != true) ThemeManager.Apply(S.Theme, S.AccentOverride); // revert live preview
            base.OnClosed(e);
        }
    }
}
