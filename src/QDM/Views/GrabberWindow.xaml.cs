using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using QDM.Core;

namespace QDM.Views
{
    public partial class GrabberWindow : QWindow
    {
        private readonly ObservableCollection<GrabbedFile> _files = new();
        private readonly ICollectionView _view;
        private CancellationTokenSource _cts;
        private string _referer, _cookies;

        public GrabberWindow() : this(null) { }

        public GrabberWindow(BrowserRequest fromBrowser)
        {
            InitializeComponent();
            Owner = null; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            CName.Header = Loc.T("FileName"); CType.Header = Loc.T("Type"); CSize.Header = Loc.T("ColSize"); CPage.Header = Loc.T("Url");
            _view = CollectionViewSource.GetDefaultView(_files);
            Results.ItemsSource = _view;
            PresetBox.ItemsSource = Grabber.Presets.Keys.Select(k => new Option { Key = k, Label = Loc.T(k) }).ToList();
            PresetBox.SelectedIndex = 0;
            DepthBox.ItemsSource = new[] { 0, 1, 2, 3, 4, 5, 8, 10 }; DepthBox.SelectedItem = 1;
            QueueBox.ItemsSource = App.Manager.Queues; QueueBox.SelectedIndex = 0;
            FolderBox.Text = Path.Combine(App.Settings.DefaultFolder, "Grabber");
            GoText.Text = Loc.T("StartScan");
            if (fromBrowser?.links != null)
            {
                _referer = fromBrowser.referer ?? fromBrowser.pageUrl; _cookies = fromBrowser.cookies;
                UrlBox.Text = fromBrowser.pageUrl ?? "";
                foreach (var l in fromBrowser.links.Where(l => Util.IsUrl(l.url)).GroupBy(l => l.url).Select(g => g.First()))
                {
                    var ext = Path.GetExtension(new Uri(l.url).AbsolutePath).TrimStart('.').ToLowerInvariant();
                    _files.Add(new GrabbedFile { Url = l.url, Name = Util.FileNameFromUrl(l.url), Ext = ext, Text = l.text, Selected = !string.IsNullOrEmpty(ext) && !"html htm php asp aspx".Contains(ext) });
                }
                StatusText.Text = Loc.F("LinksFound", _files.Count);
            }
            Closed += (_, _) => _cts?.Cancel();
        }

        void Preset_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (PresetBox.SelectedItem is Option o) ExtBox.Text = Grabber.Presets[o.Key];
        }

        async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); return; }
            var url = UrlBox.Text.Trim();
            if (!Util.IsUrl(url)) { Dialog.Info(Loc.T("InvalidUrl")); return; }
            _files.Clear();
            _cts = new CancellationTokenSource();
            GoText.Text = Loc.T("StopScan"); GoIcon.Text = "\uE71A";
            Prog.Visibility = Visibility.Visible; Prog.IsIndeterminate = true;
            var g = new Grabber();
            g.FileFound += f => Dispatcher.BeginInvoke(() => _files.Add(f));
            g.Progress += (page, p, f) => Dispatcher.BeginInvoke(() => StatusText.Text = page == null ? Loc.F("ScanDone", p, f) : Loc.F("Scanning", page, p, f));
            int.TryParse(MaxBox.Text, out var max); if (max <= 0) max = 200;
            int depth = DepthBox.SelectedItem is int d ? d : 1;
            bool same = SameSite.IsChecked == true;
            string exts = ExtBox.Text;
            try { await Task.Run(() => g.RunAsync(url, depth, max, same, exts, _cts.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally
            {
                StatusText.Text = Loc.F("ScanDone", g.PagesVisited, g.FilesFound);
                _cts = null; GoText.Text = Loc.T("StartScan"); GoIcon.Text = "\uE768";
                Prog.Visibility = Visibility.Collapsed; Prog.IsIndeterminate = false;
            }
        }

        void Filter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            var f = FilterBox.Text.Trim();
            _view.Filter = string.IsNullOrEmpty(f) ? null : o => ((GrabbedFile)o).Url.Contains(f, StringComparison.OrdinalIgnoreCase);
        }

        void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            var visible = _view.Cast<GrabbedFile>().ToList();
            bool all = visible.All(x => x.Selected);
            foreach (var x in visible) x.Selected = !all;
        }

        async void Sizes_Click(object sender, RoutedEventArgs e)
        {
            Prog.Visibility = Visibility.Visible; Prog.IsIndeterminate = true;
            try { await Grabber.FillSizesAsync(_view.Cast<GrabbedFile>().Where(x => x.Size < 0).ToList(), CancellationToken.None); }
            finally { Prog.Visibility = Visibility.Collapsed; }
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderBox.Text = d.SelectedPath;
        }

        void Download_Click(object sender, RoutedEventArgs e)
        {
            var sel = _files.Where(f => f.Selected).ToList();
            if (sel.Count == 0) return;
            var q = (QueueBox.SelectedItem as DownloadQueue) ?? App.Manager.Queues.First();
            var root = FolderBox.Text.Trim();
            int basePos = App.Manager.NextQueuePos(q.Id);
            for (int k = sel.Count - 1; k >= 0; k--)
            {
                var f = sel[k];
                var folder = root;
                if (KeepStruct.IsChecked == true)
                {
                    try
                    {
                        var u = new Uri(f.Url);
                        var dir = Path.GetDirectoryName(Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/').Replace('/', '\\')) ?? "";
                        folder = Path.Combine(root, Util.SanitizeFileName(u.Host), string.Join("\\", dir.Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(Util.SanitizeFileName)));
                    }
                    catch { }
                }
                App.Manager.Add(new DownloadItem { Url = f.Url, FileName = f.Name, SaveFolder = folder, QueueId = q.Id, QueuePos = basePos + k, Referer = _referer ?? f.Page, Cookies = _cookies, Status = DownloadStatus.Queued, TotalSize = f.Size }, false);
            }
            App.Manager.StartQueue(q);
            App.Notify(Loc.T("Grabber"), Loc.F("LinksFound", sel.Count) + " → " + q.Name);
            Close();
        }
    }
}
