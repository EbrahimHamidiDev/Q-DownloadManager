using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using QDM.Core;

namespace QDM.Views
{
    public class ConnRow
    {
        public string No { get; set; }
        public string Range { get; set; }
        public string Done { get; set; }
        public string State { get; set; }
    }

    /// <summary>IDM-style download window: status, speed limiter and on-completion tabs, the bar, and on demand
    /// a real map of the file's segments, a live speed graph and the connection table.</summary>
    public partial class ProgressWindow : QWindow
    {
        static readonly Dictionary<string, ProgressWindow> Opened = new();
        public static bool AnyOpen => Opened.Count > 0;
        private readonly DownloadItem _item;
        private readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly Queue<double> _samples = new();
        private List<(double x, double w, int no, Segment s)> _segRects = new();
        private bool _loading = true;
        private ToolTip _segTip;

        /// <summary>Opens (or brings back) the download window. <paramref name="user"/> is false when the engine opens it
        /// on its own (a download starting or resuming): a window the user hid stays hidden then, and with
        /// "start new download windows hidden" a new window starts hidden.</summary>
        public static void ShowFor(DownloadItem item, bool user = true)
        {
            if (item == null) return;
            if (Opened.TryGetValue(item.Id, out var w))
            {
                if (w._hidden) { if (user) w.RestoreFromHide(); return; }
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate(); return;
            }
            w = new ProgressWindow(item);
            Opened[item.Id] = w;
            if (!user && App.Settings.StartDownloadWindowsHidden && App.TrayAvailable) { w._hidden = true; w._order = ++_hideSeq; HiddenChanged?.Invoke(); }
            else w.Show();
        }

        // ---------------------------------------------------------------- hide: the window goes away, the download keeps going
        static long _hideSeq;
        bool _hidden;
        long _order;
        double? _hideLeft, _hideTop;
        /// <summary>Raised whenever a download window is hidden, brought back or closed.</summary>
        public static event Action HiddenChanged;
        /// <summary>Downloads whose window is hidden, most recently hidden first.</summary>
        public static List<DownloadItem> HiddenItems => Opened.Values.Where(w => w._hidden).OrderByDescending(w => w._order).Select(w => w._item).ToList();
        public static bool IsHidden(DownloadItem item) => item != null && Opened.TryGetValue(item.Id, out var w) && w._hidden;
        public static void Restore(DownloadItem item) { if (item != null && Opened.TryGetValue(item.Id, out var w)) w.RestoreFromHide(); }
        public static void RestoreAll() { foreach (var w in Opened.Values.Where(x => x._hidden).ToList()) w.RestoreFromHide(); }

        void HideBtn_Click(object s, RoutedEventArgs e) => HideToTray();
        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Close_Click(object s, RoutedEventArgs e) => Close();   // same as the old system X: closes the window, the download keeps going

        void HideToTray()
        {
            // no notification-area icon (Explorer not running): minimise instead so the window is never lost
            if (!App.TrayAvailable) { WindowState = WindowState.Minimized; return; }
            if (WindowState == WindowState.Normal) { _hideLeft = Left; _hideTop = Top; }
            _hidden = true; _order = ++_hideSeq;
            Hide();
            HiddenChanged?.Invoke();
        }

        void RestoreFromHide()
        {
            bool was = _hidden;
            _hidden = false;
            if (_hideLeft != null) { WindowStartupLocation = WindowStartupLocation.Manual; Left = _hideLeft.Value; Top = _hideTop.Value; }
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate(); Topmost = true; Topmost = false;
            if (was) HiddenChanged?.Invoke();
        }

        /// <summary>Settings › Appearance can hide the parts map and the speed graph.</summary>
        public static void ApplyVisualsToAll() { foreach (var w in Opened.Values) w.ApplyVisuals(); }
        void ApplyVisuals()
        {
            MapBox.Visibility = App.Settings.ShowSegmentMap ? Visibility.Visible : Visibility.Collapsed;
            GraphBox.Visibility = App.Settings.ShowSpeedGraph ? Visibility.Visible : Visibility.Collapsed;
            GraphBox.Margin = new Thickness(0, App.Settings.ShowSegmentMap ? 8 : 0, 0, 0);
        }

        public static void CloseFor(DownloadItem item)
        {
            if (item != null && Opened.TryGetValue(item.Id, out var w)) w.Close();
        }

        ProgressWindow(DownloadItem item)
        {
            InitializeComponent();
            Owner = null; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _item = item;
            Localize();
            ApplyVisuals();
            AfterBox.ItemsSource = Enum.GetValues(typeof(PostAction)).Cast<PostAction>().Select(p => new Option { Key = p.ToString(), Label = Loc.T("pa_" + p) }).ToList();
            AfterBox.SelectedIndex = (int)App.Manager.AfterAllDone;
            LimitChk.IsChecked = item.SpeedLimit > 0;
            LimitBox.Text = item.SpeedLimit > 0 ? (item.SpeedLimit / 1024).ToString() : "512";
            ShowDoneChk.IsChecked = App.Settings.ShowCompleteDialog;
            OpenWhenDoneChk.IsChecked = item.OpenWhenDone;
            ShowDoneChk.Click += (_, _) => { App.Settings.ShowCompleteDialog = ShowDoneChk.IsChecked == true; App.Manager.MarkDirty(); };
            OpenWhenDoneChk.Click += (_, _) => { _item.OpenWhenDone = OpenWhenDoneChk.IsChecked == true; App.Manager.MarkDirty(); };
            App.Manager.AfterAllChanged += SyncAfter;
            _t.Tick += (_, _) => Refresh();
            _t.Start();
            Closed += (_, _) => { _t.Stop(); Opened.Remove(item.Id); App.Manager.AfterAllChanged -= SyncAfter; if (_hidden) { _hidden = false; HiddenChanged?.Invoke(); } };
            HideBtn.ToolTip = Loc.T("HideTip");
            Loaded += (_, _) => { _loading = false; Refresh(); StartShine(); };
            SegCanvas.SizeChanged += (_, _) => { if (Details.Visibility == Visibility.Visible) DrawSegments(); };
            Graph.SizeChanged += (_, _) => { if (Details.Visibility == Visibility.Visible) DrawGraph(); };
        }

        void Localize()
        {
            TabStatus.Header = Loc.T("pt_Status"); TabLimit.Header = Loc.T("pt_Limit"); TabAfter.Header = Loc.T("pt_After");
            KStatus.Text = Loc.T("Status_"); KSize.Text = Loc.T("FileSize"); KDone.Text = Loc.T("Downloaded");
            KRate.Text = Loc.T("TransferRate"); KLeft.Text = Loc.T("TimeLeft"); KResume.Text = Loc.T("ResumeCap");
            LimitChk.Content = Loc.T("LimitThis"); LimitHint.Text = Loc.T("LimitHint");
            ShowDoneChk.Content = Loc.T("ShowCompleteDialog"); OpenWhenDoneChk.Content = Loc.T("OpenWhenDone");
            AfterLabel.Text = Loc.T("AfterAllDone"); AfterHint.Text = Loc.T("AfterHint");
            CancelBtn.Content = Loc.T("Cancel"); OpenBtn.Content = Loc.T("Open"); FolderBtn.Content = Loc.T("OpenFolder");
            MapTitle.Text = Loc.T("SegMap");
            CgNo.Header = "#"; CgRange.Header = Loc.T("Range"); CgDone.Header = Loc.T("Downloaded"); CgState.Header = Loc.T("Info");
            UrlText.Text = _item.Url;
            DragHandle.ToolTip = Loc.T("DragFileTip");
            DetailsBtn.Content = Details.Visibility == Visibility.Visible ? Loc.T("LessDetails") : Loc.T("ShowDetails");
        }

        void SyncAfter() => DownloadManager.Ui(() => { if (AfterBox.SelectedIndex != (int)App.Manager.AfterAllDone) AfterBox.SelectedIndex = (int)App.Manager.AfterAllDone; });

        void Refresh()
        {
            var it = _item;
            bool done = it.Status == DownloadStatus.Completed;
            bool running = App.Manager.IsRunning(it);
            Title = (it.TotalSize > 0 ? $"{(int)it.Progress}% " : "") + it.FileName;
            CaptionText.Text = done ? Loc.T("DownloadComplete") : Title;
            if (_hidden)
            {
                // hidden: nothing to draw. When it finishes the window comes back as the finished window
                // (if the user wants that dialog), otherwise it just closes.
                if (done) { if (App.Settings.ShowCompleteDialog) RestoreFromHide(); else { Close(); return; } }
                else return;
            }
            VStatus.Text = done ? Loc.T("st_Completed") : it.Status switch
            {
                DownloadStatus.Downloading => Loc.T("Receiving"),
                DownloadStatus.Error => Loc.T("st_Error") + (string.IsNullOrEmpty(it.Error) ? "" : " — " + it.Error),
                _ => Loc.Status(it.Status)
            };
            VStatus.Foreground = (Brush)FindResource(done ? "SuccessBrush" : it.Status == DownloadStatus.Error ? "ErrorBrush" : "AccentBrush");
            VSize.Text = it.TotalSize > 0 ? Util.FormatSize(it.TotalSize) : Loc.T("UnknownSize");
            var doneText = it.TotalSize > 0 ? $"{Util.FormatSize(it.Downloaded)}  ({it.Progress:0.0}%)" : Util.FormatSize(it.Downloaded);
            Motion.SetTweenText(VRate, running && it.Speed > 0 ? Util.FormatSize(it.Speed) + "/s" : "—");   // 27
            Motion.SetTweenText(VDone, doneText);   // 26
            VLeft.Text = running && it.Eta.TotalSeconds > 0 ? Util.FormatTimeLong(it.Eta) : "—";
            VResume.Text = it.TotalSize <= 0 && !done ? "—" : (it.Resumable ? Loc.T("Yes") : Loc.T("No"));
            VResume.Foreground = (Brush)FindResource(it.Resumable ? "SuccessBrush" : "WarningBrush");
            foreach (var t in new[] { VSize, VDone, VRate }) t.FlowDirection = FlowDirection.LeftToRight;
            foreach (var t in new[] { VSize, VDone, VRate }) t.HorizontalAlignment = Loc.IsFa ? HorizontalAlignment.Right : HorizontalAlignment.Left;

            Ui.SetSmoothValue(Bar, it.Progress);
            // 22, 23: shine only while bytes are flowing; 24: bar colour follows the state
            ShineHost.Visibility = running && Motion.Decorative ? Visibility.Visible : Visibility.Collapsed;
            Bar.Foreground = (Brush)FindResource(done ? "SuccessBrush" : it.Status == DownloadStatus.Error ? "ErrorBrush"
                : it.Status is DownloadStatus.Paused or DownloadStatus.Queued ? "WarningBrush" : it.Status == DownloadStatus.Retrying ? "WarningBrush" : "SuccessBrush");
            Motion.Breathe(VStatus, it.Status is DownloadStatus.Retrying or DownloadStatus.Connecting or DownloadStatus.Waiting);   // 28, 29
            if (_lastStatus != it.Status)
            {
                if (_lastStatus != null && done) { Motion.Pop(Bar, 1.03, 360); Motion.Fade(VStatus, 0.2, 1, 300); }   // 30
                else if (_lastStatus != null && it.Status == DownloadStatus.Error) Motion.Nudge(VStatus);           // 54
                _lastStatus = it.Status;
            }

            ApplyDoneLayout(done);
            PauseBtn.Content = running ? Loc.T("Pause") : Loc.T("Resume");
            PauseBtn.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
            OpenBtn.Visibility = FolderBtn.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            CancelBtn.Content = done ? Loc.T("Close") : Loc.T("Cancel");
            ConnText.Text = Loc.F("ConnActive", it.ActiveConnections, it.EffectiveConnections);

            _samples.Enqueue(running ? it.Speed : 0);
            while (_samples.Count > 120) _samples.Dequeue();
            if (Details.Visibility == Visibility.Visible) { DrawSegments(); DrawGraph(); FillTable(); }
        }

        // ---------------------------------------------------------------- finished: only drag handle + Open / Open folder / Close
        bool? _doneLayout;
        void ApplyDoneLayout(bool done)
        {
            if (done)
            {
                DoneName.Text = _item.FileName;
                DoneInfo.Text = (_item.TotalSize > 0 ? Util.FormatSize(_item.TotalSize) + "  ·  " : "") + _item.SaveFolder;
                DoneInfo.FlowDirection = FlowDirection.LeftToRight;
                DoneName.HorizontalAlignment = DoneInfo.HorizontalAlignment = Loc.IsFa ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            }
            if (_doneLayout == done) return;
            _doneLayout = done;
            var hide = done ? Visibility.Collapsed : Visibility.Visible;
            Tabs.Visibility = hide; DetailsBtn.Visibility = hide;
            if (done) Compact(true); else if (_detailsOpen) Compact(false);
            DonePanel.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(CancelBtn, done ? Dock.Left : Dock.Right);
            CancelBtn.Margin = new Thickness(0);
            if (done && !_loading) Ui.Entrance(DonePanel, 6, 220);
        }

        Point? _dragFrom;
        void Drag_Down(object s, MouseButtonEventArgs e) { _dragFrom = e.GetPosition(this); e.Handled = true; }
        void Drag_Move(object s, MouseEventArgs e)
        {
            if (_dragFrom == null || e.LeftButton != MouseButtonState.Pressed) { _dragFrom = null; return; }
            if (!FileDrag.Moved(_dragFrom.Value, e.GetPosition(this))) return;
            _dragFrom = null;
            if (!FileDrag.Start(DragHandle, new[] { _item.FullPath }))
                App.Notify(Loc.T("FileMissing"), _item.FileName, true);
        }

        // ---------------------------------------------------------------- status: two pairs per row when there is room
        bool? _twoCols;
        void KvGrid_SizeChanged(object s, SizeChangedEventArgs e)
        {
            // wider window → info packs into two columns → give the saved rows back: the window gets shorter (and taller when narrowed)
            if (e.HeightChanged && e.PreviousSize.Height > 0 && IsLoaded && WindowState == WindowState.Normal && SizeToContent == SizeToContent.Manual)
            {
                double dh = e.NewSize.Height - e.PreviousSize.Height;
                Dispatcher.BeginInvoke(() => Height = Math.Max(MinHeight, ActualHeight + dh), DispatcherPriority.Render);
            }
            bool two = KvGrid.ActualWidth >= 520;
            if (_twoCols == two) return;
            _twoCols = two;
            var keys = new[] { KStatus, KSize, KDone, KRate, KLeft, KResume };
            var vals = new FrameworkElement[] { VStatus, VSize, VDone, VRate, VLeft, VResume };
            // wide order: status|size, done|rate, left|resume
            for (int i = 0; i < keys.Length; i++)
            {
                int row = two ? i / 2 : i, col = two ? (i % 2) * 2 : 0;
                Grid.SetRow(keys[i], row); Grid.SetColumn(keys[i], col);
                Grid.SetRow(vals[i], row); Grid.SetColumn(vals[i], col + 1);
            }
            var c = KvGrid.ColumnDefinitions;
            c[2].Width = two ? GridLength.Auto : new GridLength(0);
            c[3].Width = two ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            c[2].MinWidth = two ? 80 : 0;

        }

        // ---------------------------------------------------------------- shimmer on the bar while downloading
        DownloadStatus? _lastStatus;
        void StartShine()
        {
            Motion.VisibilityChanged += () => Dispatcher.BeginInvoke(Refresh);   // 85: shine stops while minimised
            if (!Motion.On) { ShineHost.Visibility = Visibility.Collapsed; return; }
            var a = new DoubleAnimation(-100, 600, new Duration(TimeSpan.FromSeconds(1.8))) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(a, 30);   // cheap: 30 fps is plenty for a highlight
            ShineX.BeginAnimation(TranslateTransform.XProperty, a);
            Bar.SizeChanged += (_, _) => ClipShine();
            Bar.ValueChanged += (_, _) => ClipShine();
        }
        void ClipShine() => ShineHost.Width = Math.Max(0, Bar.ActualWidth * Bar.Value / 100.0);

        // ---------------------------------------------------------------- details
        void Details_Click(object s, RoutedEventArgs e)
        {
            _detailsOpen = Details.Visibility != Visibility.Visible;
            Compact(!_detailsOpen);
            DetailsBtn.Content = _detailsOpen ? Loc.T("LessDetails") : Loc.T("ShowDetails");
        }

        bool _detailsOpen = true;
        double _fullHeight = 500;
        /// <summary>IDM behaviour: hiding details shrinks the window to just the info + bar; showing them brings back the
        /// height the user had. While details are open the height is the user's: resizing never snaps it short.</summary>
        void Compact(bool compact)
        {
            if (compact)
            {
                if (Details.Visibility == Visibility.Visible && WindowState == WindowState.Normal && SizeToContent == SizeToContent.Manual) _fullHeight = ActualHeight;
                Details.Visibility = Visibility.Collapsed;
                MinHeight = 150;
                if (WindowState == WindowState.Normal) SizeToContent = SizeToContent.Height;
            }
            else
            {
                Details.Visibility = Visibility.Visible;
                SizeToContent = SizeToContent.Manual;
                MinHeight = 360;
                if (WindowState == WindowState.Normal) Height = Math.Max(MinHeight, _fullHeight);
                Ui.Entrance(Details, 6, 200); DrawSegments(); DrawGraph(); FillTable();
            }
        }

        /// <summary>Each segment drawn at its real place in the file: filled part = received bytes, the bright
        /// edge = an active connection writing at that point.</summary>
        void DrawSegments()
        {
            SegCanvas.Children.Clear(); _segRects.Clear();
            double w = SegCanvas.ActualWidth, h = SegCanvas.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var fill = (Brush)FindResource("AccentBrush");
            var head = (Brush)FindResource("SuccessBrush");
            var line = (Brush)FindResource("BorderBrush");
            if (_item.TotalSize <= 0 || _item.Status == DownloadStatus.Completed || _item.Segments.Count == 0)
            {
                SegCanvas.Children.Add(new Rectangle { Width = w * _item.Progress / 100.0, Height = h, Fill = fill });
                return;
            }
            List<Segment> segs;
            try { segs = _item.Segments.ToList(); } catch { return; }
            double total = _item.TotalSize;
            int no = 0;
            foreach (var s in segs.OrderBy(x => x.Start))
            {
                no++;
                double x = s.Start * w / total;
                long segLen = s.End >= s.Start ? s.End - s.Start + 1 : _item.TotalSize - s.Start;
                double sw = Math.Max(1, segLen * w / total);
                double len = Math.Min(s.Downloaded, segLen) * w / total;
                var r = new Rectangle { Width = Math.Max(0, len), Height = h, Fill = fill, Opacity = 0.9 };
                Canvas.SetLeft(r, x); SegCanvas.Children.Add(r);
                if (s.Active && len < sw)
                {
                    var hd = new Rectangle { Width = 2, Height = h, Fill = head };
                    Canvas.SetLeft(hd, x + len); SegCanvas.Children.Add(hd);
                }
                var sep = new Rectangle { Width = 1, Height = h, Fill = line };
                Canvas.SetLeft(sep, x); SegCanvas.Children.Add(sep);
                _segRects.Add((x, sw, no, s));
            }
        }

        void Seg_MouseMove(object sender, MouseEventArgs e)
        {
            var p = e.GetPosition(SegCanvas).X;
            var hit = _segRects.FirstOrDefault(r => p >= r.x && p < r.x + r.w);
            if (hit.s == null) { Seg_MouseLeave(null, null); return; }
            _segTip ??= new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
            long segLen = hit.s.End >= hit.s.Start ? hit.s.End - hit.s.Start + 1 : _item.TotalSize - hit.s.Start;
            _segTip.Content = Loc.F("SegTip", hit.no, Util.FormatSize(hit.s.Start), Util.FormatSize(hit.s.Start + segLen), Util.FormatSize(Math.Min(hit.s.Downloaded, segLen)),
                hit.s.Active ? Loc.T("SegActive") : hit.s.Downloaded >= segLen ? Loc.T("SegDone") : Loc.T("SegIdle"));
            SegCanvas.ToolTip = _segTip; _segTip.IsOpen = true;
        }
        void Seg_MouseLeave(object sender, MouseEventArgs e) { if (_segTip != null) _segTip.IsOpen = false; }

        void DrawGraph()
        {
            double w = Graph.ActualWidth, h = Graph.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var arr = _samples.ToArray();
            double max = Math.Max(arr.DefaultIfEmpty(0).Max(), 64 * 1024) * 1.15;
            var pts = new PointCollection(arr.Length + 2);
            double step = w / 119.0;
            for (int i = 0; i < arr.Length; i++)
                pts.Add(new Point(w - (arr.Length - 1 - i) * step, h - 2 - Math.Clamp(arr[i] / max, 0, 1) * (h - 6)));
            GraphLine.Points = pts;
            var f = new PointCollection(pts);
            if (pts.Count > 0) { f.Add(new Point(pts[^1].X, h)); f.Add(new Point(pts[0].X, h)); }
            GraphFill.Points = f;
        }

        void FillTable()
        {
            List<Segment> segs;
            try { segs = _item.Segments.OrderBy(x => x.Start).ToList(); } catch { return; }
            int n = 0;
            ConnGrid.ItemsSource = segs.Select(s =>
            {
                n++;
                long segLen = s.End >= s.Start ? s.End - s.Start + 1 : Math.Max(0, _item.TotalSize - s.Start);
                return new ConnRow
                {
                    No = n.ToString(),
                    Range = $"{Util.FormatSize(s.Start)} – {Util.FormatSize(s.Start + segLen)}",
                    Done = Util.FormatSize(Math.Min(s.Downloaded, segLen)),
                    State = s.Active ? Loc.T("Receiving") : (segLen > 0 && s.Downloaded >= segLen ? Loc.T("SegDone") : Loc.T("SegIdle"))
                };
            }).ToList();
        }

        // ---------------------------------------------------------------- tabs / actions
        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source != Tabs || _loading) return;
            if (Tabs.Template?.FindName("Page", Tabs) is UIElement page) Ui.Entrance(page, 4, 180);   // 69
        }

        void Limit_Changed(object s, RoutedEventArgs e) => ApplyLimit();
        void LimitBox_Changed(object s, TextChangedEventArgs e) { if (!_loading) ApplyLimit(); }
        void ApplyLimit()
        {
            long kb = long.TryParse(LimitBox.Text, out var v) ? Math.Max(1, v) : 0;
            _item.SpeedLimit = LimitChk.IsChecked == true && kb > 0 ? kb * 1024 : 0;
            App.Manager.ApplyLimits(); App.Manager.MarkDirty();
        }

        void Pause_Click(object s, RoutedEventArgs e)
        {
            if (App.Manager.IsRunning(_item)) App.Manager.Pause(_item); else App.Manager.Start(_item);
            Refresh();
        }
        void Cancel_Click(object s, RoutedEventArgs e)
        {
            // IDM behaviour: "Cancel" stops this download and closes the window; the item stays in the list.
            if (_item.Status != DownloadStatus.Completed && App.Manager.IsRunning(_item)) App.Manager.Pause(_item);
            Close();
        }
        void Open_Click(object s, RoutedEventArgs e) { Util.OpenShell(_item.FullPath); Close(); }
        void Folder_Click(object s, RoutedEventArgs e) => Util.ShowInFolder(_item.FullPath);
        void After_Changed(object s, SelectionChangedEventArgs e)
        {
            if (AfterBox.SelectedItem is Option o && !_loading) App.Manager.AfterAllDone = Enum.Parse<PostAction>(o.Key);
        }
    }
}
