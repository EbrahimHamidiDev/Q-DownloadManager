using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Site grabber (WPF GrabberWindow): crawl a start page and pick files to download, or show the links the browser sent.</summary>
    public class GrabberWindow : QWindow
    {
        sealed class Option { public string Key, Label; public override string ToString() => Label; }

        readonly ObservableCollection<GrabbedFile> _files = new();
        readonly GrabberGrid _grid = new() { RowHeight = 36 };
        readonly TextBox UrlBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly Button GoBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        readonly Glyph GoIcon = new() { Code = "\uE768", Size = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock GoText = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly ComboBox PresetBox = new() { Width = 200 };
        readonly TextBox ExtBox = new() { Width = 300, FlowDirection = FlowDirection.LeftToRight };
        readonly ComboBox DepthBox = new() { Width = 70 };
        readonly TextBox MaxBox = new() { Width = 80, Text = "200", FlowDirection = FlowDirection.LeftToRight };
        readonly CheckBox SameSite = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
        readonly ProgressBar Prog = new() { Width = 120, IsVisible = false, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock StatusText = new() { Classes = { "Dim" }, MaxWidth = 520, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox FilterBox = new() { Padding = new Thickness(30, 6, 8, 6) };
        readonly TextBox FolderBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly ComboBox QueueBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly CheckBox KeepStruct = new() { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        CancellationTokenSource _cts;
        string _referer, _cookies;

        public static void Open(string url = null)
        {
            var w = new GrabberWindow(null);
            if (!string.IsNullOrEmpty(url)) w.UrlBox.Text = url;
            w.Show();
        }
        public static void Open(BrowserRequest r) => new GrabberWindow(r).Show();

        /// <summary>The window itself (for callers that want to drive it, e.g. tests).</summary>
        public GrabberWindow(BrowserRequest fromBrowser)
        {
            Title = Loc.T("GrabberTitle"); Width = 960; Height = 720; MinWidth = 760; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var m = DownloadManager.Instance;

            // grid columns: check 44 (sorts by selection), Name 2*, Type 70, Size 90 (sorts by bytes), Url 3*
            _grid.AddColumn(new GridCol { Header = "", Width = 44, Cell = GrabberGrid.CheckCell, SortKey = f => f.Selected });
            _grid.AddColumn(new GridCol { Header = Loc.T("FileName"), Star = 2, Cell = f => GrabberGrid.TextCell(() => f.Name, true), SortKey = f => f.Name ?? "" });
            _grid.AddColumn(new GridCol { Header = Loc.T("Type"), Width = 70, Cell = f => GrabberGrid.TextCell(() => f.Ext, true), SortKey = f => f.Ext ?? "" });
            _grid.AddColumn(new GridCol { Header = Loc.T("ColSize"), Width = 90, Cell = SizeCell, SortKey = f => f.Size });
            _grid.AddColumn(new GridCol { Header = Loc.T("Url"), Star = 3, Cell = f => GrabberGrid.TextCell(() => f.Url, true), SortKey = f => f.Url ?? "" });
            _grid.SetSource(_files);

            PresetBox.ItemsSource = Grabber.Presets.Keys.Select(k => new Option { Key = k, Label = Loc.T(k) }).ToList();
            PresetBox.SelectionChanged += (_, _) => { if (PresetBox.SelectedItem is Option o) ExtBox.Text = Grabber.Presets[o.Key]; };
            PresetBox.SelectedIndex = 0;
            DepthBox.ItemsSource = new[] { 0, 1, 2, 3, 4, 5, 8, 10 }; DepthBox.SelectedItem = 1;
            QueueBox.ItemsSource = m.Queues; QueueBox.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DownloadQueue.Name)); QueueBox.SelectedIndex = 0;
            FolderBox.Text = Path.Combine(CoreHost.Settings.DefaultFolder, "Grabber");
            GoText.Text = Loc.T("StartScan");
            SameSite.Content = Loc.T("SameSite");
            KeepStruct.Content = Loc.T("KeepStructure");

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

            GoBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { GoIcon, GoText } };
            GoBtn.Click += (_, _) => Go();
            FilterBox.TextChanged += (_, _) =>
            {
                var f = FilterBox.Text?.Trim();
                _grid.SetFilter(string.IsNullOrEmpty(f) ? null : x => x.Url.Contains(f, StringComparison.OrdinalIgnoreCase));
            };
            Closed += (_, _) => _cts?.Cancel();
            Content = Build();
        }

        static Control SizeCell(GrabbedFile f)
        {
            var t = new TextBlock { Text = f.SizeText, Classes = { "Cell" }, FlowDirection = FlowDirection.LeftToRight };
            void OnProp(object s, System.ComponentModel.PropertyChangedEventArgs e)
            { if (e.PropertyName == nameof(GrabbedFile.SizeText)) DownloadManager.Ui(() => t.Text = f.SizeText); }
            t.AttachedToVisualTree += (_, _) => { f.PropertyChanged -= OnProp; f.PropertyChanged += OnProp; t.Text = f.SizeText; };
            t.DetachedFromVisualTree += (_, _) => f.PropertyChanged -= OnProp;
            return t;
        }

        static StackPanel Field(string key, Control c) => new() { Margin = new Thickness(0, 0, 14, 0), Children = { L(key), c } };

        Control Build()
        {
            // card 1: start page + options
            var urlRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 12) };
            urlRow.Children.Add(UrlBox); Grid.SetColumn(GoBtn, 1); urlRow.Children.Add(GoBtn);
            var wrap = new WrapPanel { Children = { Field("Preset", PresetBox), Field("FileTypes", ExtBox), Field("Depth", DepthBox), Field("MaxPages", MaxBox), SameSite } };
            var card1 = new Border { Classes = { "Card" }, Margin = new Thickness(0, 0, 0, 12), Child = new StackPanel { Children = { L("StartPage"), urlRow, wrap } } };

            // status row: progress + status (left), filter / select all / sizes (right)
            var filterIcon = new Glyph { Code = "\uE71C", Size = 12, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0), IsHitTestVisible = false };
            filterIcon.Bind(Glyph.ForegroundProperty, filterIcon.GetResourceObservable("TextDimBrush"));
            var selAll = new Button { Content = Loc.T("SelectAll"), Padding = new Thickness(10, 5), Margin = new Thickness(8, 0, 0, 0) };
            selAll.Click += (_, _) =>
            {
                var visible = _grid.Visible.ToList();
                bool all = visible.All(x => x.Selected);
                foreach (var x in visible) x.Selected = !all;
            };
            var sizes = new Button { Content = Loc.T("ColSize"), Padding = new Thickness(10, 5), Margin = new Thickness(6, 0, 0, 0) };
            sizes.Click += async (_, _) =>
            {
                Prog.IsVisible = true; Prog.IsIndeterminate = true;
                var list = _grid.Visible.Where(x => x.Size < 0).ToList();
                try { await Task.Run(() => Grabber.FillSizesAsync(list, CancellationToken.None)); }
                catch (Exception ex) { Log.Error("grabber sizes", ex); }
                finally { if (_cts == null) { Prog.IsVisible = false; Prog.IsIndeterminate = false; } }
            };
            var statusRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            statusRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { Prog, StatusText } });
            statusRow.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { new Panel { Width = 200, Children = { FilterBox, filterIcon } }, selAll, sizes }
            });
            Grid.SetRow(statusRow, 1);

            var results = new Border { Classes = { "Card" }, Padding = new Thickness(4), Child = _grid, ClipToBounds = true };
            Grid.SetRow(results, 2);

            // bottom: folder + browse, queue, keep structure, download selected
            var browse = new Button { Content = Loc.T("Browse"), Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) FolderBox.Text = p;
            };
            var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            folderRow.Children.Add(FolderBox); Grid.SetColumn(browse, 1); folderRow.Children.Add(browse);
            var dlIcon = new Glyph { Code = "\uE896", Size = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var dl = new Button { Classes = { "PrimaryBtn" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dlIcon, new TextBlock { Text = Loc.T("DownloadSelected"), VerticalAlignment = VerticalAlignment.Center } } } };
            dl.Click += (_, _) => Download();
            var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Children = { KeepStruct, dl } };
            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,180,Auto"), Margin = new Thickness(0, 14, 0, 0) };
            bottom.Children.Add(folderRow);
            Grid.SetColumn(QueueBox, 2); bottom.Children.Add(QueueBox);
            Grid.SetColumn(right, 3); bottom.Children.Add(right);
            Grid.SetRow(bottom, 3);

            return new Grid
            {
                Margin = new Thickness(24, 20, 24, 20),
                RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
                Children = { card1, statusRow, results, bottom }
            };
        }

        async void Go()
        {
            if (_cts != null) { _cts.Cancel(); return; }
            var url = UrlBox.Text?.Trim() ?? "";
            if (!Util.IsUrl(url)) { await Dialog.Info(Loc.T("InvalidUrl"), null, this); return; }
            _files.Clear();
            _cts = new CancellationTokenSource();
            GoText.Text = Loc.T("StopScan"); GoIcon.Code = "\uE71A";
            Prog.IsVisible = true; Prog.IsIndeterminate = true;
            var g = new Grabber();
            g.FileFound += f => Dispatcher.UIThread.Post(() => _files.Add(f));
            g.Progress += (page, p, f) => Dispatcher.UIThread.Post(() => StatusText.Text = page == null ? Loc.F("ScanDone", p, f) : Loc.F("Scanning", page, p, f));
            int.TryParse(MaxBox.Text, out var max); if (max <= 0) max = 200;
            int depth = DepthBox.SelectedItem is int d ? d : 1;
            bool same = SameSite.IsChecked == true;
            string exts = ExtBox.Text;
            var ct = _cts.Token;
            try { await Task.Run(() => g.RunAsync(url, depth, max, same, exts, ct)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally
            {
                // let the queued FileFound posts land before the final count
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                StatusText.Text = Loc.F("ScanDone", g.PagesVisited, g.FilesFound);
                _cts = null; GoText.Text = Loc.T("StartScan"); GoIcon.Code = "\uE768";
                Prog.IsVisible = false; Prog.IsIndeterminate = false;
            }
        }

        void Download()
        {
            var m = DownloadManager.Instance;
            var sel = _files.Where(f => f.Selected).ToList();
            if (sel.Count == 0) return;
            var q = (QueueBox.SelectedItem as DownloadQueue) ?? m.Queues.First();
            var root = FolderBox.Text?.Trim() ?? "";
            int basePos = m.NextQueuePos(q.Id);
            for (int k = sel.Count - 1; k >= 0; k--)
            {
                var f = sel[k];
                var folder = root;
                if (KeepStruct.IsChecked == true)
                {
                    try
                    {
                        var u = new Uri(f.Url);
                        var dir = Path.GetDirectoryName(Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/')) ?? "";
                        var parts = dir.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(Util.SanitizeFileName);
                        folder = Path.Combine(new[] { root, Util.SanitizeFileName(u.Host) }.Concat(parts).ToArray());
                    }
                    catch { }
                }
                m.Add(new DownloadItem { Url = f.Url, FileName = f.Name, SaveFolder = folder, QueueId = q.Id, QueuePos = basePos + k, Referer = _referer ?? f.Page, Cookies = _cookies, Status = DownloadStatus.Queued, TotalSize = f.Size }, false);
            }
            m.StartQueue(q);
            CoreHost.Notify(Loc.T("Grabber"), Loc.F("LinksFound", sel.Count) + " → " + q.Name);
            Close();
        }
    }
}
