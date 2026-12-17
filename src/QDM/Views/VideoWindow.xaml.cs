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
        private bool _triedStream;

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
                BusyBar.IsIndeterminate = true; BusyText.Text = Loc.T("Analyzing");
                var tmp = new DownloadItem { Url = url, Referer = _req?.referer ?? _prefill?.Referer, Cookies = _req?.cookies ?? _prefill?.Cookies, UserAgent = _req?.userAgent ?? _prefill?.UserAgent };
                Action<string> status = t => Dispatcher.BeginInvoke(new Action(() => BusyText.Text = t));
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
                        if (System.Text.RegularExpressions.Regex.IsMatch(_req.url, @"\.(m3u8|mpd)(\?|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && !_triedStream)
                        { _triedStream = true; UrlBox.Text = _req.url; Dispatcher.BeginInvoke(new Action(() => Analyze_Click(null, null))); return; }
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
                FileName = Util.SanitizeFileName(title) + (f?.Id == "audio-mp3" ? ".mp3" : f?.Id == "audio-m4a" ? ".m4a" : ".mp4"),
                SaveFolder = FolderBox.Text.Trim(),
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

        void Start_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, true); Close(); }
        void Later_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, false); Close(); }
    }
}
