using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using QDM.Core;

namespace QDM.Views
{
    /// <summary>Column widths shared by the files header and its rows; narrow windows drop the size column.</summary>
    public class QueueLayout : ObservableObject
    {
        private double _sizeW = 86, _statusW = 210; private Visibility _sizeVis = Visibility.Visible;
        public double SizeW { get => _sizeW; set => Set(ref _sizeW, value); }
        public double StatusW { get => _statusW; set => Set(ref _statusW, value); }
        public Visibility SizeVis { get => _sizeVis; set => Set(ref _sizeVis, value); }
    }

    /// <summary>One queue in the side list.</summary>
    public class QueueRow : ObservableObject
    {
        public DownloadQueue Queue { get; }
        public QueueRow(DownloadQueue q) { Queue = q; }
        private string _name, _sub; private Brush _dot; private double _progress;
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Sub { get => _sub; set => Set(ref _sub, value); }
        public Brush Dot { get => _dot; set => Set(ref _dot, value); }
        public double Progress { get => _progress; set => Set(ref _progress, value); }
    }

    /// <summary>One file of the selected queue: its place in the order and a queue-flavoured status.</summary>
    public class QueueFileRow : ObservableObject
    {
        public DownloadItem Item { get; }
        private int _index; private bool _dragging;
        public QueueFileRow(DownloadItem item, int index) { Item = item; _index = index; item.PropertyChanged += OnItem; }
        public void Detach() => Item.PropertyChanged -= OnItem;
        void OnItem(object s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.Progress) or nameof(DownloadItem.Speed) or nameof(DownloadItem.Error))
            { Raise(nameof(StatusKind)); Raise(nameof(StatusText)); Raise(nameof(ActiveText)); }
        }
        public int Index { get => _index; set { if (Set(ref _index, value)) Raise(nameof(IndexText)); } }
        public string IndexText => Loc.Num(_index);
        public bool Dragging { get => _dragging; set => Set(ref _dragging, value); }
        public string StatusKind => Item.Status switch
        {
            DownloadStatus.Completed => "done",
            DownloadStatus.Error => "error",
            DownloadStatus.Paused => "paused",
            _ => Item.IsActive ? "active" : "idle"
        };
        public string StatusText => Item.Status switch
        {
            DownloadStatus.Completed => Loc.T("q_FileDone"),
            DownloadStatus.Error => Loc.T("st_Error"),
            DownloadStatus.Queued or DownloadStatus.Waiting => Loc.T("q_FilePending"),
            DownloadStatus.Paused => Item.Progress > 0 ? Loc.Status(DownloadStatus.Paused) + "  " + Loc.Digits($"{Item.Progress:0}%") : Loc.T("q_FilePending"),
            _ => Loc.Status(Item.Status)
        };
        public string ActiveText => Item.Status == DownloadStatus.Downloading
            ? $"{Item.Progress:0}%" + (Item.Speed > 0 ? "  " + Util.FormatSize(Item.Speed) + "/s" : "")
            : Loc.Status(Item.Status);
    }

    /// <summary>
    /// Queue manager: queues on the start side, the selected queue's files (drag to reorder) and its schedule.
    /// Replaces the old scheduler window. Changes apply at once; Windows Task Scheduler is synced on close.
    /// </summary>
    public partial class QueueWindow : QWindow
    {
        static QueueWindow _open;
        public static bool AnyOpen => _open != null;

        DownloadManager M => App.Manager;
        readonly ObservableCollection<QueueRow> _queues = new();
        readonly ObservableCollection<QueueFileRow> _files = new();
        readonly Dictionary<DayOfWeek, ToggleButton> _days = new();
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        readonly QueueLayout _lay;
        DownloadQueue _q;
        string _filesSig = "";
        bool _loading, _tasksDirty;

        static readonly Brush GreenB = Frozen("#16A34A"), AmberB = Frozen("#F59E0B"), GreyB = Frozen("#9CA3AF");
        static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        static Brush Tint(Brush b, byte alpha) { var c = ((SolidColorBrush)b).Color; var t = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); t.Freeze(); return t; }

        /// <summary>Opens (or brings forward) the queue manager on a queue; <paramref name="schedule"/> opens the Schedule tab.</summary>
        public static QueueWindow Open(DownloadQueue q = null, bool schedule = false)
        {
            if (_open == null)
            {
                _open = new QueueWindow();
                if (App.MainWin != null && App.MainWin.IsVisible) { try { _open.Owner = App.MainWin; } catch { } }
                _open.Show();
            }
            else
            {
                if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
                _open.Activate();
            }
            _open.Select(q ?? App.Manager.Queues.FirstOrDefault());
            _open.Tabs.SelectedItem = schedule ? _open.TabSched : _open.TabFiles;
            return _open;
        }

        QueueWindow()
        {
            InitializeComponent();
            _lay = (QueueLayout)FindResource("Lay");
            QueueList.ItemsSource = _queues;
            FilesList.ItemsSource = _files;
            ParallelBox.ItemsSource = Enumerable.Range(1, 10).Select(n => new Option { Key = n.ToString(CultureInfo.InvariantCulture), Label = Loc.Num(n) }).ToList();
            RepeatBox.ItemsSource = new[] { QueueRepeat.Once, QueueRepeat.Daily, QueueRepeat.Days }.Select(r => new Option { Key = r.ToString(), Label = Loc.T("rep_" + r) }).ToList();
            AfterBox.ItemsSource = new[] { PostAction.None, PostAction.Exit, PostAction.Sleep, PostAction.Shutdown }.Select(p => new Option { Key = p.ToString(), Label = Loc.T("pa_" + p) }).ToList();
            // Persian week starts on Saturday
            var order = Loc.IsFa
                ? new[] { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                : new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            foreach (var d in order)
            {
                var chip = new ToggleButton { Content = Loc.T("day_" + (int)d), Style = (Style)FindResource("Chip"), Tag = d };
                chip.Click += Day_Click;
                _days[d] = chip;
                DaysPanel.Children.Add(chip);
            }

            SyncQueueRows();
            M.QueuesChanged += OnQueuesChanged;
            M.Queues.CollectionChanged += OnQueuesCollection;
            M.Items.CollectionChanged += OnItemsChanged;
            _timer.Tick += (_, _) => RefreshAll();
            _timer.Start();
            SizeChanged += (_, _) => FitLayout();
            Closed += OnClosed;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F2 && Keyboard.FocusedElement is not TextBox) { Rename_Click(null, null); e.Handled = true; }
            };
        }

        void OnQueuesChanged() => DownloadManager.Ui(RefreshAll);
        void OnQueuesCollection(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => DownloadManager.Ui(() => { SyncQueueRows(); RefreshAll(); });
        void OnItemsChanged(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => DownloadManager.Ui(() => RefreshFiles());

        void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            M.QueuesChanged -= OnQueuesChanged;
            M.Queues.CollectionChanged -= OnQueuesCollection;
            M.Items.CollectionChanged -= OnItemsChanged;
            foreach (var r in _files) r.Detach();
            _files.Clear();
            CommitTimes();
            M.Save();
            if (_tasksDirty) WinTasks.Sync(M.Queues);
            if (_open == this) _open = null;
        }

        void Close_Click(object sender, RoutedEventArgs e) => Close();

        // ---------------------------------------------------------------- layout
        void FitLayout()
        {
            double w = ActualWidth;
            SideCol.Width = new GridLength(w < 760 ? 172 : w < 900 ? 200 : 230);
            _lay.StatusW = w < 760 ? 150 : 210;
            _lay.SizeVis = w < 700 ? Visibility.Collapsed : Visibility.Visible;
            QName.MaxWidth = Math.Max(160, w - SideCol.Width.Value - 260);
        }

        // ---------------------------------------------------------------- queue list
        void SyncQueueRows()
        {
            foreach (var r in _queues.Where(r => !M.Queues.Contains(r.Queue)).ToList()) _queues.Remove(r);
            for (int i = 0; i < M.Queues.Count; i++)
            {
                var q = M.Queues[i];
                var row = _queues.FirstOrDefault(r => r.Queue == q);
                if (row == null) _queues.Insert(Math.Min(i, _queues.Count), new QueueRow(q));
                else if (_queues.IndexOf(row) != i) _queues.Move(_queues.IndexOf(row), Math.Min(i, _queues.Count - 1));
            }
            if (_q != null && !M.Queues.Contains(_q)) Select(M.Queues.FirstOrDefault());
        }

        void Select(DownloadQueue q)
        {
            if (q == null) return;
            var row = _queues.FirstOrDefault(r => r.Queue == q);
            if (row != null && QueueList.SelectedItem != row) QueueList.SelectedItem = row;
            else if (row != null && _q != q) ApplyQueue(q);
            if (row != null) QueueList.ScrollIntoView(row);
        }

        void Queue_Selected(object sender, SelectionChangedEventArgs e)
        {
            if (QueueList.SelectedItem is QueueRow r) ApplyQueue(r.Queue);
        }

        void ApplyQueue(DownloadQueue q)
        {
            CommitTimes();
            _q = q;
            _filesSig = null;
            LoadSchedule();
            RefreshAll();
            Ui.FadeIn(FilesList, 160);
        }

        enum QState { Running, Scheduled, Stopped }
        static QState StateOf(DownloadQueue q) => q.Running ? QState.Running : (q.ScheduleEnabled && q.NextStart(DateTime.Now) != null ? QState.Scheduled : QState.Stopped);

        static (long done, long total, double pct) Bytes(List<DownloadItem> items)
        {
            long done = 0, total = 0;
            foreach (var i in items)
            {
                if (i.TotalSize > 0) { total += i.TotalSize; done += i.Status == DownloadStatus.Completed ? i.TotalSize : Math.Min(i.Downloaded, i.TotalSize); }
            }
            double pct;
            if (total > 0) pct = done * 100.0 / total;
            else pct = items.Count == 0 ? 0 : items.Count(i => i.Status == DownloadStatus.Completed) * 100.0 / items.Count;
            return (done, total, Math.Clamp(pct, 0, 100));
        }

        void RefreshAll()
        {
            if (!IsLoaded && _q == null) return;
            foreach (var r in _queues)
            {
                var q = r.Queue;
                var items = M.QueueItems(q.Id);
                int pending = items.Count(i => i.Status != DownloadStatus.Completed);
                var st = StateOf(q);
                r.Name = q.Name;
                r.Dot = st == QState.Running ? GreenB : st == QState.Scheduled ? AmberB : GreyB;
                string pend = Loc.F("q_Pending", Loc.Num(pending));
                r.Sub = items.Count == 0 && st != QState.Scheduled ? Loc.T("q_Empty")
                    : st == QState.Running ? Loc.T("q_Running") + " · " + pend
                    : st == QState.Scheduled ? Loc.F("q_SchedAt", Loc.Digits(q.StartTime.ToString(@"hh\:mm"))) + " · " + pend
                    : Loc.T("q_Stopped") + " · " + pend;
                r.Progress = Bytes(items).pct;
            }
            RefreshHeader();
            RefreshFiles();
        }

        void RefreshHeader()
        {
            if (_q == null) return;
            var items = M.QueueItems(_q.Id);
            int total = items.Count, done = items.Count(i => i.Status == DownloadStatus.Completed), active = items.Count(i => i.IsActive);
            int pending = total - done - active;
            QName.Text = _q.Name;
            var st = StateOf(_q);
            var col = st == QState.Running ? GreenB : st == QState.Scheduled ? AmberB : GreyB;
            Pill.Background = Tint(col, 0x22);
            PillDot.Fill = col;
            PillText.Foreground = col;
            PillText.Text = Loc.T(st == QState.Running ? "q_Running" : st == QState.Scheduled ? "q_Scheduled" : "q_Stopped");
            SumFiles.Text = Loc.F("q_Files", Loc.Num(total));
            SumDone.Text = Loc.F("q_Completed", Loc.Num(done));
            SumActive.Text = Loc.F("q_Downloading", Loc.Num(active));
            SumPending.Text = Loc.F("q_Pending", Loc.Num(Math.Max(0, pending)));
            var (bd, bt, pct) = Bytes(items);
            var parts = new List<string>();
            // bytes stay left-to-right inside Persian text
            if (bt > 0) parts.Add("\u2066" + Util.FormatSize(bd) + " / " + Util.FormatSize(bt) + "\u2069");
            parts.Add(Loc.Digits($"{pct:0}%"));
            long speed = items.Where(i => i.IsActive).Sum(i => i.Speed);
            long left = items.Where(i => i.Status != DownloadStatus.Completed && i.TotalSize > 0).Sum(i => Math.Max(0, i.TotalSize - i.Downloaded));
            if (_q.Running && speed > 0 && left > 0) parts.Add(Loc.F("q_About", ShortTime(TimeSpan.FromSeconds(left / (double)speed))));
            SumRight.Text = string.Join(" · ", parts);
            QBar.Value = pct;
            StartBtn.IsEnabled = !_q.Running && items.Any(i => i.Status != DownloadStatus.Completed);
            StopBtn.IsEnabled = _q.Running || items.Any(i => i.IsActive || i.Status == DownloadStatus.Queued);
            DeleteBtn.IsEnabled = _q.Id != "main";
            if (!ParallelBox.IsDropDownOpen)
            {
                _loading = true;
                ParallelBox.SelectedIndex = Math.Clamp(_q.MaxParallel, 1, 10) - 1;
                _loading = false;
            }
        }

        static string ShortTime(TimeSpan t)
        {
            if (t.TotalDays >= 99) return "∞";
            string s;
            if (t.TotalHours >= 1) s = Loc.F("t_h", (int)t.TotalHours) + (t.Minutes > 0 ? (Loc.IsFa ? " و " : " ") + Loc.F("t_m", t.Minutes) : "");
            else if (t.TotalMinutes >= 1) s = Loc.F("t_m", (int)Math.Ceiling(t.TotalMinutes));
            else s = Loc.F("t_s", Math.Max(1, (int)t.TotalSeconds));
            return Loc.Digits(s);
        }

        // ---------------------------------------------------------------- files
        void RefreshFiles()
        {
            if (_q == null) return;
            var items = M.QueueItems(_q.Id);
            var sig = _q.Id + "|" + string.Join(",", items.Select(i => i.Id));
            if (sig != _filesSig)
            {
                _filesSig = sig;
                var selIds = FilesList.SelectedItems.OfType<QueueFileRow>().Select(r => r.Item.Id).ToHashSet();
                var old = _files.ToDictionary(r => r.Item.Id);
                var keep = new List<QueueFileRow>();
                for (int k = 0; k < items.Count; k++)
                {
                    if (old.TryGetValue(items[k].Id, out var r)) { r.Index = k + 1; keep.Add(r); old.Remove(items[k].Id); }
                    else keep.Add(new QueueFileRow(items[k], k + 1));
                }
                foreach (var gone in old.Values) gone.Detach();
                // rebuild in place: keeps the list's scroll position
                for (int k = 0; k < keep.Count; k++)
                {
                    int at = _files.IndexOf(keep[k]);
                    if (at < 0) _files.Insert(k, keep[k]);
                    else if (at != k) _files.Move(at, k);
                }
                while (_files.Count > keep.Count) _files.RemoveAt(_files.Count - 1);
                foreach (var r in _files.Where(r => selIds.Contains(r.Item.Id) && !FilesList.SelectedItems.Contains(r)).ToList()) FilesList.SelectedItems.Add(r);
            }
            EmptyText.Text = Loc.T("q_Empty");
            EmptyText.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateFileButtons();
        }

        void UpdateFileButtons()
        {
            var sel = FilesList.SelectedItem as QueueFileRow;
            RemoveBtn.IsEnabled = FilesList.SelectedItems.Count > 0;
            UpBtn.IsEnabled = sel != null && _files.IndexOf(sel) > 0;
            DownBtn.IsEnabled = sel != null && _files.IndexOf(sel) < _files.Count - 1;
        }

        void Files_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateFileButtons();

        void Start_Click(object sender, RoutedEventArgs e) { if (_q != null) { M.StartQueue(_q); RefreshAll(); } }
        void Stop_Click(object sender, RoutedEventArgs e) { if (_q != null) { M.StopQueue(_q); RefreshAll(); } }

        void Parallel_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _q == null || ParallelBox.SelectedItem is not Option o) return;
            _q.MaxParallel = int.Parse(o.Key, CultureInfo.InvariantCulture);
            M.NotifyQueues();
        }

        void AddDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_q == null) return;
            var q = _q;
            var picker = new PickDownloadsWindow(q) { Owner = this };
            if (picker.ShowDialog() == true && picker.Picked.Count > 0)
            {
                M.AddToQueue(picker.Picked, q);
                RefreshAll();
            }
            else if (picker.WantsNew)
            {
                AddUrlWindow.Open(new DownloadItem { Url = "", QueueId = q.Id });
            }
        }

        void RemoveFromQueue_Click(object sender, RoutedEventArgs e)
        {
            var sel = FilesList.SelectedItems.OfType<QueueFileRow>().Select(r => r.Item).ToList();
            if (sel.Count == 0) return;
            M.RemoveFromQueue(sel);
            RefreshAll();
        }

        void Move(int dir)
        {
            if (FilesList.SelectedItem is not QueueFileRow r) return;
            int idx = _files.IndexOf(r), target = idx + dir;
            if (target < 0 || target >= _files.Count) return;
            M.MoveInQueue(r.Item, target);
            RefreshFiles();
            FilesList.SelectedItems.Clear();
            FilesList.SelectedItem = r;
            FilesList.ScrollIntoView(r);
        }
        void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
        void Down_Click(object sender, RoutedEventArgs e) => Move(1);

        void Files_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete) { RemoveFromQueue_Click(null, null); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Up) { Move(-1); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Down) { Move(1); e.Handled = true; }
        }

        void Files_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not QueueFileRow r) return;
            var i = r.Item;
            if (i.Status == DownloadStatus.Completed && System.IO.File.Exists(i.FullPath)) Util.OpenShell(i.FullPath);
            else ProgressWindow.ShowFor(i);
        }

        // ---------------------------------------------------------------- drag & drop reorder
        Point _downAt;
        QueueFileRow _downRow;
        System.Windows.Controls.Primitives.Popup _ghost;
        int _dropIndex = -1;
        const string DragFormat = "QDM.QueueRow";

        static T Ancestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        void Files_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var item = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            _downRow = item?.DataContext as QueueFileRow;
            _downAt = e.GetPosition(FilesList);
        }

        void Files_PreviewMouseUp(object sender, MouseButtonEventArgs e) => _downRow = null;

        void Files_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_downRow == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(FilesList);
            if (Math.Abs(p.Y - _downAt.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(p.X - _downAt.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            var row = _downRow; _downRow = null;
            FilesList.SelectedItems.Clear();
            FilesList.SelectedItem = row;
            row.Dragging = true;
            ShowGhost(row);
            try { DragDrop.DoDragDrop(FilesList, new DataObject(DragFormat, row), DragDropEffects.Move); }
            finally
            {
                row.Dragging = false;
                HideDrop();
                if (_ghost != null) { _ghost.IsOpen = false; _ghost = null; }
            }
        }

        void ShowGhost(QueueFileRow row)
        {
            var content = new ContentPresenter { Content = row, ContentTemplate = (DataTemplate)FindResource("FileRowTemplate") };
            var border = new Border
            {
                Child = content, Height = 34, Width = Math.Max(100, FilesList.ActualWidth - 24),
                Background = (Brush)FindResource("SurfaceBrush"), BorderBrush = (Brush)FindResource("AccentBrush"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6),
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 270, Opacity = 0.25 }, Margin = new Thickness(8, 0, 8, 12),
                FlowDirection = Loc.Instance.Flow, IsHitTestVisible = false
            };
            // the row shown in the ghost must not look dimmed like its source
            content.DataContext = row;
            _ghost = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true, IsHitTestVisible = false, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = FilesList, Child = border, HorizontalOffset = 0, VerticalOffset = _downAt.Y - 17, IsOpen = true
            };
        }

        void Files_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DragFormat)) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var y = e.GetPosition(FilesList).Y;
            if (_ghost != null) _ghost.VerticalOffset = y - 17;
            AutoScroll(y);
            // find the gap the pointer is over
            int index = _files.Count; double lineY = -1, lastBottom = 0;
            for (int k = 0; k < _files.Count; k++)
            {
                if (FilesList.ItemContainerGenerator.ContainerFromIndex(k) is not FrameworkElement c || !c.IsVisible) continue;
                var top = c.TranslatePoint(new Point(0, 0), FilesList).Y;
                lastBottom = top + c.ActualHeight;
                if (y < top + c.ActualHeight / 2) { index = k; lineY = top; break; }
            }
            if (lineY < 0) lineY = lastBottom;
            _dropIndex = index;
            var dragged = e.Data.GetData(DragFormat) as QueueFileRow;
            int from = dragged == null ? -1 : _files.IndexOf(dragged);
            bool noMove = from >= 0 && (index == from || index == from + 1);
            if (noMove) { DropLine.Visibility = Visibility.Collapsed; return; }
            var inLayer = FilesList.TranslatePoint(new Point(0, lineY), DropLayer).Y;
            DropLine.Width = Math.Max(0, DropLayer.ActualWidth - 4);
            DropLine.Height = 6;
            Canvas.SetLeft(DropLine, 2);
            Canvas.SetTop(DropLine, Math.Max(0, inLayer - 3));
            DropLine.Visibility = Visibility.Visible;
        }

        void AutoScroll(double y)
        {
            var sv = FindChild<ScrollViewer>(FilesList);
            if (sv == null) return;
            if (y < 24) sv.ScrollToVerticalOffset(sv.VerticalOffset - 8);
            else if (y > FilesList.ActualHeight - 24) sv.ScrollToVerticalOffset(sv.VerticalOffset + 8);
        }

        static T FindChild<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t) return t;
                var r = FindChild<T>(c);
                if (r != null) return r;
            }
            return null;
        }

        void Files_DragLeave(object sender, DragEventArgs e)
        {
            var p = e.GetPosition(FilesList);
            if (p.Y < 0 || p.Y > FilesList.ActualHeight || p.X < 0 || p.X > FilesList.ActualWidth) HideDrop();
        }

        void HideDrop() { DropLine.Visibility = Visibility.Collapsed; _dropIndex = -1; }

        void Files_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DragFormat) is not QueueFileRow row) return;
            int from = _files.IndexOf(row), to = _dropIndex;
            HideDrop();
            if (from < 0 || to < 0) return;
            if (to > from) to--;
            if (to == from) return;
            M.MoveInQueue(row.Item, to);
            RefreshFiles();
            FilesList.SelectedItem = row;
            e.Handled = true;
        }

        // ---------------------------------------------------------------- queue buttons
        void NewQueue_Click(object sender, RoutedEventArgs e)
        {
            var name = Dialog.Prompt(Loc.T("NewQueue"), Loc.T("QueueName"), M.UniqueQueueName());
            if (string.IsNullOrWhiteSpace(name)) return;
            var q = M.NewQueue(name);
            SyncQueueRows();
            Select(q);
            Tabs.SelectedItem = TabFiles;
        }

        void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (_q == null) return;
            var name = Dialog.Prompt(Loc.T("RenameQueue"), Loc.T("QueueName"), _q.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            _q.Name = name.Trim();
            _tasksDirty = true;   // the task's description carries the name
            M.NotifyQueues();
        }

        void QueueList_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null) Rename_Click(null, null);
        }

        void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_q == null) return;
            if (_q.Id == "main") { Dialog.Info(Loc.T("CantDeleteMain")); return; }
            if (!Dialog.Confirm(Loc.F("DeleteQueueConfirm", _q.Name))) return;
            var q = _q;
            int idx = M.Queues.IndexOf(q);
            M.DeleteQueue(q);
            SyncQueueRows();
            Select(M.Queues[Math.Clamp(idx - 1, 0, M.Queues.Count - 1)]);
        }

        // ---------------------------------------------------------------- schedule
        void LoadSchedule()
        {
            if (_q == null) return;
            _loading = true;
            AutoStartCheck.IsChecked = _q.ScheduleEnabled;
            StartBox.Text = _q.StartTime.ToString(@"hh\:mm");
            RepeatBox.SelectedItem = ((IEnumerable<Option>)RepeatBox.ItemsSource).First(o => o.Key == _q.Repeat.ToString());
            foreach (var kv in _days) kv.Value.IsChecked = _q.Days.Contains(kv.Key);
            DaysPanel.Visibility = _q.Repeat == QueueRepeat.Days ? Visibility.Visible : Visibility.Collapsed;
            RunClosedCheck.IsChecked = _q.RunWhenClosed;
            AutoStopCheck.IsChecked = _q.StopEnabled;
            StopBox.Text = _q.StopTime.ToString(@"hh\:mm");
            AfterBox.SelectedItem = ((IEnumerable<Option>)AfterBox.ItemsSource).FirstOrDefault(o => o.Key == _q.AfterDone.ToString())
                ?? ((IEnumerable<Option>)AfterBox.ItemsSource).First();
            _loading = false;
            UpdateNextRun();
        }

        void UpdateNextRun()
        {
            if (_q == null) return;
            var next = _q.NextStart(DateTime.Now);
            NextRunText.Text = next is DateTime t
                ? Loc.F("NextRun", Loc.Digits(t.ToString(t.Date == DateTime.Today ? "HH:mm" : "yyyy/MM/dd  HH:mm", CultureInfo.InvariantCulture)))
                : Loc.T("NoNextRun");
            NextRunText.Visibility = _q.ScheduleEnabled ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>"Once" fires at the next time the clock reads the start time.</summary>
        void FixOnceDate()
        {
            if (_q.Repeat != QueueRepeat.Once) return;
            var now = DateTime.Now;
            _q.OnceDate = now.Date + _q.StartTime > now ? now.Date : now.Date.AddDays(1);
        }

        void SchedChanged()
        {
            _q.LastStartFired = DateTime.MinValue; _q.LastStopFired = DateTime.MinValue;
            _tasksDirty = true;
            M.NotifyQueues();
            UpdateNextRun();
        }

        void Sched_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || _q == null) return;
            _q.ScheduleEnabled = AutoStartCheck.IsChecked == true;
            _q.RunWhenClosed = RunClosedCheck.IsChecked == true;
            _q.StopEnabled = AutoStopCheck.IsChecked == true;
            CommitTimes(silent: true);
            FixOnceDate();
            SchedChanged();
        }

        void RunClosedLabel_Click(object sender, MouseButtonEventArgs e)
        {
            if (!RunClosedCheck.IsEnabled) return;
            RunClosedCheck.IsChecked = RunClosedCheck.IsChecked != true;
            Sched_Changed(RunClosedCheck, null);
        }

        void Repeat_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _q == null || RepeatBox.SelectedItem is not Option o) return;
            _q.Repeat = Enum.Parse<QueueRepeat>(o.Key);
            DaysPanel.Visibility = _q.Repeat == QueueRepeat.Days ? Visibility.Visible : Visibility.Collapsed;
            if (_q.Repeat == QueueRepeat.Days && _q.Days.Count == 0)
            {
                _q.Days = Enum.GetValues<DayOfWeek>().ToList();
                foreach (var kv in _days) kv.Value.IsChecked = true;
            }
            FixOnceDate();
            SchedChanged();
        }

        void Day_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || _q == null) return;
            _q.Days = _days.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            SchedChanged();
        }

        void After_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _q == null || AfterBox.SelectedItem is not Option o) return;
            _q.AfterDone = Enum.Parse<PostAction>(o.Key);
            M.NotifyQueues();
        }

        static bool TryTime(string text, out TimeSpan t)
        {
            t = default;
            text = (text ?? "").Trim();
            // accept Persian digits and "2", "230", "2.30" as well
            text = new string(text.Select(c => c >= '\u06F0' && c <= '\u06F9' ? (char)('0' + (c - '\u06F0')) : c >= '\u0660' && c <= '\u0669' ? (char)('0' + (c - '\u0660')) : c == '.' || c == '٫' ? ':' : c).ToArray());
            if (!text.Contains(':') && int.TryParse(text, out var n))
            {
                if (n >= 0 && n <= 23) { t = new TimeSpan(n, 0, 0); return true; }
                if (n >= 100 && n <= 2359 && n % 100 < 60) { t = new TimeSpan(n / 100, n % 100, 0); return true; }
                return false;
            }
            return TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm", @"h\:m" }, CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1);
        }

        /// <summary>Reads both time boxes; an invalid entry goes back to the saved time.</summary>
        void CommitTimes(bool silent = false)
        {
            if (_q == null || _loading) return;
            bool changed = false, bad = false;
            if (TryTime(StartBox.Text, out var st)) { if (st != _q.StartTime) { _q.StartTime = st; changed = true; } }
            else bad = true;
            if (TryTime(StopBox.Text, out var sp)) { if (sp != _q.StopTime) { _q.StopTime = sp; changed = true; } }
            else bad = true;
            _loading = true;
            StartBox.Text = _q.StartTime.ToString(@"hh\:mm");
            StopBox.Text = _q.StopTime.ToString(@"hh\:mm");
            _loading = false;
            if (bad && !silent && IsVisible) Dialog.Info(Loc.T("InvalidTime"));
            if (changed) { FixOnceDate(); SchedChanged(); }
        }

        void Time_LostFocus(object sender, RoutedEventArgs e) => CommitTimes();
        void Time_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitTimes(); e.Handled = true; } }
    }

    /// <summary>Lists unfinished downloads that are not in the queue yet; "New address…" opens Add URL with the queue preselected.</summary>
    public class PickDownloadsWindow : QWindow
    {
        public List<DownloadItem> Picked { get; } = new();
        public bool WantsNew { get; private set; }

        class Row : ObservableObject
        {
            private bool _sel;
            public DownloadItem Item { get; init; }
            public string QueueName { get; init; }
            public bool Selected { get => _sel; set => Set(ref _sel, value); }
        }

        public PickDownloadsWindow(DownloadQueue q)
        {
            Title = Loc.F("PickDownloads", q.Name);
            Width = 620; Height = 480; MinWidth = 460; MinHeight = 320;
            var m = App.Manager;
            var rows = m.Items.Where(i => i.QueueId != q.Id && i.Status != DownloadStatus.Completed)
                .OrderByDescending(i => i.Added)
                .Select(i => new Row { Item = i, QueueName = m.Queues.FirstOrDefault(x => x.Id == i.QueueId)?.Name ?? Loc.T("NoQueue") }).ToList();

            var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
            var head = new TextBlock { Text = Loc.T("PickDownloadsHint"), Style = (Style)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
            var newBtn = new Button { Content = Loc.T("NewAddress"), MinWidth = 110 };
            newBtn.Click += (_, _) => { WantsNew = true; DialogResult = false; };
            DockPanel.SetDock(newBtn, Dock.Left); buttons.Children.Add(newBtn);
            var add = new Button { Content = Loc.T("Add"), Style = (Style)FindResource("PrimaryBtn"), MinWidth = 100, IsDefault = true, IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(add, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(add); buttons.Children.Add(cancel);

            var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(4) };
            if (rows.Count == 0)
                card.Child = new TextBlock { Text = Loc.T("NoCandidates"), Style = (Style)FindResource("Dim"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) };
            else
            {
                var list = new ListBox { ItemsSource = rows, ItemContainerStyle = (Style)FindResource("NavItem"), SelectionMode = SelectionMode.Extended };
                var f = new FrameworkElementFactory(typeof(Grid));
                FrameworkElementFactory Col(GridLength w) { var c = new FrameworkElementFactory(typeof(ColumnDefinition)); c.SetValue(ColumnDefinition.WidthProperty, w); return c; }
                f.AppendChild(Col(new GridLength(30))); f.AppendChild(Col(new GridLength(28))); f.AppendChild(Col(new GridLength(1, GridUnitType.Star))); f.AppendChild(Col(GridLength.Auto)); f.AppendChild(Col(GridLength.Auto));
                var cb = new FrameworkElementFactory(typeof(CheckBox));
                cb.SetValue(StyleProperty, FindResource("Tick"));
                cb.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                cb.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("Selected") { Mode = System.Windows.Data.BindingMode.TwoWay, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged });
                f.AppendChild(cb);
                var ic = new FrameworkElementFactory(typeof(IconView));
                ic.SetValue(Grid.ColumnProperty, 1); ic.SetValue(IconView.TileProperty, true); ic.SetValue(WidthProperty, 20.0); ic.SetValue(HeightProperty, 20.0);
                ic.SetBinding(IconView.KindProperty, new System.Windows.Data.Binding("Item.IconKind"));
                ic.SetResourceReference(IconView.BrushProperty, "InkBrush");
                f.AppendChild(ic);
                var name = new FrameworkElementFactory(typeof(TextBlock));
                name.SetValue(Grid.ColumnProperty, 2); name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(MarginProperty, new Thickness(4, 0, 10, 0));
                name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Item.FileName"));
                f.AppendChild(name);
                var qn = new FrameworkElementFactory(typeof(TextBlock));
                qn.SetValue(Grid.ColumnProperty, 3); qn.SetValue(StyleProperty, FindResource("Dim")); qn.SetValue(MarginProperty, new Thickness(0, 0, 12, 0)); qn.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                qn.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("QueueName"));
                f.AppendChild(qn);
                var sz = new FrameworkElementFactory(typeof(TextBlock));
                sz.SetValue(Grid.ColumnProperty, 4); sz.SetValue(StyleProperty, FindResource("Dim")); sz.SetValue(FlowDirectionProperty, FlowDirection.LeftToRight); sz.SetValue(WidthProperty, 76.0);
                sz.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right); sz.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                sz.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Item.SizeText"));
                f.AppendChild(sz);
                list.ItemTemplate = new DataTemplate { VisualTree = f };
                // clicking a row ticks it; Space ticks the selection
                list.MouseDoubleClick += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is Row r) r.Selected = !r.Selected; };
                list.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Space) return;
                    var sel = list.SelectedItems.OfType<Row>().ToList();
                    bool to = sel.Any(r => !r.Selected);
                    foreach (var r in sel) r.Selected = to;
                    e.Handled = true;
                };
                foreach (var r in rows) r.PropertyChanged += (_, _) => add.IsEnabled = rows.Any(x => x.Selected);
                card.Child = list;
            }
            root.Children.Add(card);
            add.Click += (_, _) => { Picked.AddRange(rows.Where(r => r.Selected).Select(r => r.Item)); DialogResult = true; };
            Content = root;
        }
    }
}
