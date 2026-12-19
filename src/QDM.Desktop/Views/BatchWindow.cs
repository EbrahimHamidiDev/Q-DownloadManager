using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Batch download (WPF BatchWindow): a numbered pattern or a pasted list of links, previewed, then added to a queue.</summary>
    public class BatchWindow : QWindow
    {
        readonly ObservableCollection<GrabbedFile> _rows = new();
        readonly GrabberGrid _grid = new() { RowHeight = 34 };
        readonly TextBox PatternBox = new() { FlowDirection = FlowDirection.LeftToRight, Text = "https://example.com/files/image*.jpg", Margin = new Thickness(0, 0, 0, 10) };
        readonly TextBox FromBox = new() { Width = 70, Text = "1", FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox ToBox = new() { Width = 70, Text = "20", FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox WidthBox = new() { Width = 50, Text = "0", FlowDirection = FlowDirection.LeftToRight };
        readonly CheckBox LettersCheck = new() { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox LinksBox = new()
        {
            Height = 80, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalContentAlignment = VerticalAlignment.Top,
            FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 6, 0, 0)
        };
        readonly TextBox FolderBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly ComboBox QueueBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly TextBlock CountText = new() { Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center };
        readonly CheckBox AutoCat = new() { Margin = new Thickness(16, 0, 0, 0), IsChecked = false, VerticalAlignment = VerticalAlignment.Center };

        public static void Open() => new BatchWindow(null).Show();
        public static void Open(IEnumerable<string> urls) => new BatchWindow(urls).Show();

        public BatchWindow(IEnumerable<string> urls)
        {
            Title = Loc.T("BatchTitle"); Width = 820; Height = 680; MinWidth = 700; MinHeight = 560;
            var m = DownloadManager.Instance;
            ScrollViewer.SetVerticalScrollBarVisibility(LinksBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(LinksBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);

            // check 44 (template column: not sortable), Name 220 and Url * editable like the WPF DataGridTextColumns
            _grid.AddColumn(new GridCol { Header = "", Width = 44, Cell = GrabberGrid.CheckCell });
            _grid.AddColumn(new GridCol { Header = Loc.T("FileName"), Width = 220, Cell = f => GrabberGrid.EditCell(() => f.Name, v => f.Name = v), SortKey = f => f.Name ?? "" });
            _grid.AddColumn(new GridCol { Header = Loc.T("Url"), Star = 1, Cell = f => GrabberGrid.EditCell(() => f.Url, v => f.Url = v), SortKey = f => f.Url ?? "" });
            _grid.SetSource(_rows);

            FolderBox.Text = CoreHost.Settings.DefaultFolder;
            QueueBox.ItemsSource = m.Queues; QueueBox.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DownloadQueue.Name)); QueueBox.SelectedIndex = 0;
            LettersCheck.Content = Loc.T("BatchLetters");
            AutoCat.Content = Loc.T("UseCategoryFolders");
            LinksBox.TextChanged += (_, _) => Set(Util.ExtractUrls(LinksBox.Text ?? ""));
            if (urls != null) LinksBox.Text = string.Join(Environment.NewLine, urls);
            UpdateCount();
            Content = Build();
        }

        void Set(IEnumerable<string> urls)
        {
            _rows.Clear();
            foreach (var u in urls.Where(Util.IsUrl).Distinct())
                _rows.Add(new GrabbedFile { Url = u, Name = Util.FileNameFromUrl(u) });
            UpdateCount();
        }

        void UpdateCount() => CountText.Text = Loc.F("LinksFound", _rows.Count);

        static TextBlock DimL(string key, double left) => new() { Text = Loc.T(key), Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, 6, 0) };

        Control Build()
        {
            // pattern card
            var preview = new Button { Content = Loc.T("BatchPreview"), Margin = new Thickness(14, 0, 0, 0) };
            preview.Click += (_, _) =>
            {
                int.TryParse(FromBox.Text, out var f); int.TryParse(ToBox.Text, out var t); int.TryParse(WidthBox.Text, out var w);
                Set(Grabber.ExpandPattern(PatternBox.Text?.Trim() ?? "", f, t, w, LettersCheck.IsChecked == true));
            };
            var patternRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { DimL("BatchFrom", 0), FromBox, DimL("BatchTo", 14), ToBox, DimL("BatchWidth", 14), WidthBox, LettersCheck, preview } };
            var card1 = new Border { Classes = { "Card" }, Margin = new Thickness(0, 0, 0, 12), Child = new StackPanel { Children = { L("BatchPattern"), PatternBox, patternRow } } };

            // list card
            var clip = new Button { Content = Loc.T("BatchFromClipboard"), Padding = new Thickness(10, 4), FontSize = 12 };
            clip.Click += async (_, _) =>
            {
                try { var t = Clipboard == null ? null : await Clipboard.TryGetTextAsync(); if (!string.IsNullOrEmpty(t)) LinksBox.Text = t; }
                catch (Exception ex) { Log.Error("batch clipboard", ex); }
            };
            var file = new Button { Content = Loc.T("BatchFromFile"), Padding = new Thickness(10, 4), FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
            file.Click += async (_, _) =>
            {
                var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("Text / HTML") { Patterns = new[] { "*.txt", "*.htm", "*.html", "*.csv" } }, new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
                });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) { try { LinksBox.Text = File.ReadAllText(p); } catch (Exception ex) { await Dialog.Info(ex.Message, null, this); } }
            };
            var listHead = new Grid();
            listHead.Children.Add(L("BatchList"));
            listHead.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { clip, file } });
            var card2 = new Border { Classes = { "Card" }, Margin = new Thickness(0, 0, 0, 12), Child = new StackPanel { Children = { listHead, LinksBox } } };
            Grid.SetRow(card2, 1);

            var results = new Border { Classes = { "Card" }, Padding = new Thickness(4), Child = _grid, ClipToBounds = true };
            Grid.SetRow(results, 2);

            // folder + queue
            var browse = new Button { Content = Loc.T("Browse"), Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (r.Count > 0 && r[0].TryGetLocalPath() is string p) FolderBox.Text = p;
            };
            var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            folderRow.Children.Add(FolderBox); Grid.SetColumn(browse, 1); folderRow.Children.Add(browse);
            var row3 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,200"), Margin = new Thickness(0, 12, 0, 0) };
            row3.Children.Add(folderRow); Grid.SetColumn(QueueBox, 2); row3.Children.Add(QueueBox);
            Grid.SetRow(row3, 3);

            // bottom: count + category folders, Cancel / start now (icon) / Add to queue
            var cancel = new Button { Content = Loc.T("Cancel"), IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close();
            var startIcon = new IconView { Kind = "download", Width = 18, Height = 18 };
            startIcon.Bind(IconView.BrushProperty, startIcon.GetResourceObservable("TextBrush"));
            var startNow = new Button { Margin = new Thickness(8, 0), Padding = new Thickness(0), Width = 38, Height = 34, Content = startIcon, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(startNow, Loc.T("StartImmediately"));
            Avalonia.Automation.AutomationProperties.SetName(startNow, Loc.T("StartImmediately"));
            startNow.Click += (_, _) => AddAll(true);
            var add = new Button { Classes = { "PrimaryBtn" }, Content = Loc.T("AddToQueue"), IsDefault = true };
            add.Click += (_, _) => AddAll(false);
            var row4 = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            row4.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { CountText, AutoCat } });
            row4.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, startNow, add } });
            Grid.SetRow(row4, 4);

            return new Grid
            {
                Margin = new Thickness(24, 20, 24, 20),
                RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
                Children = { card1, card2, results, row3, row4 }
            };
        }

        void AddAll(bool start)
        {
            var m = DownloadManager.Instance;
            var q = (QueueBox.SelectedItem as DownloadQueue) ?? m.Queues.First();
            var sel = _rows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) return;
            // queue order follows the list order (items are added last-first so the list view shows them top-down)
            int basePos = m.NextQueuePos(q.Id);
            for (int k = sel.Count - 1; k >= 0; k--)
            {
                var r = sel[k];
                var item = new DownloadItem { Url = r.Url, FileName = r.Name, QueueId = q.Id, QueuePos = basePos + k, Status = start ? DownloadStatus.Queued : DownloadStatus.Paused };
                if (AutoCat.IsChecked != true) item.SaveFolder = FolderBox.Text?.Trim();
                m.Add(item, false);
            }
            if (start) m.StartQueue(q);
            Close();
        }
    }
}
