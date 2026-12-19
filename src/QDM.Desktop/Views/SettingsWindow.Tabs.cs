using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    public partial class SettingsWindow
    {
        // ------------------------------------------------------------ General (E80F)
        Control[] BuildGeneral()
        {
            // "Start with Windows" → "Start QDM when I sign in" on Linux / macOS (same setting)
            StartWin = Chk(IsUnix ? "StartWithSystem" : "StartWithWindows", S.StartWithWindows);
            ToTray = Chk("MinimizeToTray", S.MinimizeToTray);
            ClipChk = Chk("MonitorClipboard", S.MonitorClipboard);
            Notif = Chk("ShowCompleteDialog", S.ShowCompleteDialog);
            ProgWin = Chk("ShowProgressWindow", S.ShowProgressWindow);
            StartHiddenChk = Chk("StartHidden", S.StartDownloadWindowsHidden);
            TrayProgChk = Chk("TrayProgressOpt", S.TrayProgress);
            SleepChk = Chk("PreventSleepOpt", S.PreventSleep);
            Sound = Chk("PlaySound", S.PlaySound);
            var dups = new[] { "rename", "overwrite", "ask" }.Select(k => new Option { Key = k, Label = Loc.T("dup_" + k) }).ToList();
            DupBox = new ComboBox { ItemsSource = dups, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, SelectedItem = dups.FirstOrDefault(o => o.Key == S.DuplicateAction) };
            return Many(
                Sec(StartWin, ToTray, ClipChk, Notif, ProgWin, StartHiddenChk, TrayProgChk, SleepChk, Sound),
                Sec(Lbl("DuplicateAction"), DupBox));
        }

        // ------------------------------------------------------------ Appearance (E790)
        Control[] BuildAppearance()
        {
            ThemePanel = new WrapPanel(); AccentPanel = new WrapPanel();
            BuildThemes(); BuildAccents();
            AnimChk = Chk("Animations", S.Animations);
            CatsChk = Chk("ShowCategoriesPanel", S.ShowCategories);
            SegMapChk = Chk("ShowSegmentMap", S.ShowSegmentMap);
            GraphChk = Chk("ShowSpeedGraph", S.ShowSpeedGraph);
            LangFa = Radio("فارسی", "lang", Loc.IsFa); LangFa.Margin = new Thickness(0, 0, 24, 0);
            LangEn = Radio("English", "lang", !Loc.IsFa);
            return Many(
                Sec(H2("ThemeChoose"), Dim(Loc.T("ThemeHint"), new Thickness(0, -4, 0, 12), true), ThemePanel),
                Sec(H2("AccentColor"), AccentPanel),
                Sec(AnimChk, CatsChk, SegMapChk, GraphChk, Lbl("Language", new Thickness(2, 12, 2, 5)), Row(LangFa, LangEn)));
        }

        static IBrush Br(string hex) => new SolidColorBrush(Color.Parse(hex));

        void BuildThemes()
        {
            ThemePanel.Children.Clear();
            Border selected = null;
            foreach (var t in ThemeManager.Themes)
            {
                bool sel = t.Key == _theme;
                var accent = sel && !string.IsNullOrEmpty(_accent) ? _accent : t.Accent;
                // mini window: sidebar on the left, a title line in the accent colour and three list lines
                var preview = new Grid { Height = 64, Background = Br(t.Bg), ColumnDefinitions = new ColumnDefinitions("34,*") };
                preview.Children.Add(new Border { Background = Br(t.Sidebar), BorderBrush = Br(t.Border), BorderThickness = new Thickness(0, 0, 1, 0) });
                var lines = new StackPanel { Margin = new Thickness(9, 9, 9, 0) };
                lines.Children.Add(new Border { Height = 5, Width = 54, CornerRadius = new CornerRadius(3), Background = Br(accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });
                foreach (var w in new[] { 84.0, 66, 76 })
                    lines.Children.Add(new Border { Height = 4, Width = w, CornerRadius = new CornerRadius(2), Background = Br(t.Border), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5) });
                Grid.SetColumn(lines, 1); preview.Children.Add(lines);
                var name = new Grid { Margin = new Thickness(9, 6, 9, 7) };
                name.Children.Add(new TextBlock { Text = t.DisplayName, FontSize = 12 });
                if (sel)
                {
                    var tick = new Glyph { Code = "\uE73E", Size = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    tick.Bind(Glyph.ForegroundProperty, tick.GetResourceObservable("AccentBrush"));
                    name.Children.Add(tick);
                }
                var wrap = new StackPanel { Children = { preview, name } };
                var b = new Border
                {
                    Child = wrap, Width = 148, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(8), ClipToBounds = true,
                    Cursor = new Cursor(StandardCursorType.Hand), BorderThickness = new Thickness(sel ? 2 : 1),
                    RenderTransformOrigin = RelativePoint.Center
                };
                b.Bind(Border.BackgroundProperty, b.GetResourceObservable("SurfaceBrush"));
                b.Bind(Border.BorderBrushProperty, b.GetResourceObservable(sel ? "AccentBrush" : "BorderBrush"));
                b.PointerEntered += (_, _) => Ui.Scale(b, 1.03);
                b.PointerExited += (_, _) => Ui.Scale(b, 1.0);
                var key = t.Key;
                b.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    _theme = key; _accent = null;
                    Motion.CrossFade(() => ThemeManager.Apply(_theme, _accent));
                    BuildThemes(); BuildAccents();
                };
                if (sel) selected = b;
                ThemePanel.Children.Add(b);
            }
            if (selected != null && IsLoaded) Motion.Pop(selected, 1.05);
        }

        void BuildAccents()
        {
            AccentPanel.Children.Clear();
            foreach (var a in Accents)
            {
                var fill = Br(string.IsNullOrEmpty(a) ? ThemeManager.Themes.Find(x => x.Key == _theme)?.Accent ?? "#2563EB" : a);
                bool sel = a == (_accent ?? "");
                var e = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = fill, BorderThickness = new Thickness(sel ? 3 : 0) };
                e.Bind(Border.BorderBrushProperty, e.GetResourceObservable("SurfaceBrush"));
                var ring = new Border
                {
                    CornerRadius = new CornerRadius(15), Padding = new Thickness(sel ? 0 : 2), BorderThickness = new Thickness(sel ? 2 : 0), Child = e,
                    Margin = new Thickness(0, 0, 4, 4), Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent
                };
                ring.Bind(Border.BorderBrushProperty, ring.GetResourceObservable("TextBrush"));
                // WPF put the 0,0,10,6 margin on the circle and then replaced it with 0: the ring margin alone remains
                ToolTip.SetTip(ring, string.IsNullOrEmpty(a) ? Loc.T("AccentDefault") : a);
                var val = a;
                ring.PointerReleased += (_, ev) =>
                {
                    if (ev.InitialPressMouseButton != MouseButton.Left) return;
                    _accent = string.IsNullOrEmpty(val) ? null : val;
                    Motion.CrossFade(() => ThemeManager.Apply(_theme, _accent));
                    BuildAccents(); BuildThemes();
                };
                AccentPanel.Children.Add(ring);
            }
        }

        // ------------------------------------------------------------ Connection (E968)
        Control[] BuildConnection()
        {
            ConnBox = new ComboBox { ItemsSource = new[] { 1, 2, 4, 6, 8, 12, 16, 24, 32 }, SelectedItem = S.DefaultConnections, HorizontalAlignment = HorizontalAlignment.Stretch };
            MaxBox = new ComboBox { ItemsSource = Enumerable.Range(1, 12).ToList(), SelectedItem = Math.Clamp(S.MaxConcurrentDownloads, 1, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
            RetryBox = Box(S.RetryCount.ToString(), true);
            var counts = Cols("*,20,*,20,*", (0, Field("DefaultConnections", ConnBox)), (2, Field("MaxConcurrent", MaxBox)), (4, Field("RetryCount", RetryBox)));

            LimitCheck = Chk("SpeedLimiter", S.SpeedLimitEnabled, true);
            LimitBox = Box(Math.Max(16, S.GlobalSpeedLimit).ToString(), true, 120);
            LimitSlider = new Slider { Width = 240, Minimum = 16, Maximum = 20480, Margin = new Thickness(14, 0), VerticalAlignment = VerticalAlignment.Center, Value = Math.Max(16, S.GlobalSpeedLimit) };
            LimitSlider.ValueChanged += (_, e) => { var v = ((long)e.NewValue).ToString(); if (LimitBox.Text != v) LimitBox.Text = v; };
            LimitBox.TextChanged += (_, _) => { if (long.TryParse(LimitBox.Text, out var v) && Math.Abs(LimitSlider.Value - v) > 1) LimitSlider.Value = v; };
            var kb = Dim(Loc.T("SpeedKB"), new Thickness(0, 0, 10, 0)); kb.VerticalAlignment = VerticalAlignment.Center;
            var limitRow = Row(kb, LimitBox, LimitSlider); limitRow.Margin = new Thickness(0, 8, 0, 0);
            EnableWith(LimitCheck, limitRow);

            QuotaCheck = Chk("QuotaEnable", S.QuotaEnabled, true);
            QuotaMB = Box(S.QuotaMB.ToString(), true, 110);
            QuotaHours = Box(S.QuotaHours.ToString(), true, 80);
            var qmb = Dim(Loc.T("QuotaMB"), new Thickness(0, 0, 8, 0)); qmb.VerticalAlignment = VerticalAlignment.Center;
            var qh = Dim(Loc.T("QuotaHours"), new Thickness(14, 0, 8, 0)); qh.VerticalAlignment = VerticalAlignment.Center;
            QuotaUsed = Dim(Loc.F("QuotaUsed", Util.FormatSize(S.QuotaUsedBytes)));
            var quotaRow = Row(qmb, QuotaMB, qh, QuotaHours, Btn("ResetQuota", () => { QuotaManager.Reset(); QuotaUsed.Text = Loc.F("QuotaUsed", Util.FormatSize(0)); }, new Thickness(14, 0, 0, 0)));
            quotaRow.Margin = new Thickness(0, 8, 0, 6);
            EnableWith(QuotaCheck, quotaRow);

            PxNone = Radio(Loc.T("ProxyNone"), "px", S.ProxyMode == ProxyMode.None);
            PxSys = Radio(Loc.T("ProxySystem"), "px", S.ProxyMode == ProxyMode.System);
            PxDetected = Dim(Net.DescribeSystemProxy(), new Thickness(28, 0, 0, 6), true); PxDetected.FontSize = 12;
            PxHttp = Radio(Loc.T("ProxyHttp"), "px", S.ProxyMode == ProxyMode.Http);
            PxSocks = Radio(Loc.T("ProxySocks"), "px", S.ProxyMode == ProxyMode.Socks5);
            PxHost = Box(S.ProxyHost, true); PxPort = Box(S.ProxyPort.ToString(), true);
            PxUser = Box(S.ProxyUser, true); PxPass = Box(S.ProxyPassword ?? "", true); PxPass.Classes.Add("Password");
            var hostRow = Cols("*,12,110", (0, Field("Host", PxHost)), (2, Field("Port", PxPort))); hostRow.Margin = new Thickness(0, 12, 0, 0);
            var userRow = Cols("*,12,*", (0, Field("Username", PxUser)), (2, Field("Password", PxPass))); userRow.Margin = new Thickness(0, 10, 0, 0);
            PxResult = Dim(null, new Thickness(12, 0), true); PxResult.VerticalAlignment = VerticalAlignment.Center; PxResult.MaxWidth = 380;
            var testRow = Row(Btn("TestProxy", TestProxy_Click), Btn("DetectVpn", DetectVpn_Click, new Thickness(8, 0, 0, 0)), PxResult);
            testRow.Margin = new Thickness(0, 14, 0, 0);
            AutoVpnChk = Chk("AutoVpnProxy", S.AutoVpnProxy, false, new Thickness(0, 12, 0, 0));

            return Many(
                Sec(counts),
                Sec(LimitCheck, limitRow),
                Sec(QuotaCheck, quotaRow, QuotaUsed),
                Sec(H2("tab_Proxy"), PxNone, PxSys, PxDetected, PxHttp, PxSocks, hostRow, userRow, testRow, AutoVpnChk));
        }

        // ------------------------------------------------------------ Files (E8B7)
        Control[] BuildFiles()
        {
            FolderBox = Box(S.DefaultFolder, true);
            var browse = Btn("Browse", Browse_Click, new Thickness(8, 0, 0, 0));
            var folderRow = Cols("*,Auto", (0, FolderBox), (1, browse));
            CatFolders = Chk("UseCategoryFolders", S.UseCategoryFolders, false, new Thickness(0, 12, 0, 0));

            // WPF DataGrid (RowHeight 40, Name read-only 120, Extensions *, Folder 220) → header + ListBox.Grid rows
            const string cols = "120,*,220";
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions(cols) };
            string[] heads = { Loc.T("Name"), Loc.T("Extensions"), Loc.T("Folder") };
            for (int i = 0; i < 3; i++) { var hb = new Border { Classes = { "ColHeader" }, Child = new TextBlock { Text = heads[i] } }; Grid.SetColumn(hb, i); header.Children.Add(hb); }
            CatGrid = new ListBox { Classes = { "Grid" }, ItemsSource = _cats };
            CatGrid.ItemTemplate = new FuncDataTemplate<CategoryDef>((c, _) =>
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions(cols), MinHeight = 40, Height = 40 };
                if (c == null) return row;
                row.Children.Add(new TextBlock { Text = c.Name, Classes = { "Cell" } });
                TextBox CellBox(string text, Action<string> set)
                {
                    var tb = new TextBox
                    {
                        Text = text ?? "", Classes = { "CellEdit" }, Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center,
                        FlowDirection = FlowDirection.LeftToRight
                    };
                    tb.TextChanged += (_, _) => set(tb.Text);
                    return tb;
                }
                var ext = CellBox(c.Extensions, v => c.Extensions = v); Grid.SetColumn(ext, 1); row.Children.Add(ext);
                var fol = CellBox(c.Folder, v => c.Folder = v); Grid.SetColumn(fol, 2); row.Children.Add(fol);
                return row;
            });
            // a cell editor looks like grid text until it is focused (WPF DataGridTextColumn edit-on-click)
            Styles.Add(new Avalonia.Styling.Style(x => x.OfType<TextBox>().Class("CellEdit").Not(y => y.Class(":focus")))
            {
                Setters = { new Avalonia.Styling.Setter(TextBox.BackgroundProperty, Brushes.Transparent), new Avalonia.Styling.Setter(TextBox.BorderBrushProperty, Brushes.Transparent) }
            });
            var gridCard = new Border { Classes = { "Card", "Sec" }, Padding = new Thickness(6), Child = new StackPanel { Children = { header, CatGrid } } };
            return Many(Sec(Lbl("DefaultFolder"), folderRow, CatFolders), gridCard);
        }

        // ------------------------------------------------------------ Browser (E774)
        Control[] BuildBrowser()
        {
            Button ExtBtn(string key, Action click)
            {
                var g = new Glyph { Code = "\uE774", Size = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                g.Bind(Glyph.ForegroundProperty, g.GetResourceObservable("AccentBrush"));
                var b = new Button { Margin = new Thickness(0, 0, 8, 8), Content = Row(g, new TextBlock { Text = Loc.T(key), VerticalAlignment = VerticalAlignment.Center }) };
                b.Click += (_, _) => click();
                return b;
            }
            var exts = new WrapPanel { Children = { ExtBtn("ExtChrome", ExtChrome_Click), ExtBtn("ExtEdge", ExtEdge_Click), ExtBtn("ExtFirefox", ExtFirefox_Click) } };
            var pairHint = Dim(Loc.T("PairHint"), new Thickness(2, 0, 2, 6), true); pairHint.FontSize = 12;
            UnpairBtn = Btn("UnpairAll", Unpair_Click); UnpairBtn.VerticalAlignment = VerticalAlignment.Top;
            PairedList = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 12, 0) };
            var pairRow = new DockPanel(); DockPanel.SetDock(UnpairBtn, Dock.Right); pairRow.Children.Add(UnpairBtn); pairRow.Children.Add(PairedList);
            ShowPaired();

            BrowserOn = Chk("BrowserIntegration", S.BrowserIntegration, true);
            VideoBtn = Chk("ShowVideoButton", S.ShowVideoButton);
            CaptureBox = new TextBox { Text = S.CaptureExtensions ?? "", Height = 64, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, VerticalContentAlignment = VerticalAlignment.Top, FlowDirection = FlowDirection.LeftToRight };
            ExceptBox = new TextBox { Text = string.Join(Environment.NewLine, S.SiteExceptions ?? new List<string>()), Height = 80, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top, FlowDirection = FlowDirection.LeftToRight };
            ScrollViewer.SetVerticalScrollBarVisibility(ExceptBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            MinCapBox = Box(S.MinCaptureSizeKB.ToString(), true, 160);

            SiteBox = Box(null, true); SiteUser = Box(null, true); SitePass = Box(null, true); SitePass.Classes.Add("Password");
            var add = new Button { Classes = { "PrimaryBtn" }, Content = Loc.T("Add"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
            add.Click += (_, _) => AddSite_Click();
            var siteRow = Cols("*,10,160,10,160,Auto", (0, Field("SitePattern", SiteBox)), (2, Field("Username", SiteUser)), (4, Field("Password", SitePass)), (5, add));
            SiteList = new ListBox { Classes = { "NavList" }, Margin = new Thickness(0, 14, 0, 0), MinHeight = 160, ItemsSource = _sites };
            SiteList.ItemTemplate = new FuncDataTemplate<SiteLogin>((s, _) =>
            {
                var g = new Glyph { Code = "\uE72E", Size = 13, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                g.Bind(Glyph.ForegroundProperty, g.GetResourceObservable("AccentBrush"));
                return Row(g, new TextBlock { Text = s?.Pattern, FontWeight = FontWeight.SemiBold, Width = 260, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = s?.Username, Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center });
            });
            var remove = Btn("Remove", () => { if (SiteList.SelectedItem is SiteLogin s) _sites.Remove(s); }, new Thickness(0, 10, 0, 0));
            remove.HorizontalAlignment = HorizontalAlignment.Left;

            return Many(
                Sec(H2("InstallExtension"), Dim(Loc.T("ExtHelp"), new Thickness(0, 0, 0, 12), true), exts,
                    Lbl("BridgeToken", new Thickness(2, 10, 2, 4)), pairHint, pairRow),
                Sec(BrowserOn, VideoBtn, Lbl("CaptureTypes", new Thickness(2, 10, 2, 5)), CaptureBox,
                    Lbl("SiteExceptions", new Thickness(2, 12, 2, 5)), ExceptBox, Lbl("MinCapture", new Thickness(2, 12, 2, 5)), MinCapBox),
                Sec(H2("tab_Sites"), siteRow, SiteList, remove));
        }

        // ------------------------------------------------------------ Advanced (E9E9)
        Control[] BuildAdvanced()
        {
            TimeoutBox = Box(S.TimeoutSeconds > 0 ? S.TimeoutSeconds.ToString() : "", true); TimeoutBox.PlaceholderText = Loc.T("Auto");
            DelayBox = Box(S.RetryDelaySeconds > 0 ? S.RetryDelaySeconds.ToString() : "", true); DelayBox.PlaceholderText = Loc.T("Auto");
            UaBox = Box(S.UserAgent, true); UaBox.PlaceholderText = Loc.T("Auto");
            var times = Cols("*,20,*", (0, Field("Timeout", TimeoutBox)), (2, Field("RetryDelay", DelayBox)));

            AvOn = Chk("AvEnable", S.AntivirusEnabled, true);
            // Windows Defender has no counterpart on Linux / macOS: the built-in scanner there is clamscan (Core's DefaultScanner)
            AvDef = Radio(IsUnix ? (Loc.IsFa ? "ClamAV (clamscan)" : "Use ClamAV (clamscan)") : Loc.T("AvDefender"), "av", S.UseDefender);
            AvCustom = Radio(Loc.T("AvCustom"), "av", !S.UseDefender);
            AvPath = Box(S.AntivirusPath, true);
            var avPathRow = Cols("*,Auto", (0, AvPath), (1, Btn("Browse", AvBrowse_Click, new Thickness(8, 0, 0, 0)))); avPathRow.Margin = new Thickness(0, 8, 0, 0);
            AvArgs = Box(S.AntivirusArgs, true); AvTypes = Box(S.AntivirusExtensions, true);
            EnableWith(AvCustom, avPathRow, AvArgs);
            var avInner = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { AvDef, AvCustom, avPathRow, Lbl("AvArgs", new Thickness(2, 10, 2, 5)), AvArgs, Lbl("AvTypes", new Thickness(2, 10, 2, 5)), AvTypes } };
            EnableWith(AvOn, avInner);

            YtStatus = Dim(null, new Thickness(0, 0, 0, 10), true);
            YtBtn = Btn("YtDlpUpdate", YtDlp_Click);
            FfBtn = Btn("FfmpegRepair", Ffmpeg_Click, new Thickness(8, 0, 0, 0));
            DenoBtn = Btn("DenoInstall", Deno_Click, new Thickness(8, 0, 0, 0));
            ToolProg = new ProgressBar { Width = 140, Maximum = 100, IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            RefreshTools();
            Ipv4Chk = Chk("VideoIPv4", S.VideoForceIPv4, false, new Thickness(0, 12, 0, 0));
            var cookieOpts = new[] { ("", Loc.T("CookiesNone")), ("firefox", "Firefox"), ("chrome", "Chrome"), ("edge", "Edge"), ("brave", "Brave"), ("opera", "Opera"), ("vivaldi", "Vivaldi") };
            _cookieKeys = cookieOpts.Select(o => o.Item1).ToArray();
            CookieBox = new ComboBox { Width = 280, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = cookieOpts.Select(o => o.Item2).ToList(),
                SelectedIndex = Math.Max(0, Array.FindIndex(cookieOpts, o => o.Item1 == (S.VideoCookiesBrowser ?? ""))) };

            TorSeedChk = Chk("TorrentSeed", S.TorrentSeed);
            TorDhtChk = Chk("TorrentDht", S.TorrentDht, false, new Thickness(0, 6, 0, 0));
            TorEncChk = Chk("TorrentEnc", S.TorrentEncryption, false, new Thickness(0, 6, 0, 0));
            TorUpBox = Box(S.TorrentUploadLimitKB.ToString(), true); TorPortBox = Box(S.TorrentPort.ToString(), true);
            var torRow = Cols("*,12,*", (0, Field("TorrentUpload", TorUpBox)), (2, Field("TorrentPort", TorPortBox))); torRow.Margin = new Thickness(0, 10, 0, 0);

            VerText = Dim(Loc.F("CurrentVersion", Updater.Current?.ToString(3) ?? "?"), new Thickness(0, 0, 0, 8));
            AutoUpd = Chk("AutoUpdate", S.AutoCheckUpdates);
            UpdResult = Dim(null, new Thickness(12, 0), true); UpdResult.VerticalAlignment = VerticalAlignment.Center; UpdResult.MaxWidth = 420;
            var updRow = Row(Btn("CheckNow", CheckUpdate_Click), UpdResult); updRow.Margin = new Thickness(0, 10, 0, 0);

            var logo = new Image { Source = Logo, Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0) };
            var about = Row(logo, new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = Loc.T("AppName"), FontWeight = FontWeight.SemiBold }, Dim(Loc.T("AboutText"), new Thickness(0, 2, 0, 0), true) }
            });
            ((TextBlock)((StackPanel)about.Children[1]).Children[1]).MaxWidth = 520;
            about.Margin = new Thickness(4, 6, 0, 0);

            return Many(
                Sec(H2("AdvConnection"), Dim(Loc.T("AutoHint"), new Thickness(0, -4, 0, 10), true), times, Lbl("UserAgent", new Thickness(2, 12, 2, 5)), UaBox),
                Sec(H2("tab_Antivirus"), AvOn, avInner),
                Sec(H2("tab_Video"), YtStatus, Row(YtBtn, FfBtn, DenoBtn, ToolProg), Ipv4Chk, Lbl("VideoCookies", new Thickness(2, 10, 2, 5)), CookieBox),
                Sec(H2("TorrentSection"), TorSeedChk, TorDhtChk, TorEncChk, torRow),
                Sec(H2("tab_Updates"), VerText, AutoUpd, updRow),
                about);
        }
    }
}
