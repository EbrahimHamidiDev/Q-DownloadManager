using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Port of WPF VideoWindow: yt-dlp format analysis, then a video download (or a captured stream / direct link as fallback).</summary>
    public class VideoWindow : QWindow
    {
        readonly BrowserRequest _req;
        readonly DownloadItem _prefill;
        VideoInfo _info;
        CancellationTokenSource _cts;
        bool _triedStream;

        readonly TextBox UrlBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly Button AnalyzeBtn = new() { Classes = { "PrimaryBtn" }, Margin = new Thickness(8, 0, 0, 0) };
        readonly Image Thumb = new() { Stretch = Stretch.UniformToFill };
        readonly TextBlock VTitle = new() { Classes = { "H2" }, TextWrapping = TextWrapping.Wrap, MaxHeight = 44, Text = "—" };
        readonly TextBlock VMeta = new() { Classes = { "Dim" } };
        readonly StackPanel Busy = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), IsVisible = false };
        readonly ProgressBar BusyBar = new() { Width = 160, Maximum = 100, IsIndeterminate = false, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock BusyText = new() { Classes = { "Dim" }, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock ErrText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), FontSize = 12 };
        readonly ComboBox FormatBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox QueueBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox ConnBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly TextBox FolderBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly CheckBox SubsCheck = new() { Margin = new Thickness(0, 0, 24, 0) };
        readonly CheckBox PlaylistCheck = new();
        readonly Button StartBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 150, IsDefault = true };

        /// <summary>Opens the video window (agreed entry point); prefill carries referer / cookies of an existing item.</summary>
        public static void Open(string url, BrowserRequest r = null) => Open(url, r, null);
        public static void Open(string url, BrowserRequest r, DownloadItem prefill)
        {
            var w = new VideoWindow(url, r, prefill);
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        static StackPanel IconText(string glyph, string key) => new()
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Glyph { Code = glyph, Size = 13, Foreground = Brushes.White, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = Loc.T(key), VerticalAlignment = VerticalAlignment.Center }
            }
        };

        static Grid Cols(string defs, params Control[] kids)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(defs) };
            for (int i = 0; i < kids.Length; i++) { if (kids[i] == null) continue; Grid.SetColumn(kids[i], i); g.Children.Add(kids[i]); }
            return g;
        }

        VideoWindow(string url, BrowserRequest req, DownloadItem prefill)
        {
            _req = req; _prefill = prefill;
            Title = Loc.T("VideoTitle"); Width = 680; SizeToContent = SizeToContent.Height; CanResize = false;
            var m = DownloadManager.Instance;

            ErrText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("ErrorBrush"));
            AnalyzeBtn.Content = IconText("\uE721", "GetFormats");
            AnalyzeBtn.Click += (_, _) => Analyze();
            StartBtn.Content = IconText("\uE896", "StartNow");
            StartBtn.Click += (_, _) => { var i = Build(); if (i == null) return; m.Add(i, true); Close(); };
            var later = new Button { Content = Loc.T("DownloadLater"), Margin = new Thickness(8, 0) };
            later.Click += (_, _) => { var i = Build(); if (i == null) return; m.Add(i, false); Close(); };
            var cancel = new Button { Content = Loc.T("Cancel"), IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close();
            var browse = new Button { Content = Loc.T("Browse"), Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                IStorageFolder start = null;
                try { if (Directory.Exists(FolderBox.Text)) start = await StorageProvider.TryGetFolderFromPathAsync(FolderBox.Text); } catch { }
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) FolderBox.Text = p;
            };

            UrlBox.Text = url ?? "";
            QueueBox.ItemTemplate = new FuncDataTemplate<DownloadQueue>((q, _) => new TextBlock { Text = q?.Name });
            QueueBox.ItemsSource = m.Queues; QueueBox.SelectedIndex = 0;
            ConnBox.ItemsSource = new[] { 1, 2, 4, 8, 12, 16 }; ConnBox.SelectedItem = 8;
            FolderBox.Text = m.FolderFor("Video");
            FormatBox.ItemsSource = new[] { new VideoFormat { Id = "bv*+ba/b", Label = Loc.T("BestQuality") }, new VideoFormat { Id = "audio-mp3", Label = Loc.T("AudioOnly") } };
            FormatBox.SelectedIndex = 0;
            SubsCheck.Content = Loc.T("Subtitles"); PlaylistCheck.Content = Loc.T("Playlist");
            if (req?.title != null) VTitle.Text = req.title;

            Busy.Children.Add(BusyBar); Busy.Children.Add(BusyText);

            // thumbnail: WPF clips the Border with ClipToBounds, which is rectangular (the corner radius only rounds the fill)
            var thumbArea = new Border
            {
                CornerRadius = new CornerRadius(10), Height = 112,
                Child = new Grid
                {
                    ClipToBounds = true,
                    Children =
                    {
                        new Glyph { Code = "\uE714", Size = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                        Thumb
                    }
                }
            };
            thumbArea.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
            var thumbGlyph = (Glyph)((Grid)thumbArea.Child).Children[0];
            thumbGlyph.Bind(Glyph.ForegroundProperty, this.GetResourceObservable("TextDimBrush"));

            var info = new StackPanel { Margin = new Thickness(14, 2, 0, 0), Children = { VTitle, VMeta, Busy, ErrText } };
            var card = new Border { Classes = { "Card" }, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 14), Child = Cols("200,*", thumbArea, info) };

            Content = new StackPanel
            {
                Margin = new Thickness(24, 20, 24, 20),
                Children =
                {
                    L("PageUrl"),
                    WithMargin(Cols("*,Auto", UrlBox, AnalyzeBtn), new Thickness(0, 0, 0, 14)),
                    card,
                    WithMargin(Cols("*,12,170,12,110",
                        new StackPanel { Children = { L("Format"), FormatBox } }, null,
                        new StackPanel { Children = { L("Queue"), QueueBox } }, null,
                        new StackPanel { Children = { L("Connections"), ConnBox } }), new Thickness(0, 0, 0, 12)),
                    L("SaveTo"),
                    WithMargin(Cols("*,Auto", FolderBox, browse), new Thickness(0, 0, 0, 10)),
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { SubsCheck, PlaylistCheck } },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, later, StartBtn } }
                }
            };

            Opened += (_, _) => { if (Util.IsUrl(UrlBox.Text)) Analyze(); else UrlBox.Focus(); };
            Closed += (_, _) => _cts?.Cancel();
        }

        static T WithMargin<T>(T c, Thickness t) where T : Control { c.Margin = t; return c; }

        async void Analyze()
        {
            var url = (UrlBox.Text ?? "").Trim();
            if (!Util.IsUrl(url)) { await Dialog.Info(Loc.T("InvalidUrl"), null, this); return; }
            _cts?.Cancel(); _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            ErrText.Text = ""; Busy.IsVisible = true; AnalyzeBtn.IsEnabled = false;
            try
            {
                BusyBar.IsIndeterminate = true; BusyText.Text = Loc.T("Analyzing");
                var tmp = new DownloadItem { Url = url, Referer = _req?.referer ?? _prefill?.Referer, Cookies = _req?.cookies ?? _prefill?.Cookies, UserAgent = _req?.userAgent ?? _prefill?.UserAgent };
                Action<string> status = t => Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) BusyText.Text = t; });
                bool pl = PlaylistCheck.IsChecked == true;
                _info = await Task.Run(() => VideoDownloader.AnalyzeAsync(tmp, pl, ct, status));
                if (ct.IsCancellationRequested) return;
                if (_info.Error != null)
                {
                    ErrText.Text = _info.Error;
                    // fall back to a direct media link captured by the browser extension
                    if (_req != null && Util.IsUrl(_req.url) && _req.url != url && _info.Problem is VideoText.Problem.Unsupported or VideoText.Problem.Other or VideoText.Problem.Unavailable)
                    {
                        // a stream playlist (HLS/DASH) the browser saw: let the video engine read it directly
                        if (Regex.IsMatch(_req.url, @"\.(m3u8|mpd)(\?|$)", RegexOptions.IgnoreCase) && !_triedStream)
                        { _triedStream = true; UrlBox.Text = _req.url; Dispatcher.UIThread.Post(Analyze); return; }
                        Close();
                        AddUrlWindow.Open(new DownloadItem { Url = _req.url, Referer = _req.referer ?? _req.pageUrl, Cookies = _req.cookies, FileName = string.IsNullOrEmpty(_req.title) ? null : Util.SanitizeFileName(_req.title) + ".mp4" });
                    }
                    return;
                }
                VTitle.Text = _info.Title ?? url;
                var dur = _info.Duration > 0 ? TimeSpan.FromSeconds(_info.Duration).ToString(_info.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
                VMeta.Text = string.Join("  •  ", new[] { _info.Extractor, dur, _info.IsPlaylist ? $"{_info.Entries} videos" : null }.Where(x => !string.IsNullOrEmpty(x)));
                if (_info.IsPlaylist) PlaylistCheck.IsChecked = true;
                FormatBox.ItemsSource = _info.Formats; FormatBox.SelectedIndex = 0;
                if (!string.IsNullOrEmpty(_info.Thumbnail)) _ = LoadThumb(_info.Thumbnail, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ErrText.Text = ex.Message; }
            finally { Busy.IsVisible = false; BusyBar.IsIndeterminate = false; AnalyzeBtn.IsEnabled = true; }
        }

        static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        async Task LoadThumb(string url, CancellationToken ct)
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(url, ct);
                var bmp = await Task.Run(() => { using var ms = new MemoryStream(bytes); return new Bitmap(ms); }, ct);
                if (!ct.IsCancellationRequested) { Thumb.Source = bmp; Ui.FadeIn(Thumb); }
            }
            catch (Exception ex) { Log.Warn("Video thumbnail failed: " + ex.Message); }
        }

        DownloadItem Build()
        {
            var url = (UrlBox.Text ?? "").Trim();
            if (!Util.IsUrl(url)) { _ = Dialog.Info(Loc.T("InvalidUrl"), null, this); return null; }
            var f = FormatBox.SelectedItem as VideoFormat;
            var title = _info?.Title ?? _req?.title ?? Util.FileNameFromUrl(url);
            var desc = "";
            if (SubsCheck.IsChecked == true) desc += "[subs]";
            if (PlaylistCheck.IsChecked == true) desc += "[playlist]";
            return new DownloadItem
            {
                Kind = DownloadKind.Video,
                Url = url,
                FileName = Util.SanitizeFileName(title) + (f?.Id == "audio-mp3" ? ".mp3" : f?.Id == "audio-m4a" ? ".m4a" : ".mp4"),
                SaveFolder = (FolderBox.Text ?? "").Trim(),
                Category = f?.Id?.StartsWith("audio-") == true ? "Music" : "Video",
                VideoFormat = f?.Id,
                TotalSize = f?.Size > 0 ? f.Size : -1,
                QueueId = (QueueBox.SelectedItem as DownloadQueue)?.Id ?? "main",
                Connections = ConnBox.SelectedItem is int c ? c : 8,
                Referer = _req?.referer ?? _prefill?.Referer,
                Cookies = _req?.cookies ?? _prefill?.Cookies,
                UserAgent = _req?.userAgent ?? _prefill?.UserAgent,
                Description = desc
            };
        }
    }
}
