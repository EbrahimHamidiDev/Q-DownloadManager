using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using QDM.Core;

namespace QDM.Views
{
    public partial class TorrentWindow : QWindow
    {
        public class FileRow : INotifyPropertyChanged
        {
            bool _sel = true;
            public int Index { get; set; }
            public string Path { get; set; }
            public long Size { get; set; }
            public string SizeText => Util.FormatSize(Size);
            public bool Selected { get => _sel; set { _sel = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); } }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        readonly DownloadItem _prefill;
        byte[] _data;
        MonoTorrent.Torrent _torrent;
        List<FileRow> _rows = new();
        CancellationTokenSource _cts;

        public static bool IsTorrentAddress(string url, string fileName = null) =>
            TorrentEngine.IsMagnet(url) ||
            (url ?? "").Split('?')[0].EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ||
            (fileName ?? "").EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

        public static void Open(string address, DownloadItem prefill = null)
        {
            var w = new TorrentWindow(address, prefill);
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        TorrentWindow(string address, DownloadItem prefill)
        {
            InitializeComponent();
            _prefill = prefill;
            UrlBox.Text = address ?? "";
            QueueBox.ItemsSource = App.Manager.Queues; QueueBox.SelectedIndex = 0;
            FolderBox.Text = App.Manager.FolderFor("General");
            FileList.ItemsSource = _rows;
            Loaded += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(UrlBox.Text) && Clipboard.ContainsText() && TorrentEngine.IsMagnet(Clipboard.GetText())) UrlBox.Text = Clipboard.GetText().Trim();
                if (!string.IsNullOrWhiteSpace(UrlBox.Text)) Fetch_Click(null, null); else UrlBox.Focus();
            };
            Closed += (_, _) => _cts?.Cancel();
        }

        void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent (*.torrent)|*.torrent|*.*|*.*" };
            if (d.ShowDialog(this) == true) { UrlBox.Text = d.FileName; Fetch_Click(null, null); }
        }

        async void Fetch_Click(object sender, RoutedEventArgs e)
        {
            var addr = UrlBox.Text.Trim();
            if (addr.Length == 0) return;
            bool ok = TorrentEngine.IsMagnet(addr) || File.Exists(addr) || Util.IsUrl(addr);
            if (!ok) { ErrText.Text = Loc.T("InvalidUrl"); return; }
            _cts?.Cancel(); _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            ErrText.Text = ""; Busy.Visibility = Visibility.Visible; FetchBtn.IsEnabled = false; StartBtn.IsEnabled = LaterBtn.IsEnabled = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                _data = await Task.Run(() => TorrentEngine.FetchAsync(addr, timeout.Token));
                _torrent = await MonoTorrent.Torrent.LoadAsync(_data);
                TName.Text = _torrent.Name;
                TMeta.Text = string.Join("  •  ", new[] { Util.FormatSize(_torrent.Size), Loc.F("TorrentSelected", _torrent.Files.Count, _torrent.Files.Count, Util.FormatSize(_torrent.Size)).Split('•')[0].Trim(), _torrent.IsPrivate ? "private" : null }.Where(x => !string.IsNullOrEmpty(x)));
                _rows = _torrent.Files.Select((f, i) => new FileRow { Index = i, Path = f.Path.ToString(), Size = f.Length }).ToList();
                FileList.ItemsSource = _rows;
                UpdateSel();
                StartBtn.IsEnabled = LaterBtn.IsEnabled = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { Log.Warn("Torrent info failed: " + ex.Message); ErrText.Text = Loc.T("TorrentFetchFail") + (ex is OperationCanceledException ? "" : "\n" + ex.Message); }
            finally { Busy.Visibility = Visibility.Collapsed; FetchBtn.IsEnabled = true; }
        }

        void UpdateSel()
        {
            var sel = _rows.Where(r => r.Selected).ToList();
            SelText.Text = Loc.F("TorrentSelected", sel.Count, _rows.Count, Util.FormatSize(sel.Sum(r => r.Size)));
        }
        void Sel_Changed(object sender, RoutedEventArgs e) => UpdateSel();
        void All_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Selected = true; UpdateSel(); }
        void None_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Selected = false; UpdateSel(); }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderBox.Text = d.SelectedPath;
        }

        DownloadItem Build()
        {
            if (_torrent == null || _data == null) return null;
            var sel = _rows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) { Dialog.Info(Loc.T("TorrentNoFiles")); return null; }
            var addr = UrlBox.Text.Trim();
            var item = new DownloadItem
            {
                Kind = DownloadKind.Torrent,
                Url = TorrentEngine.IsMagnet(addr) || Util.IsUrl(addr) ? addr : new Uri(addr).AbsoluteUri,
                FileName = _torrent.Files.Count == 1 ? Path.GetFileName(_torrent.Files[0].Path.ToString()) : _torrent.Name,
                SaveFolder = FolderBox.Text.Trim(),
                Category = _torrent.Files.Count == 1 ? App.Manager.CategoryFor(_torrent.Files[0].Path.ToString()) : "General",
                QueueId = (QueueBox.SelectedItem as DownloadQueue)?.Id ?? "main",
                TotalSize = sel.Sum(r => r.Size),
                SkippedFiles = _rows.Where(r => !r.Selected).Select(r => r.Index).ToList(),
                Resumable = true,
                Description = _torrent.Comment
            };
            Directory.CreateDirectory(TorrentEngine.Dir);
            File.WriteAllBytes(TorrentEngine.TorrentFileFor(item), _data);
            return item;
        }

        void Start_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, true); Close(); }
        void Later_Click(object sender, RoutedEventArgs e) { var i = Build(); if (i == null) return; App.Manager.Add(i, false); Close(); }
    }
}
