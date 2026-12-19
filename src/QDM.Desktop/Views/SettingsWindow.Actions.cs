using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Input.Platform;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    public partial class SettingsWindow
    {
        async void Browse_Click()
        {
            IStorageFolder start = null;
            try { if (Directory.Exists(FolderBox.Text)) start = await StorageProvider.TryGetFolderFromPathAsync(FolderBox.Text); } catch { }
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { SuggestedStartLocation = start });
            if (r.Count > 0 && r[0].TryGetLocalPath() is string p) FolderBox.Text = p;
        }

        async void AvBrowse_Click()
        {
            var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (r.Count > 0 && r[0].TryGetLocalPath() is string p) AvPath.Text = p;
        }

        void AddSite_Click()
        {
            if (string.IsNullOrWhiteSpace(SiteBox.Text)) return;
            _sites.Add(new SiteLogin { Pattern = SiteBox.Text.Trim(), Username = SiteUser.Text, Password = SitePass.Text });
            SiteBox.Text = SiteUser.Text = ""; SitePass.Text = "";
        }

        ProxyMode SelectedProxy() => PxNone.IsChecked == true ? ProxyMode.None : PxHttp.IsChecked == true ? ProxyMode.Http : PxSocks.IsChecked == true ? ProxyMode.Socks5 : ProxyMode.System;

        async void TestProxy_Click()
        {
            var mode = SelectedProxy();
            if (mode is ProxyMode.Http or ProxyMode.Socks5)
            {
                if (string.IsNullOrWhiteSpace(PxHost.Text)) { ProxyResult(false, Loc.T("px_NoHost")); return; }
                if (!int.TryParse(PxPort.Text, out var pp) || pp < 1 || pp > 65535) { ProxyResult(false, Loc.T("px_BadPort")); return; }
            }
            var tmp = new AppSettings { ProxyMode = mode, ProxyHost = PxHost.Text, ProxyPort = int.TryParse(PxPort.Text, out var p) ? p : 1080, ProxyUser = PxUser.Text, ProxyPassword = PxPass.Text, TimeoutSeconds = 15 };
            PxResult.Text = Loc.T("px_Testing"); PxResult.Foreground = Res("TextDimBrush");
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
            PxResult.Foreground = Res(ok ? "SuccessBrush" : "ErrorBrush");
        }

        async void DetectVpn_Click()
        {
            PxResult.Text = "…";
            var found = await ProxyResolver.DetectVpnAsync();
            var f = found.FirstOrDefault();
            if (f == null) { PxResult.Text = Loc.T("VpnNotFound"); PxResult.Foreground = Res("TextDimBrush"); return; }
            (f.Socks ? PxSocks : PxHttp).IsChecked = true;
            PxHost.Text = "127.0.0.1"; PxPort.Text = f.Port.ToString(); PxUser.Text = ""; PxPass.Text = "";
            ProxyResult(true, Loc.F("VpnFound", f.App + (f.Socks ? " (SOCKS5)" : " (HTTP)"), f.Port));
        }

        void ShowPaired()
        {
            var list = S.PairedBrowsers;
            PairedList.Text = list.Count == 0 ? Loc.T("PairNone") : string.Join("، ", list.Select(b => $"{b.Name} ({b.Added:yyyy/MM/dd})"));
            UnpairBtn.IsEnabled = list.Count > 0;
        }

        async void Unpair_Click()
        {
            if (!await Dialog.Confirm(Loc.T("UnpairAsk"), null, this)) return;
            S.PairedBrowsers.Clear(); DownloadManager.Instance.Save(); ShowPaired();
        }

        // ---------------- browser extensions (Windows: chrome.exe / msedge.exe / firefox.exe → the Linux / macOS browsers)
        static string ExtDir(string name)
        {
            var d = Path.Combine(AppContext.BaseDirectory, "Extensions", name);
            return Directory.Exists(d) ? d : Path.Combine(AppContext.BaseDirectory, "Extensions");
        }

        /// <summary>Starts the first browser that exists: Linux executables on PATH, macOS app names through <c>open -a</c>.</summary>
        static bool Launch(string[] linux, string macApp, string arg)
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                    psi.ArgumentList.Add("-a"); psi.ArgumentList.Add(macApp); psi.ArgumentList.Add("--args"); psi.ArgumentList.Add(arg);
                    return Process.Start(psi) != null;
                }
                if (OperatingSystem.IsWindows())
                    return Process.Start(new ProcessStartInfo(linux[0], arg) { UseShellExecute = true }) != null;
                var path = Environment.GetEnvironmentVariable("PATH")?.Split(':') ?? Array.Empty<string>();
                foreach (var exe in linux)
                    foreach (var dir in path)
                    {
                        var full = Path.Combine(dir, exe);
                        if (!File.Exists(full)) continue;
                        var psi = new ProcessStartInfo(full) { UseShellExecute = false };
                        psi.ArgumentList.Add(arg);
                        return Process.Start(psi) != null;
                    }
            }
            catch { }
            return false;
        }

        static readonly string[] ChromeExe = { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "brave-browser", "vivaldi" };
        static readonly string[] EdgeExe = { "microsoft-edge", "microsoft-edge-stable", "microsoft-edge-beta", "microsoft-edge-dev" };
        static readonly string[] FirefoxExe = { "firefox", "firefox-esr", "librewolf" };

        async void OpenExt(string folder, string[] exe, string macApp, string page)
        {
            try { if (Clipboard != null) await Clipboard.SetTextAsync(folder); } catch { }
            Util.OpenShell(folder);
            Launch(exe, macApp, page);
        }
        void ExtChrome_Click() => OpenExt(ExtDir("chromium"), ChromeExe, "Google Chrome", "chrome://extensions");
        void ExtEdge_Click() => OpenExt(ExtDir("chromium"), EdgeExe, "Microsoft Edge", "edge://extensions");
        void ExtFirefox_Click()
        {
            var xpi = Path.Combine(AppContext.BaseDirectory, "Extensions", "qdm-firefox.xpi");
            if (File.Exists(xpi) && Launch(FirefoxExe, "Firefox", xpi)) return;
            OpenExt(ExtDir("firefox"), FirefoxExe, "Firefox", "about:debugging#/runtime/this-firefox");
        }

        // ---------------- tools
        void RefreshTools()
        {
            YtStatus.Text = (VideoDownloader.HasYtDlp ? Loc.F("YtDlpStatus", "yt-dlp") : Loc.T("YtDlpMissing")) + "   •   FFmpeg: " + (VideoDownloader.HasFfmpeg ? Loc.T("Installed") : Loc.T("AutoInstall")) + "   •   Deno: " + (VideoDownloader.HasDeno ? Loc.T("Installed") : Loc.T("AutoInstall"));
        }

        Progress<double> ToolProgress() => new(p => ToolProg.Value = p);
        async void YtDlp_Click() => await RunTool(() => VideoDownloader.EnsureYtDlpAsync(ToolProgress(), CancellationToken.None, true));
        async void Ffmpeg_Click() => await RunTool(() => VideoDownloader.EnsureFfmpegAsync(ToolProgress(), CancellationToken.None, true));
        async void Deno_Click() => await RunTool(() => VideoDownloader.EnsureDenoAsync(ToolProgress(), CancellationToken.None, true));

        async Task RunTool(Func<Task> f)
        {
            YtBtn.IsEnabled = FfBtn.IsEnabled = DenoBtn.IsEnabled = false; ToolProg.IsVisible = true; ToolProg.Value = 0;
            try { await f(); } catch (Exception ex) { await Dialog.Info(ex.Message, null, this); }
            finally { ToolProg.IsVisible = false; YtBtn.IsEnabled = FfBtn.IsEnabled = DenoBtn.IsEnabled = true; RefreshTools(); }
        }

        async void CheckUpdate_Click()
        {
            UpdResult.Text = "…";
            try
            {
                var u = await Updater.CheckAsync();
                if (u == null) UpdResult.Text = Loc.T("UpToDate");
                else { UpdResult.Text = ""; if (await Dialog.Confirm(Loc.F("UpdateAvailable", u.version), null, this)) Updater.Install(u); }
            }
            catch (Exception ex) { UpdResult.Text = Loc.F("UpdateFail", ex.Message); }
        }

        // ---------------- save / cancel
        void Save_Click()
        {
            int I(string t, int d) => int.TryParse(t, out var v) ? v : d;
            long Lg(string t, long d) => long.TryParse(t, out var v) ? v : d;
            S.StartWithWindows = StartWin.IsChecked == true; S.MinimizeToTray = ToTray.IsChecked == true; S.MonitorClipboard = ClipChk.IsChecked == true;
            S.ShowCompleteDialog = Notif.IsChecked == true; S.ShowProgressWindow = ProgWin.IsChecked == true; S.PlaySound = Sound.IsChecked == true;
            S.StartDownloadWindowsHidden = StartHiddenChk.IsChecked == true; S.TrayProgress = TrayProgChk.IsChecked == true; S.PreventSleep = SleepChk.IsChecked == true;
            S.DuplicateAction = (DupBox.SelectedItem as Option)?.Key ?? "rename";
            S.Theme = _theme; S.AccentOverride = _accent;
            S.ShowSegmentMap = SegMapChk.IsChecked == true; S.ShowSpeedGraph = GraphChk.IsChecked == true; ProgressWindow.ApplyVisualsToAll();
            S.Animations = AnimChk.IsChecked == true;
            bool catsChanged = S.ShowCategories != (CatsChk.IsChecked == true); S.ShowCategories = CatsChk.IsChecked == true;
            S.DefaultConnections = ConnBox.SelectedItem is int c ? c : 16;
            S.MaxConcurrentDownloads = MaxBox.SelectedItem is int m ? m : 4;
            S.RetryCount = Math.Max(0, I(RetryBox.Text, 20));
            S.RetryDelaySeconds = Math.Clamp(I((DelayBox.Text ?? "").Trim(), 0), 0, 600); S.TimeoutSeconds = I((TimeoutBox.Text ?? "").Trim(), 0) is var to && to > 0 ? Math.Clamp(to, 5, 600) : 0;
            S.SpeedLimitEnabled = LimitCheck.IsChecked == true; S.GlobalSpeedLimit = Math.Max(1, Lg(LimitBox.Text, 512));
            S.QuotaEnabled = QuotaCheck.IsChecked == true; S.QuotaMB = Math.Max(1, Lg(QuotaMB.Text, 2048)); S.QuotaHours = Math.Max(1, I(QuotaHours.Text, 24));
            S.UserAgent = (UaBox.Text ?? "").Trim();
            S.ProxyMode = SelectedProxy(); S.ProxyHost = (PxHost.Text ?? "").Trim(); S.ProxyPort = I(PxPort.Text, 1080); S.ProxyUser = PxUser.Text; S.ProxyPassword = PxPass.Text;
            S.DefaultFolder = (FolderBox.Text ?? "").Trim(); S.UseCategoryFolders = CatFolders.IsChecked == true;
            S.Categories = _cats.ToList();
            bool bridgeChanged = S.BrowserIntegration != (BrowserOn.IsChecked == true);
            S.BrowserIntegration = BrowserOn.IsChecked == true; S.ShowVideoButton = VideoBtn.IsChecked == true;
            S.CaptureExtensions = (CaptureBox.Text ?? "").Trim();
            S.SiteExceptions = (ExceptBox.Text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            S.MinCaptureSizeKB = Math.Max(0, I(MinCapBox.Text, 0));
            S.SiteLogins = _sites.ToList();
            S.AntivirusEnabled = AvOn.IsChecked == true; S.UseDefender = AvDef.IsChecked == true; S.AntivirusPath = (AvPath.Text ?? "").Trim(); S.AntivirusArgs = AvArgs.Text; S.AntivirusExtensions = AvTypes.Text;
            S.AutoCheckUpdates = AutoUpd.IsChecked == true;
            S.AutoVpnProxy = AutoVpnChk.IsChecked == true; S.VideoForceIPv4 = Ipv4Chk.IsChecked == true;
            S.VideoCookiesBrowser = CookieBox.SelectedIndex >= 0 && CookieBox.SelectedIndex < _cookieKeys.Length ? _cookieKeys[CookieBox.SelectedIndex] : "";
            S.TorrentSeed = TorSeedChk.IsChecked == true; S.TorrentDht = TorDhtChk.IsChecked == true; S.TorrentEncryption = TorEncChk.IsChecked == true;
            S.TorrentUploadLimitKB = Math.Max(0, I(TorUpBox.Text, 0)); S.TorrentPort = Math.Clamp(I(TorPortBox.Text, 0), 0, 65535);
            _ = TorrentEngine.ApplySettingsAsync();

            var lang = LangEn.IsChecked == true ? "en" : "fa";
            if (lang != Loc.Lang) App.ApplyLanguage(lang);
            ThemeManager.Apply(S.Theme, S.AccentOverride);
            Autostart.Apply(S.StartWithWindows);
            if (bridgeChanged) { if (S.BrowserIntegration) App.Bridge.Start(); else App.Bridge.Stop(); }
            var main = DefaultOwner();
            if (catsChanged) CallMain(main, "ApplyLayoutSettings");
            try { Directory.CreateDirectory(S.DefaultFolder); } catch { }
            DownloadManager.Instance.ApplyLimits();
            DownloadManager.Instance.Save();
            CallMain(main, "Flash", Loc.T("SettingsSaved"));
            _saved = true;
            Close();
        }

        /// <summary>MainWindow.ApplyLayoutSettings() / Flash(text) belong to the main-window port; called when present.</summary>
        static void CallMain(Window main, string method, params object[] args)
        {
            try
            {
                var mi = main?.GetType().GetMethod(method, args.Select(a => a.GetType()).ToArray());
                mi?.Invoke(main, args);
            }
            catch (Exception ex) { Log.Warn($"Settings: {method} failed: {ex.Message}"); }
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!_saved) ThemeManager.Apply(S.Theme, S.AccentOverride); // revert live preview
            base.OnClosed(e);
        }
    }
}
