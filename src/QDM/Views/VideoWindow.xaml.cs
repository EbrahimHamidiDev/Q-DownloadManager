using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using QDM.Core;

namespace QDM.Views
{
    public partial class VideoWindow : QWindow
    {
        private readonly BrowserRequest _req;
        private readonly DownloadItem _prefill;
        private VideoInfo _info;
        private CancellationTokenSource _cts;

        public static void Open(string url, BrowserRequest req, DownloadItem prefill = null)
        {
            var w = new VideoWindow(url, req, prefill);
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        VideoWindow(string url, BrowserRequest req, DownloadItem prefill)
        {
            InitializeComponent();
            _req = req; _prefill = prefill;
            UrlBox.Text = url ?? "";
            QueueBox.ItemsSource = App.Manager.Queues; QueueBox.SelectedIndex = 0;
            ConnBox.ItemsSource = new[] { 1, 2, 4, 8, 12, 16 }; ConnBox.SelectedItem = 8;
            FolderBox.Text = App.Manager.FolderFor("Video");
            FormatBox.ItemsSource = new[] { new VideoFormat { Id = "bv*+ba/b", Label = Loc.T("BestQuality") }, new VideoFormat { Id = "audio-mp3", Label = Loc.T("AudioOnly") } };
            FormatBox.SelectedIndex = 0;
            if (req?.title != null) VTitle.Text = req.title;
            Loaded += (_, _) => { if (Util.IsUrl(UrlBox.Text)) Analyze_Click(null, null); else UrlBox.Focus(); };
            Closed += (_, _) => _cts?.Cancel();
        }

        async void Analyze_Click(object sender, RoutedEventArgs e)
        {
            var url = UrlBox.Text.Trim();
            if (!Util.IsUrl(url)) { Dialog.Info(Loc.T("InvalidUrl")); return; }
            _cts?.Cancel(); _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            ErrText.Text = ""; Busy.Visibility = Visibility.Visible; AnalyzeBtn.IsEnabled = false;
            try
            {
                if (!VideoDownloader.HasYtDlp)
                {
                    BusyText.Text = Loc.T("InstallingYtDlp");
                    await VideoDownloader.EnsureYtDlpAsync(new Progress<double>(p => BusyBar.Value = p), ct);
                }
                BusyBar.IsIndeterminate = true; BusyText.Text = Loc.T("Analyzing");
                var tmp = new DownloadItem { Url = url, Referer = _req?.referer ?? _prefill?.Referer, Cookies = _req?.cookies ?? _prefill?.Cookies };
                _info = await Task.Run(() => VideoDownloader.AnalyzeAsync(tmp, PlaylistCheck.IsChecked == true, ct));
                if (ct.IsCancellationRequested) return;
                if (_info.Error != null)
                {
                    ErrText.Text = _info.Error;
                    // fall back to a direct media link captured by the browser extension
                    if (_req != null && Util.IsUrl(_req.url) && _req.url != url)
                    {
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
                if (!string.IsNullOrEmpty(_info.Thumbnail))
                    try { Thumb.Source = new BitmapImage(new Uri(_info.Thumbnail)); } catch { }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ErrText.Text = ex.Message; }
            finally { Busy.Visibility = Visibility.Collapsed; BusyBar.IsIndeterminate = false; AnalyzeBtn.IsEnabled = true; }
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderBox.Text = d.SelectedPath;
        }

        DownloadItem Build()
        {
            var url = UrlBox.Text.Trim();
            if (!Util.IsUrl(url)) { Dialog.Info(Loc.T("InvalidUrl")); return null; }
            var f = FormatBox.SelectedItem as VideoFormat;
            var title = _info?.Title ?? _req?.title ?? Util.FileNameFromUrl(url);
            var desc = "";
            if (SubsCheck.IsChecked == true) desc += "[subs]";
            if (PlaylistCheck.IsChecked == true) desc += "[playlist]";
            return new DownloadItem
            {
                Kind = DownloadKind.Video,
                Url = url,
                FileName = Util.SanitizeFileName(title) + (f?.Id == "audio-mp3" ? ".mp3" : ".mp4"),
                SaveFolder = FolderBox.Text.Trim(),
                Category = f?.Id == "audio-mp3" ? "Music" : "Video",
                VideoFormat = f?.Id,
                TotalSize = f?.Size > 0 ? f.Size : -1,
                QueueId = (QueueBox.SelectedItem as DownloadQueue)?.Id ?? "main",
                Connections = ConnBox.SelectedItem is int c ? c : 8,
                Referer = _req?.referer ?? _prefill?.Referer,
                Cookies = _req?.cookies ?? _prefill?.Cookies,
                Description = desc
            };
        }

        void Start_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, true); Close(); }
        void Later_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, false); Close(); }
    }
}
