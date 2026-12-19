using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>
    /// IDM-style download window (port of WPF ProgressWindow.xaml): status, speed limiter and on-completion tabs, the bar,
    /// and on demand a real map of the file's segments, a live speed graph and the connection table.
    /// Hide removes the window, the download keeps going and is listed in the tray / menu bar menu.
    /// </summary>
    public class ProgressWindow : QWindow
    {
        static readonly Dictionary<string, ProgressWindow> Opened_ = new();
        public static bool AnyOpen => Opened_.Count > 0;

        readonly DownloadItem _item;
        readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(500) };
        readonly Queue<double> _samples = new();
        readonly List<(double x, double w, int no, Segment s)> _segRects = new();
        bool _loading = true;

        // ---- parts
        readonly QTitleBar _cap = new() { BarHeight = 32, ShowMinimize = true, ShowMaximize = false };
        readonly Button _hideBtn = new() { Width = 46, Height = 32, Padding = new Thickness(0), Focusable = false };
        readonly TabControl _tabs = new() { Classes = { "TopTabs" }, Margin = new Thickness(0, 6, 0, 0) };
        readonly TabItem _tabStatus = new() { Classes = { "TopTab" } }, _tabLimit = new() { Classes = { "TopTab" } }, _tabAfter = new() { Classes = { "TopTab" } };
        readonly TextBlock _url = new() { Classes = { "Dim" }, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8), FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left };
        readonly Grid _kv = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,0,0"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto") };
        readonly TextBlock _kStatus = Key(), _kSize = Key(), _kDone = Key(), _kRate = Key(), _kLeft = Key(), _kResume = Key();
        readonly TextBlock _vStatus = Val(), _vSize = Val(), _vDone = Val(), _vRate = Val(), _vLeft = Val(), _vResume = Val();
        readonly CheckBox _limitChk = new();
        readonly TextBox _limitBox = new() { Width = 110, FlowDirection = FlowDirection.LeftToRight };
        readonly TextBlock _limitHint = new() { Classes = { "Dim" }, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly CheckBox _showDoneChk = new(), _openWhenDoneChk = new();
        readonly TextBlock _afterLabel = new() { Classes = { "Label" }, Margin = new Thickness(2, 12, 2, 5) };
        readonly ComboBox _afterBox = new() { MaxWidth = 240, MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _afterHint = new() { Classes = { "Dim" }, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly DownloadDonePanel _donePanel;
        readonly Grid _barBox;
        readonly ProgressBar _bar;
        readonly Border _shineHost = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(1), Width = 0, CornerRadius = new CornerRadius(7), ClipToBounds = true, IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight };
        readonly Border _shine = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(7), Opacity = 0.55 };
        readonly TranslateTransform _shineX = new();
        readonly DockPanel _btnRow = new() { Margin = new Thickness(16, 10, 16, 12), LastChildFill = false };
        readonly Button _detailsBtn = new() { Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _cancelBtn = new() { MinWidth = 76 };
        readonly StackPanel _actionBtns = new() { Orientation = Orientation.Horizontal };
        readonly Button _openBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 84, IsVisible = false, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _folderBtn = new() { IsVisible = false, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _pauseBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        readonly DockPanel _details = new() { Margin = new Thickness(16, 0, 16, 14), LastChildFill = true };
        readonly TextBlock _mapTitle = new() { Classes = { "Dim" }, FontSize = 12 };
        readonly TextBlock _connText = new() { Classes = { "Dim" }, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        readonly Border _mapBox = new() { Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), ClipToBounds = true };
        readonly Canvas _segCanvas = new() { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Transparent };
        readonly Border _graphBox = new() { Height = 44, Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), ClipToBounds = true };
        readonly Canvas _graph = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly Polygon _graphFill = new();
        readonly Polyline _graphLine = new() { StrokeThickness = 1.5, StrokeJoin = PenLineJoin.Round };
        readonly Border _connBox = new() { Margin = new Thickness(0, 8, 0, 0), MinHeight = 70, BorderThickness = new Thickness(1) };
        readonly ListBox _connGrid = new() { Classes = { "Grid" } };
        readonly TextBlock _hNo = new() { Text = "#" }, _hRange = new(), _hDone = new(), _hState = new();
        const string ConnCols = "34,2*,*,1.3*";

        static TextBlock Key() => new() { Classes = { "Dim" }, FontSize = 13, Margin = new Thickness(0, 0, 12, 5), TextWrapping = TextWrapping.Wrap, MaxWidth = 150 };
        static TextBlock Val() => new() { Margin = new Thickness(0, 0, 14, 5), TextWrapping = TextWrapping.Wrap };
        static T Res<T>(Control c, string key) where T : class => c.TryFindResource(key, c.ActualThemeVariant, out var v) ? v as T : ThemeManager.Brush(key) as T;
        IBrush B(string key) => Res<IBrush>(this, key) ?? ThemeManager.Brush(key);
        static void BindRes(Control c, AvaloniaProperty p, string key) => c.Bind(p, c.GetResourceObservable(key));

        /// <summary>Opens (or brings back) the download window. <paramref name="user"/> is false when the engine opens it
        /// on its own (a download starting or resuming): a window the user hid stays hidden then, and with
        /// "start new download windows hidden" a new window starts hidden.</summary>
        public static void ShowFor(DownloadItem item, bool user = true)
        {
            if (item == null) return;
            if (Opened_.TryGetValue(item.Id, out var w))
            {
                if (w._hidden) { if (user) w.RestoreFromHide(); return; }
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate(); return;
            }
            w = new ProgressWindow(item);
            Opened_[item.Id] = w;
            if (!user && CoreHost.Settings.StartDownloadWindowsHidden && App.TrayAvailable) { w._hidden = true; w._order = ++_hideSeq; HiddenChanged?.Invoke(); }
            else w.Show();
        }

        // ---------------------------------------------------------------- hide: the window goes away, the download keeps going
        static long _hideSeq;
        bool _hidden;
        long _order;
        PixelPoint? _hidePos;
        /// <summary>Raised whenever a download window is hidden, brought back or closed.</summary>
        public static event Action HiddenChanged;
        /// <summary>Downloads whose window is hidden, most recently hidden first.</summary>
        public static List<DownloadItem> HiddenItems => Opened_.Values.Where(w => w._hidden).OrderByDescending(w => w._order).Select(w => w._item).ToList();
        public static bool IsHidden(DownloadItem item) => item != null && Opened_.TryGetValue(item.Id, out var w) && w._hidden;
        public static void Restore(DownloadItem item) { if (item != null && Opened_.TryGetValue(item.Id, out var w)) w.RestoreFromHide(); }
        public static void RestoreAll() { foreach (var w in Opened_.Values.Where(x => x._hidden).ToList()) w.RestoreFromHide(); }
        public static void CloseFor(DownloadItem item) { if (item != null && Opened_.TryGetValue(item.Id, out var w)) w.Close(); }

        void HideToTray()
        {
            // no tray icon: minimise instead so the window is never lost
            if (!App.TrayAvailable) { WindowState = WindowState.Minimized; return; }
            if (WindowState == WindowState.Normal) _hidePos = Position;
            _hidden = true; _order = ++_hideSeq;
            Hide();
            HiddenChanged?.Invoke();
        }

        void RestoreFromHide()
        {
            bool was = _hidden;
            _hidden = false;
            if (_hidePos != null) { WindowStartupLocation = WindowStartupLocation.Manual; Position = _hidePos.Value; }
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate(); Topmost = true; Topmost = false;
            if (was) HiddenChanged?.Invoke();
        }

        /// <summary>Settings › Appearance can hide the parts map and the speed graph.</summary>
        public static void ApplyVisualsToAll() { foreach (var w in Opened_.Values) w.ApplyVisuals(); }
        void ApplyVisuals()
        {
            var s = CoreHost.Settings;
            _mapBox.IsVisible = s.ShowSegmentMap;
            _graphBox.IsVisible = s.ShowSpeedGraph;
            _graphBox.Margin = new Thickness(0, s.ShowSegmentMap ? 8 : 0, 0, 0);
        }

        // ---------------------------------------------------------------- build
        ProgressWindow(DownloadItem item)
        {
            _item = item;
            Chrome = QChrome.Custom;
            Width = 500; Height = 500; MinWidth = 380; MinHeight = 360; CanResize = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            // caption: Hide (download keeps going), minimise, close
            _hideBtn.Template = new FuncControlTemplate<Button>((b, _) =>
            {
                var hv = new Border { Opacity = 0, Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220) } } };
                BindRes(hv, Border.BackgroundProperty, "HoverBrush");
                var path = new Path
                {
                    Width = 14, Height = 14, Stretch = Stretch.None, StrokeThickness = 1.7, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                    Data = Geometry.Parse("M7,1 L7,9 M3.5,5.5 L7,9 L10.5,5.5 M1.5,12.5 L12.5,12.5"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight
                };
                BindRes(path, Shape.StrokeProperty, "SuccessBrush");
                b.PointerEntered += (_, _) => { hv.Transitions[0].GetType(); ((Avalonia.Animation.DoubleTransition)hv.Transitions[0]).Duration = TimeSpan.FromMilliseconds(120); hv.Opacity = 1; };
                b.PointerExited += (_, _) => { ((Avalonia.Animation.DoubleTransition)hv.Transitions[0]).Duration = TimeSpan.FromMilliseconds(220); hv.Opacity = 0; };
                return new Panel { Background = Brushes.Transparent, Children = { hv, path } };
            });
            _hideBtn.Click += (_, _) => HideToTray();
            _cap.Extra.Children.Add(_hideBtn);
            _cap.BarHeight = 32;
            DockPanel.SetDock(_cap, Dock.Top);

            // status tab
            void KV(int r, TextBlock k, TextBlock v) { Grid.SetRow(k, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1); _kv.Children.Add(k); _kv.Children.Add(v); }
            _kv.ColumnDefinitions[0].MinWidth = 80;
            KV(0, _kStatus, _vStatus); KV(1, _kSize, _vSize); KV(2, _kDone, _vDone); KV(3, _kRate, _vRate); KV(4, _kLeft, _vLeft); KV(5, _kResume, _vResume);
            _vStatus.FontWeight = FontWeight.SemiBold; BindRes(_vStatus, TextBlock.ForegroundProperty, "AccentBrush");
            _vRate.FontWeight = FontWeight.SemiBold; BindRes(_vRate, TextBlock.ForegroundProperty, "AccentBrush");
            _vResume.FontWeight = FontWeight.SemiBold;
            _kv.SizeChanged += KvSizeChanged;
            _tabStatus.Content = new StackPanel { Children = { _url, _kv } };

            // speed limiter tab
            var limitRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { _limitBox, new TextBlock { Text = "KB/s", Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) } } };
            _limitChk.IsCheckedChanged += (_, _) => { limitRow.IsEnabled = _limitChk.IsChecked == true; if (!_loading) ApplyLimit(); };
            _limitBox.TextChanged += (_, _) => { if (!_loading) ApplyLimit(); };
            _tabLimit.Content = new StackPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _limitChk, limitRow, _limitHint } };

            // on-completion tab
            _tabAfter.Content = new StackPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _showDoneChk, _openWhenDoneChk, _afterLabel, _afterBox, _afterHint } };
            _tabs.Items.Add(_tabStatus); _tabs.Items.Add(_tabLimit); _tabs.Items.Add(_tabAfter);
            _tabs.SelectionChanged += (_, e) =>
            {
                if (e.Source != _tabs || _loading) return;
                if ((_tabs.SelectedItem as TabItem)?.Content is Visual page) Ui.Entrance(page, 4, 180);
            };

            // finished: drag handle + file name (shared with DownloadCompleteWindow)
            _donePanel = new DownloadDonePanel(item) { IsVisible = false };

            // bar + shimmer
            _barBox = DownloadDonePanel.BarBox(out _bar, 0);
            var shineBrush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative) };
            shineBrush.GradientStops.Add(new GradientStop(Color.Parse("#00FFFFFF"), 0));
            shineBrush.GradientStops.Add(new GradientStop(Color.Parse("#AAFFFFFF"), 0.5));
            shineBrush.GradientStops.Add(new GradientStop(Color.Parse("#00FFFFFF"), 1));
            _shine.Background = shineBrush; _shine.RenderTransform = _shineX;
            _shineHost.Child = _shine;
            _barBox.Children.Add(_shineHost);

            // buttons
            DockPanel.SetDock(_detailsBtn, Dock.Left); DockPanel.SetDock(_cancelBtn, Dock.Right); DockPanel.SetDock(_actionBtns, Dock.Right);
            _actionBtns.Children.Add(_openBtn); _actionBtns.Children.Add(_folderBtn); _actionBtns.Children.Add(_pauseBtn);
            _btnRow.Children.Add(_detailsBtn); _btnRow.Children.Add(_cancelBtn); _btnRow.Children.Add(_actionBtns);
            _detailsBtn.Click += (_, _) => ToggleDetails();
            _pauseBtn.Click += (_, _) => { var m = DownloadManager.Instance; if (m.IsRunning(_item)) m.Pause(_item); else m.Start(_item); Refresh(); };
            _cancelBtn.Click += (_, _) =>
            {
                // IDM behaviour: "Cancel" stops this download and closes the window; the item stays in the list.
                if (_item.Status != DownloadStatus.Completed && DownloadManager.Instance.IsRunning(_item)) DownloadManager.Instance.Pause(_item);
                Close();
            };
            _openBtn.Click += (_, _) => { Util.OpenShell(_item.FullPath); Close(); };
            _folderBtn.Click += (_, _) => Util.ShowInFolder(_item.FullPath);

            // details: map, graph, connection table
            var mapHead = new Panel { Margin = new Thickness(0, 0, 0, 5), Children = { _mapTitle, _connText } };
            DockPanel.SetDock(mapHead, Dock.Top);
            BindRes(_mapBox, Border.BorderBrushProperty, "BorderBrush"); BindRes(_mapBox, Border.BackgroundProperty, "Surface2Brush");
            _mapBox.Child = _segCanvas; DockPanel.SetDock(_mapBox, Dock.Top);
            ToolTip.SetPlacement(_segCanvas, PlacementMode.Pointer);
            ToolTip.SetShowDelay(_segCanvas, 0);
            _segCanvas.PointerMoved += SegMove;
            _segCanvas.PointerExited += (_, _) => ToolTip.SetIsOpen(_segCanvas, false);
            BindRes(_graphBox, Border.BorderBrushProperty, "BorderBrush"); BindRes(_graphBox, Border.BackgroundProperty, "Surface2Brush");
            BindRes(_graphFill, Shape.FillProperty, "AccentFaintBrush"); BindRes(_graphLine, Shape.StrokeProperty, "AccentBrush");
            _graph.Children.Add(_graphFill); _graph.Children.Add(_graphLine);
            _graphBox.Child = _graph; DockPanel.SetDock(_graphBox, Dock.Top);
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions(ConnCols) };
            int hc = 0;
            foreach (var h in new[] { _hNo, _hRange, _hDone, _hState }) { var hb = new Border { Classes = { "ColHeader" }, Child = h }; Grid.SetColumn(hb, hc++); header.Children.Add(hb); }
            DockPanel.SetDock(header, Dock.Top);
            ScrollViewer.SetHorizontalScrollBarVisibility(_connGrid, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            _connGrid.Background = Brushes.Transparent;
            _connGrid.ContainerPrepared += (_, e) => e.Container.MinHeight = 22;
            BindRes(_connBox, Border.BorderBrushProperty, "BorderBrush");
            _connBox.Child = new DockPanel { Children = { header, _connGrid } };
            _details.Children.Add(mapHead); _details.Children.Add(_mapBox); _details.Children.Add(_graphBox); _details.Children.Add(_connBox);
            _segCanvas.SizeChanged += (_, _) => { if (_details.IsVisible) DrawSegments(); };
            _graph.SizeChanged += (_, _) => { if (_details.IsVisible) DrawGraph(); };

            var rootGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*") };
            Grid.SetRow(_tabs, 0); Grid.SetRow(_donePanel, 1); Grid.SetRow(_barBox, 2); Grid.SetRow(_btnRow, 3); Grid.SetRow(_details, 4);
            rootGrid.Children.Add(_tabs); rootGrid.Children.Add(_donePanel); rootGrid.Children.Add(_barBox); rootGrid.Children.Add(_btnRow); rootGrid.Children.Add(_details);
            _root = rootGrid;
            Content = new DockPanel { Children = { _cap, rootGrid } };

            Localize();
            ApplyVisuals();
            for (int i = 0; i < Enum.GetValues<PostAction>().Length; i++) _afterBox.Items.Add(Loc.T("pa_" + Enum.GetValues<PostAction>()[i]));
            _afterBox.SelectedIndex = (int)DownloadManager.Instance.AfterAllDone;
            _afterBox.SelectionChanged += (_, _) => { if (!_loading && _afterBox.SelectedIndex >= 0) DownloadManager.Instance.AfterAllDone = Enum.GetValues<PostAction>()[_afterBox.SelectedIndex]; };
            _limitChk.IsChecked = item.SpeedLimit > 0;
            limitRow.IsEnabled = item.SpeedLimit > 0;
            _limitBox.Text = item.SpeedLimit > 0 ? (item.SpeedLimit / 1024).ToString() : "512";
            _showDoneChk.IsChecked = CoreHost.Settings.ShowCompleteDialog;
            _openWhenDoneChk.IsChecked = item.OpenWhenDone;
            _showDoneChk.Click += (_, _) => { CoreHost.Settings.ShowCompleteDialog = _showDoneChk.IsChecked == true; DownloadManager.Instance.MarkDirty(); };
            _openWhenDoneChk.Click += (_, _) => { _item.OpenWhenDone = _openWhenDoneChk.IsChecked == true; DownloadManager.Instance.MarkDirty(); };
            DownloadManager.Instance.AfterAllChanged += SyncAfter;
            Motion.VisibilityChanged += OnMotionVisibility;
            _t.Tick += (_, _) => Refresh();
            _t.Start();
            Closed += (_, _) =>
            {
                _t.Stop(); Opened_.Remove(item.Id);
                DownloadManager.Instance.AfterAllChanged -= SyncAfter; Motion.VisibilityChanged -= OnMotionVisibility;
                Tween.Stop(_shineX, "shine");
                if (_hidden) { _hidden = false; HiddenChanged?.Invoke(); }
            };
            ToolTip.SetTip(_hideBtn, Loc.T("HideTip"));
            Opened += (_, _) => { _loading = false; Refresh(); StartShine(); };
            _bar.PropertyChanged += (_, e) => { if (e.Property == ProgressBar.ValueProperty || e.Property == BoundsProperty) ClipShine(); };
            Refresh();
        }

        Grid _root;

        void Localize()
        {
            _tabStatus.Header = Loc.T("pt_Status"); _tabLimit.Header = Loc.T("pt_Limit"); _tabAfter.Header = Loc.T("pt_After");
            _kStatus.Text = Loc.T("Status_"); _kSize.Text = Loc.T("FileSize"); _kDone.Text = Loc.T("Downloaded");
            _kRate.Text = Loc.T("TransferRate"); _kLeft.Text = Loc.T("TimeLeft"); _kResume.Text = Loc.T("ResumeCap");
            _limitChk.Content = Loc.T("LimitThis"); _limitHint.Text = Loc.T("LimitHint");
            _showDoneChk.Content = Loc.T("ShowCompleteDialog"); _openWhenDoneChk.Content = Loc.T("OpenWhenDone");
            _afterLabel.Text = Loc.T("AfterAllDone"); _afterHint.Text = Loc.T("AfterHint");
            _cancelBtn.Content = Loc.T("Cancel"); _openBtn.Content = Loc.T("Open"); _folderBtn.Content = Loc.T("OpenFolder");
            _mapTitle.Text = Loc.T("SegMap");
            _hRange.Text = Loc.T("Range"); _hDone.Text = Loc.T("Downloaded"); _hState.Text = Loc.T("Info");
            _url.Text = _item.Url;
            _detailsBtn.Content = _details.IsVisible ? Loc.T("LessDetails") : Loc.T("ShowDetails");
        }

        void SyncAfter() => DownloadManager.Ui(() => { if (_afterBox.SelectedIndex != (int)DownloadManager.Instance.AfterAllDone) _afterBox.SelectedIndex = (int)DownloadManager.Instance.AfterAllDone; });
        void OnMotionVisibility() => Dispatcher.UIThread.Post(() => { Refresh(); StartShine(); });

        DownloadStatus? _lastStatus;
        void Refresh()
        {
            var it = _item; var m = DownloadManager.Instance;
            bool done = it.Status == DownloadStatus.Completed;
            bool running = m.IsRunning(it);
            Title = (it.TotalSize > 0 ? $"{(int)it.Progress}% " : "") + it.FileName;
            _cap.Title = done ? Loc.T("DownloadComplete") : Title;
            if (_hidden)
            {
                // hidden: nothing to draw. When it finishes the window comes back as the finished window
                // (if the user wants that dialog), otherwise it just closes.
                if (done) { if (CoreHost.Settings.ShowCompleteDialog) RestoreFromHide(); else { Close(); return; } }
                else return;
            }
            _vStatus.Text = done ? Loc.T("st_Completed") : it.Status switch
            {
                DownloadStatus.Downloading => Loc.T("Receiving"),
                DownloadStatus.Error => Loc.T("st_Error") + (string.IsNullOrEmpty(it.Error) ? "" : " — " + it.Error),
                _ => Loc.Status(it.Status)
            };
            _vStatus.Foreground = B(done ? "SuccessBrush" : it.Status == DownloadStatus.Error ? "ErrorBrush" : "AccentBrush");
            _vSize.Text = it.TotalSize > 0 ? Util.FormatSize(it.TotalSize) : Loc.T("UnknownSize");
            var doneText = it.TotalSize > 0 ? $"{Util.FormatSize(it.Downloaded)}  ({it.Progress:0.0}%)" : Util.FormatSize(it.Downloaded);
            Motion.SetTweenText(_vRate, running && it.Speed > 0 ? Util.FormatSize(it.Speed) + "/s" : "—");
            Motion.SetTweenText(_vDone, doneText);
            _vLeft.Text = running && it.Eta.TotalSeconds > 0 ? Util.FormatTimeLong(it.Eta) : "—";
            _vResume.Text = it.TotalSize <= 0 && !done ? "—" : (it.Resumable ? Loc.T("Yes") : Loc.T("No"));
            _vResume.Foreground = B(it.Resumable ? "SuccessBrush" : "WarningBrush");
            foreach (var t in new[] { _vSize, _vDone, _vRate })
            {
                t.FlowDirection = FlowDirection.LeftToRight;
                t.HorizontalAlignment = Loc.IsFa ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            }

            Ui.SetSmoothValue(_bar, it.Progress);
            // shine only while bytes are flowing; bar colour follows the state
            _shineHost.IsVisible = running && Motion.Decorative;
            _bar.Foreground = B(done ? "SuccessBrush" : it.Status == DownloadStatus.Error ? "ErrorBrush"
                : it.Status is DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Retrying ? "WarningBrush" : "SuccessBrush");
            Motion.Breathe(_vStatus, it.Status is DownloadStatus.Retrying or DownloadStatus.Connecting or DownloadStatus.Waiting);
            if (_lastStatus != it.Status)
            {
                if (_lastStatus != null && done) { Motion.Pop(_bar, 1.03, 360); Motion.Fade(_vStatus, 0.2, 1, 300); }
                else if (_lastStatus != null && it.Status == DownloadStatus.Error) Motion.Nudge(_vStatus);
                _lastStatus = it.Status;
            }

            ApplyDoneLayout(done);
            _pauseBtn.Content = running ? Loc.T("Pause") : Loc.T("Resume");
            _pauseBtn.IsVisible = !done;
            _openBtn.IsVisible = _folderBtn.IsVisible = done;
            _cancelBtn.Content = done ? Loc.T("Close") : Loc.T("Cancel");
            _connText.Text = Loc.F("ConnActive", it.ActiveConnections, it.EffectiveConnections);

            _samples.Enqueue(running ? it.Speed : 0);
            while (_samples.Count > 120) _samples.Dequeue();
            if (_details.IsVisible) { DrawSegments(); DrawGraph(); FillTable(); }
            ClipShine();
        }

        // ---------------------------------------------------------------- finished: only drag handle + Open / Open folder / Close
        bool? _doneLayout;
        void ApplyDoneLayout(bool done)
        {
            if (done) _donePanel.Refresh();
            if (_doneLayout == done) return;
            _doneLayout = done;
            _tabs.IsVisible = !done; _detailsBtn.IsVisible = !done;
            if (done) Compact(true); else if (_detailsOpen) Compact(false);
            _donePanel.IsVisible = done;
            DockPanel.SetDock(_cancelBtn, done ? Dock.Left : Dock.Right);
            _cancelBtn.Margin = new Thickness(0);
            if (done && !_loading) Ui.Entrance(_donePanel, 6, 220);
        }

        // ---------------------------------------------------------------- status: two pairs per row when there is room
        bool? _twoCols;
        void KvSizeChanged(object s, SizeChangedEventArgs e)
        {
            // wider window → info packs into two columns → the window gets shorter (and taller when narrowed)
            if (e.HeightChanged && e.PreviousSize.Height > 0 && IsVisible && WindowState == WindowState.Normal && SizeToContent == SizeToContent.Manual)
            {
                double dh = e.NewSize.Height - e.PreviousSize.Height;
                Dispatcher.UIThread.Post(() => Height = Math.Max(MinHeight, ClientSize.Height + dh), DispatcherPriority.Render);
            }
            bool two = _kv.Bounds.Width >= 520;
            if (_twoCols == two) return;
            _twoCols = two;
            var keys = new[] { _kStatus, _kSize, _kDone, _kRate, _kLeft, _kResume };
            var vals = new[] { _vStatus, _vSize, _vDone, _vRate, _vLeft, _vResume };
            // wide order: status|size, done|rate, left|resume
            for (int i = 0; i < keys.Length; i++)
            {
                int row = two ? i / 2 : i, col = two ? (i % 2) * 2 : 0;
                Grid.SetRow(keys[i], row); Grid.SetColumn(keys[i], col);
                Grid.SetRow(vals[i], row); Grid.SetColumn(vals[i], col + 1);
            }
            var c = _kv.ColumnDefinitions;
            c[2].Width = two ? GridLength.Auto : new GridLength(0);
            c[3].Width = two ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            c[2].MinWidth = two ? 80 : 0;
        }

        // ---------------------------------------------------------------- shimmer on the bar while downloading
        void StartShine()
        {
            if (!Motion.Decorative) { Tween.Stop(_shineX, "shine"); _shineHost.IsVisible = false; return; }
            if (Tween.IsActive(_shineX, "shine")) return;
            Tween.Run(_shineX, "shine", -100, 600, TimeSpan.FromSeconds(1.8), v => _shineX.X = v, Ease.Linear, null, repeat: true, fps: 30);
        }
        void ClipShine() => _shineHost.Width = Math.Max(0, _bar.Bounds.Width * _bar.Value / 100.0);

        // ---------------------------------------------------------------- details
        void ToggleDetails()
        {
            _detailsOpen = !_details.IsVisible;
            Compact(!_detailsOpen);
            _detailsBtn.Content = _detailsOpen ? Loc.T("LessDetails") : Loc.T("ShowDetails");
        }

        bool _detailsOpen = true;
        double _fullHeight = 500;
        /// <summary>IDM behaviour: hiding details shrinks the window to just the info + bar; showing them brings back the
        /// height the user had. While details are open the height is the user's.</summary>
        void Compact(bool compact)
        {
            if (compact)
            {
                if (_details.IsVisible && WindowState == WindowState.Normal && SizeToContent == SizeToContent.Manual && ClientSize.Height > 0) _fullHeight = ClientSize.Height;
                _details.IsVisible = false;
                _root.RowDefinitions[4].Height = GridLength.Auto;
                MinHeight = 150;
                if (WindowState == WindowState.Normal) SizeToContent = SizeToContent.Height;
            }
            else
            {
                _details.IsVisible = true;
                _root.RowDefinitions[4].Height = new GridLength(1, GridUnitType.Star);
                SizeToContent = SizeToContent.Manual;
                MinHeight = 360;
                if (WindowState == WindowState.Normal) Height = Math.Max(MinHeight, _fullHeight);
                if (!_loading) Ui.Entrance(_details, 6, 200);
                DrawSegments(); DrawGraph(); FillTable();
            }
        }

        /// <summary>Each segment drawn at its real place in the file: filled part = received bytes, the bright
        /// edge = an active connection writing at that point.</summary>
        void DrawSegments()
        {
            _segCanvas.Children.Clear(); _segRects.Clear();
            double w = _segCanvas.Bounds.Width, h = _segCanvas.Bounds.Height;
            if (w <= 0 || h <= 0) return;
            var fill = B("AccentBrush"); var head = B("SuccessBrush"); var line = B("BorderBrush");
            if (_item.TotalSize <= 0 || _item.Status == DownloadStatus.Completed || _item.Segments.Count == 0)
            {
                _segCanvas.Children.Add(new Rectangle { Width = w * _item.Progress / 100.0, Height = h, Fill = fill });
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
                Canvas.SetLeft(r, x); _segCanvas.Children.Add(r);
                if (s.Active && len < sw)
                {
                    var hd = new Rectangle { Width = 2, Height = h, Fill = head };
                    Canvas.SetLeft(hd, x + len); _segCanvas.Children.Add(hd);
                }
                var sep = new Rectangle { Width = 1, Height = h, Fill = line };
                Canvas.SetLeft(sep, x); _segCanvas.Children.Add(sep);
                _segRects.Add((x, sw, no, s));
            }
        }

        void SegMove(object sender, PointerEventArgs e)
        {
            var p = e.GetPosition(_segCanvas).X;
            var hit = _segRects.FirstOrDefault(r => p >= r.x && p < r.x + r.w);
            if (hit.s == null) { ToolTip.SetIsOpen(_segCanvas, false); return; }
            long segLen = hit.s.End >= hit.s.Start ? hit.s.End - hit.s.Start + 1 : _item.TotalSize - hit.s.Start;
            var text = Loc.F("SegTip", hit.no, Util.FormatSize(hit.s.Start), Util.FormatSize(hit.s.Start + segLen), Util.FormatSize(Math.Min(hit.s.Downloaded, segLen)),
                hit.s.Active ? Loc.T("SegActive") : hit.s.Downloaded >= segLen ? Loc.T("SegDone") : Loc.T("SegIdle"));
            if (ToolTip.GetTip(_segCanvas) as string != text) ToolTip.SetTip(_segCanvas, text);
            ToolTip.SetIsOpen(_segCanvas, true);
        }

        void DrawGraph()
        {
            double w = _graph.Bounds.Width, h = _graph.Bounds.Height;
            if (w <= 0 || h <= 0) return;
            var arr = _samples.ToArray();
            double max = Math.Max(arr.DefaultIfEmpty(0).Max(), 64 * 1024) * 1.15;
            var pts = new List<Point>(arr.Length + 2);
            double step = w / 119.0;
            for (int i = 0; i < arr.Length; i++)
                pts.Add(new Point(w - (arr.Length - 1 - i) * step, h - 2 - Math.Clamp(arr[i] / max, 0, 1) * (h - 6)));
            _graphLine.Points = pts;
            var f = new List<Point>(pts);
            if (pts.Count > 0) { f.Add(new Point(pts[^1].X, h)); f.Add(new Point(pts[0].X, h)); }
            _graphFill.Points = f;
        }

        void FillTable()
        {
            List<Segment> segs;
            try { segs = _item.Segments.OrderBy(x => x.Start).ToList(); } catch { return; }
            var items = _connGrid.Items;
            while (items.Count > segs.Count) items.RemoveAt(items.Count - 1);
            for (int n = 0; n < segs.Count; n++)
            {
                var s = segs[n];
                long segLen = s.End >= s.Start ? s.End - s.Start + 1 : Math.Max(0, _item.TotalSize - s.Start);
                string[] cells =
                {
                    (n + 1).ToString(),
                    $"{Util.FormatSize(s.Start)} – {Util.FormatSize(s.Start + segLen)}",
                    Util.FormatSize(Math.Min(s.Downloaded, segLen)),
                    s.Active ? Loc.T("Receiving") : (segLen > 0 && s.Downloaded >= segLen ? Loc.T("SegDone") : Loc.T("SegIdle"))
                };
                Grid row;
                if (n < items.Count) row = (Grid)items[n];
                else
                {
                    row = new Grid { ColumnDefinitions = new ColumnDefinitions(ConnCols), Height = 22 };
                    for (int c = 0; c < 4; c++)
                    {
                        var tb = new TextBlock { Classes = { "Cell" }, FontSize = 12, FlowDirection = c == 1 || c == 2 ? FlowDirection.LeftToRight : FlowDirection.LeftToRight };
                        if (Loc.IsFa && c == 3) tb.FlowDirection = FlowDirection.RightToLeft;
                        Grid.SetColumn(tb, c); row.Children.Add(tb);
                    }
                    items.Add(row);
                }
                for (int c = 0; c < 4; c++) ((TextBlock)row.Children[c]).Text = cells[c];
            }
        }

        void ApplyLimit()
        {
            long kb = long.TryParse(_limitBox.Text, out var v) ? Math.Max(1, v) : 0;
            _item.SpeedLimit = _limitChk.IsChecked == true && kb > 0 ? kb * 1024 : 0;
            DownloadManager.Instance.ApplyLimits(); DownloadManager.Instance.MarkDirty();
        }
    }
}
