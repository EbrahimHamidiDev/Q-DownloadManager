using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Port of WPF TorrentWindow: reads a magnet / .torrent (URL or file), lets the user pick files, then adds a torrent download.</summary>
    public class TorrentWindow : QWindow
    {
        public class FileRow : INotifyPropertyChanged
        {
            bool _sel = true;
            public int Index { get; set; }
            public string Path { get; set; }
            public long Size { get; set; }
            public string SizeText => Util.FormatSize(Size);
            public bool Selected { get => _sel; set { if (_sel == value) return; _sel = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); } }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        readonly DownloadItem _prefill;
        byte[] _data;
        MonoTorrent.Torrent _torrent;
        List<FileRow> _rows = new();
        CancellationTokenSource _cts;

        readonly TextBox UrlBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly Button FetchBtn = new() { Classes = { "PrimaryBtn" }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 44 };
        readonly TextBlock TName = new() { Classes = { "H2" }, TextTrimming = TextTrimming.CharacterEllipsis, Text = "—" };
        readonly TextBlock TMeta = new() { Classes = { "Dim" } };
        readonly StackPanel Busy = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
        readonly TextBlock ErrText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 12 };
        readonly TextBlock SelText = new() { Classes = { "Dim" }, Margin = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly ListBox FileList = new();
        readonly TextBox FolderBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly ComboBox QueueBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly Button LaterBtn = new() { Margin = new Thickness(8, 0), IsEnabled = false };
        readonly Button StartBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 150, IsDefault = true, IsEnabled = false };

        public static bool IsTorrentAddress(string url, string fileName = null) =>
            TorrentEngine.IsMagnet(url) ||
            (url ?? "").Split('?')[0].EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ||
            (fileName ?? "").EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

        public static void Open(string addressOrFile, DownloadItem item = null)
        {
            var w = new TorrentWindow(addressOrFile, item);
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        static Grid Cols(string defs, params Control[] kids)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(defs) };
            for (int i = 0; i < kids.Length; i++) { if (kids[i] == null) continue; Grid.SetColumn(kids[i], i); g.Children.Add(kids[i]); }
            return g;
        }
        static T At<T>(T c, int row, Thickness? margin = null) where T : Control { Grid.SetRow(c, row); if (margin is { } m) c.Margin = m; return c; }

        TorrentWindow(string address, DownloadItem prefill)
        {
            _prefill = prefill;
            Title = Loc.T("AddTorrent"); Width = 660; Height = 560; MinWidth = 480; MinHeight = 420; CanResize = true;
            var m = DownloadManager.Instance;

            ErrText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("ErrorBrush"));
            FetchBtn.Content = new Glyph { Code = "\uE72C", Size = 13, Foreground = Brushes.White };
            FetchBtn.Click += (_, _) => Fetch();
            var openFile = new Button { Content = Loc.T("OpenTorrentFile"), Margin = new Thickness(8, 0, 0, 0) };
            openFile.Click += async (_, _) =>
            {
                var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("Torrent (*.torrent)") { Patterns = new[] { "*.torrent" } }, new FilePickerFileType("*.*") { Patterns = new[] { "*" } } }
                });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) { UrlBox.Text = p; Fetch(); }
            };
            Busy.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 140, VerticalAlignment = VerticalAlignment.Center });
            Busy.Children.Add(new TextBlock { Text = Loc.T("TorrentFetching"), Classes = { "Dim" }, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center });

            var all = new Button { Content = Loc.T("TorrentSelectAll"), Padding = new Thickness(10, 3) };
            all.Click += (_, _) => { foreach (var r in _rows) r.Selected = true; UpdateSel(); };
            var none = new Button { Content = Loc.T("TorrentSelectNone"), Padding = new Thickness(10, 3), Margin = new Thickness(6, 0, 0, 0) };
            none.Click += (_, _) => { foreach (var r in _rows) r.Selected = false; UpdateSel(); };
            var filesLabel = L("TorrentFiles"); filesLabel.Margin = new Thickness(0); filesLabel.VerticalAlignment = VerticalAlignment.Center;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { all, none } };
            DockPanel.SetDock(filesLabel, Dock.Left); DockPanel.SetDock(SelText, Dock.Left);
            header.Children.Add(filesLabel); header.Children.Add(SelText); header.Children.Add(btns);

            ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Disabled);
            FileList.ItemContainerTheme = Aero2ItemTheme();
            FileList.ItemTemplate = new FuncDataTemplate<FileRow>((r, _) => RowView(r));
            Grid.SetRow(FileList, 1);
            var files = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, FileList } };

            var browse = new Button { Content = Loc.T("Browse"), Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                IStorageFolder start = null;
                try { if (Directory.Exists(FolderBox.Text)) start = await StorageProvider.TryGetFolderFromPathAsync(FolderBox.Text); } catch { }
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) FolderBox.Text = p;
            };
            QueueBox.ItemTemplate = new FuncDataTemplate<DownloadQueue>((q, _) => new TextBlock { Text = q?.Name });

            var cancel = new Button { Content = Loc.T("Cancel"), IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close();
            LaterBtn.Content = Loc.T("DownloadLater");
            LaterBtn.Click += (_, _) => { var i = Build(); if (i == null) return; m.Add(i, false); Close(); };
            StartBtn.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Glyph { Code = "\uE896", Size = 13, Foreground = Brushes.White, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = Loc.T("StartNow"), VerticalAlignment = VerticalAlignment.Center }
                }
            };
            StartBtn.Click += (_, _) => { var i = Build(); if (i == null) return; m.Add(i, true); Close(); };

            Content = new Grid
            {
                Margin = new Thickness(22, 18, 22, 18),
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto"),
                Children =
                {
                    L("TorrentHint"),
                    At(Cols("*,Auto,Auto", UrlBox, openFile, FetchBtn), 1, new Thickness(0, 0, 0, 12)),
                    At(new Border { Classes = { "Card" }, Padding = new Thickness(12), Child = new StackPanel { Children = { TName, TMeta, Busy, ErrText } } }, 2, new Thickness(0, 0, 0, 10)),
                    At(files, 3, new Thickness(0, 0, 0, 10)),
                    At(Cols("*,12,170",
                        new StackPanel { Children = { L("SaveTo"), Cols("*,Auto", FolderBox, browse) } }, null,
                        new StackPanel { Children = { L("Queue"), QueueBox } }), 4, new Thickness(0, 0, 0, 10)),
                    At(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, LaterBtn, StartBtn } }, 6)
                }
            };

            UrlBox.Text = address ?? "";
            QueueBox.ItemsSource = m.Queues; QueueBox.SelectedIndex = 0;
            FolderBox.Text = m.FolderFor("General");
            FileList.ItemsSource = _rows;

            Opened += async (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(UrlBox.Text))
                    try
                    {
                        var t = Clipboard == null ? null : await Clipboard.TryGetTextAsync();
                        if (TorrentEngine.IsMagnet(t)) UrlBox.Text = t.Trim();
                    }
                    catch { }
                if (!string.IsNullOrWhiteSpace(UrlBox.Text)) Fetch(); else UrlBox.Focus();
            };
            Closed += (_, _) => _cts?.Cancel();
        }

        /// <summary>One file row: switch, path (LTR, ellipsis, tooltip), dim size.</summary>
        Control RowView(FileRow r)
        {
            if (r == null) return new Panel();
            var cb = new CheckBox { IsChecked = r.Selected, VerticalAlignment = VerticalAlignment.Center };
            cb.IsCheckedChanged += (_, _) => { r.Selected = cb.IsChecked == true; UpdateSel(); };
            r.PropertyChanged += (_, _) => { if (cb.IsChecked != r.Selected) cb.IsChecked = r.Selected; };
            var path = new TextBlock { Text = r.Path, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(path, r.Path);
            var size = new TextBlock { Text = r.SizeText, Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center };
            return Cols("Auto,*,Auto", cb, path, size);
        }

        /// <summary>The WPF list uses the stock Windows (Aero2) ListBoxItem look: padding 4,1, 1px border, blue hover / selection.</summary>
        static ControlTheme Aero2ItemTheme()
        {
            var t = new ControlTheme(typeof(ListBoxItem));
            t.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
            t.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent));
            t.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)));
            t.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 1)));
            t.Setters.Add(new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            t.Setters.Add(new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            t.Setters.Add(new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((li, ns) =>
            {
                var cp = new ContentPresenter { Name = "PART_ContentPresenter" };
                cp.Bind(ContentPresenter.ContentProperty, li.GetObservable(ContentControl.ContentProperty));
                cp.Bind(ContentPresenter.ContentTemplateProperty, li.GetObservable(ContentControl.ContentTemplateProperty));
                cp.Bind(ContentPresenter.PaddingProperty, li.GetObservable(TemplatedControl.PaddingProperty));
                cp.Bind(ContentPresenter.HorizontalContentAlignmentProperty, li.GetObservable(ContentControl.HorizontalContentAlignmentProperty));
                cp.Bind(ContentPresenter.VerticalContentAlignmentProperty, li.GetObservable(ContentControl.VerticalContentAlignmentProperty));
                cp.Bind(ContentPresenter.BackgroundProperty, li.GetObservable(TemplatedControl.BackgroundProperty));
                cp.Bind(ContentPresenter.BorderBrushProperty, li.GetObservable(TemplatedControl.BorderBrushProperty));
                cp.Bind(ContentPresenter.BorderThicknessProperty, li.GetObservable(TemplatedControl.BorderThicknessProperty));
                ns.Register(cp.Name, cp);
                return cp;
            })));
            Style S(string pseudo, string bg, string border)
            {
                var s = new Style(x => x.Nesting().Class(pseudo));
                s.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, new SolidColorBrush(Color.Parse(bg))));
                s.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, new SolidColorBrush(Color.Parse(border))));
                return s;
            }
            t.Children.Add(S(":pointerover", "#1F26A0DA", "#A826A0DA"));
            var inactive = new Style(x => x.Nesting().Class(":selected"));
            inactive.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, new SolidColorBrush(Color.Parse("#3DDADADA"))));
            inactive.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, new SolidColorBrush(Color.Parse("#DADADA"))));
            t.Children.Add(inactive);
            var active = new Style(x => x.Nesting().Class(":selected").Class(":focus-within"));
            active.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, new SolidColorBrush(Color.Parse("#3D26A0DA"))));
            active.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, new SolidColorBrush(Color.Parse("#26A0DA"))));
            t.Children.Add(active);
            return t;
        }

        async void Fetch()
        {
            var addr = (UrlBox.Text ?? "").Trim();
            if (addr.Length == 0) return;
            bool ok = TorrentEngine.IsMagnet(addr) || File.Exists(addr) || Util.IsUrl(addr);
            if (!ok) { ErrText.Text = Loc.T("InvalidUrl"); return; }
            _cts?.Cancel(); _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            ErrText.Text = ""; Busy.IsVisible = true; FetchBtn.IsEnabled = false; StartBtn.IsEnabled = LaterBtn.IsEnabled = false;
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
            finally { Busy.IsVisible = false; FetchBtn.IsEnabled = true; }
        }

        void UpdateSel()
        {
            var sel = _rows.Where(r => r.Selected).ToList();
            SelText.Text = Loc.F("TorrentSelected", sel.Count, _rows.Count, Util.FormatSize(sel.Sum(r => r.Size)));
        }

        DownloadItem Build()
        {
            if (_torrent == null || _data == null) return null;
            var sel = _rows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) { _ = Dialog.Info(Loc.T("TorrentNoFiles"), null, this); return null; }
            var addr = (UrlBox.Text ?? "").Trim();
            var item = new DownloadItem
            {
                Kind = DownloadKind.Torrent,
                Url = TorrentEngine.IsMagnet(addr) || Util.IsUrl(addr) ? addr : new Uri(Path.GetFullPath(addr)).AbsoluteUri,
                FileName = _torrent.Files.Count == 1 ? Path.GetFileName(_torrent.Files[0].Path.ToString()) : _torrent.Name,
                SaveFolder = (FolderBox.Text ?? "").Trim(),
                Category = _torrent.Files.Count == 1 ? DownloadManager.Instance.CategoryFor(_torrent.Files[0].Path.ToString()) : "General",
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
    }
}
