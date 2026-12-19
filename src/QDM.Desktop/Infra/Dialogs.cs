using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QDM.Core;

namespace QDM.Desktop.Infra
{
    /// <summary>Message boxes with the QDM look (port of QDM.Views.Dialog). Async: await them.</summary>
    public static class Dialog
    {
        static QWindow Build(string title, string message, out StackPanel buttons, out TextBox input, bool withInput, string initial, bool multiline = false)
        {
            var w = new QWindow { Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, MinWidth = 380, MaxWidth = 620 };
            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 18) };
            root.Children.Add(new TextBlock { Text = title, Classes = { "H2" } });
            var msg = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
            msg.Bind(SelectableTextBlock.ForegroundProperty, msg.GetResourceObservable("TextDimBrush"));
            msg.Bind(SelectableTextBlock.SelectionBrushProperty, msg.GetResourceObservable("AccentSoftBrush"));
            root.Children.Add(msg);
            input = null;
            if (withInput)
            {
                input = new TextBox { Text = initial ?? "", MinWidth = 460, Margin = new Thickness(0, 0, 0, 16), FlowDirection = FlowDirection.LeftToRight };
                if (multiline) { input.AcceptsReturn = true; input.Height = 90; input.TextWrapping = TextWrapping.Wrap; input.VerticalContentAlignment = VerticalAlignment.Top; }
                root.Children.Add(input);
            }
            buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            root.Children.Add(buttons);
            w.Content = root;
            return w;
        }

        /// <summary>Yes / No. True for Yes.</summary>
        public static async Task<bool> Confirm(string message, string title = null, Window owner = null)
        {
            var w = Build(title ?? "QDM", message, out var bp, out _, false, null);
            bool res = false;
            var yes = new Button { Content = Loc.T("Yes"), Classes = { "PrimaryBtn" }, MinWidth = 90, IsDefault = true };
            var no = new Button { Content = Loc.T("No"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            yes.Click += (_, _) => { res = true; w.Close(); };
            no.Click += (_, _) => w.Close();
            bp.Children.Add(yes); bp.Children.Add(no);
            await w.ShowAndWait(owner);
            return res;
        }

        /// <summary>Up to three buttons (the first is primary / default, the last is cancel); returns the index pressed, or -1 when closed.</summary>
        public static Task<int> Choose(string message, params string[] options) => ChooseIn(null, message, options);

        public static async Task<int> ChooseIn(Window owner, string message, params string[] options)
        {
            var w = Build("QDM", message, out var bp, out _, false, null);
            int res = -1;
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;
                var b = new Button { Content = options[i], MinWidth = 90, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0) };
                if (i == 0) { b.Classes.Add("PrimaryBtn"); b.IsDefault = true; }
                if (i == options.Length - 1) b.IsCancel = true;
                b.Click += (_, _) => { res = idx; w.Close(); };
                bp.Children.Add(b);
            }
            await w.ShowAndWait(owner);
            return res;
        }

        public static async Task Info(string message, string title = null, Window owner = null)
        {
            var w = Build(title ?? "QDM", message, out var bp, out _, false, null);
            var ok = new Button { Content = Loc.T("OK"), Classes = { "PrimaryBtn" }, MinWidth = 90, IsDefault = true, IsCancel = true };
            ok.Click += (_, _) => w.Close();
            bp.Children.Add(ok);
            await w.ShowAndWait(owner);
        }

        /// <summary>Text input; null when cancelled (or empty and <paramref name="allowEmpty"/> is false).</summary>
        public static async Task<string> Prompt(string title, string message, string initial, bool allowEmpty = false, Window owner = null, bool multiline = false)
        {
            var w = Build(title, message, out var bp, out var tb, true, initial, multiline);
            string res = null;
            var ok = new Button { Content = Loc.T("OK"), Classes = { "PrimaryBtn" }, MinWidth = 90, IsDefault = !multiline };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (_, _) => { res = tb.Text; w.Close(); };
            cancel.Click += (_, _) => w.Close();
            bp.Children.Add(ok); bp.Children.Add(cancel);
            w.Opened += (_, _) => Dispatcher.UIThread.Post(() => { tb.Focus(); tb.SelectAll(); });
            await w.ShowAndWait(owner);
            if (res != null && !allowEmpty && string.IsNullOrWhiteSpace(res)) return null;
            return res;
        }
    }

    /// <summary>Modern toast notification in the corner of the screen (port of QDM.Views.ToastWindow).</summary>
    public class ToastWindow : Window
    {
        static readonly List<ToastWindow> Open = new();
        protected override Type StyleKeyOverride => typeof(Window);

        /// <summary>Same signature as CoreHost.NotifyHandler. With an item (finished download) it offers Open file / Open folder.</summary>
        public static void Show(string title, string msg, bool error, Action onClick, DownloadItem item = null)
        {
            var t = new ToastWindow(title, msg, error, onClick, item);
            t.Show();
        }

        readonly Border _card;
        readonly TranslateTransform _slide = new();
        readonly ScaleTransform _lifeScale = new(1, 1);
        readonly Border _life;
        readonly DispatcherTimer _timer;
        readonly int _secs;
        bool _over, _closing;
        double _h;

        ToastWindow(string title, string msg, bool error, Action onClick, DownloadItem item)
        {
            WindowDecorations = WindowDecorations.None; ShowInTaskbar = false; Topmost = true; CanResize = false; ShowActivated = false;
            Width = 370; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.Manual;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            FlowDirection = Ui.Flow;
            var accent = ThemeManager.Brush(error ? "ErrorBrush" : "AccentBrush");
            _card = new Border
            {
                Margin = new Thickness(12), CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 12, 10, 12),
                BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand), RenderTransform = _slide
            };
            _card.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceBrush"));
            _card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
            _card.Bind(Border.BoxShadowProperty, this.GetResourceObservable("CardShadow"));
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("46,*,Auto") };
            var badge = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            badge.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
            badge.Child = new IconView { Kind = error ? "close" : item != null ? item.IconKind : "link", Brush = accent, Width = 20, Height = 20 };
            g.Children.Add(badge);
            var sp = new StackPanel();
            var t1 = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13.5 };
            t1.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextBrush"));
            var t2 = new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, Margin = new Thickness(0, 3, 0, 0), FontSize = 12 };
            t2.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextDimBrush"));
            sp.Children.Add(t1); sp.Children.Add(t2);
            if (item != null && !error)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                var open = new Button { Content = Loc.T("OpenFile"), Classes = { "PrimaryBtn" }, Padding = new Thickness(12, 5, 12, 5), FontSize = 12 };
                open.Click += (_, e) => { e.Handled = true; Util.OpenShell(item.FullPath); Close(); };
                var folder = new Button { Content = Loc.T("OpenFolder"), Padding = new Thickness(12, 5, 12, 5), FontSize = 12, Margin = new Thickness(8, 0, 8, 0) };
                folder.Click += (_, e) => { e.Handled = true; Util.ShowInFolder(item.FullPath); Close(); };
                row.Children.Add(open); row.Children.Add(folder);
                sp.Children.Add(row);
            }
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var x = new Button { Content = "\uE711", Classes = { "IconBtn" }, Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Top };
            x.Click += (_, e) => { e.Handled = true; Close(); };
            Grid.SetColumn(x, 2); g.Children.Add(x);
            // thin bar that shrinks while the toast is showing
            _life = new Border
            {
                Height = 2, CornerRadius = new CornerRadius(1), Background = accent, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, -8), RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative), RenderTransform = _lifeScale, IsHitTestVisible = false
            };
            Grid.SetColumnSpan(_life, 3); g.Children.Add(_life);
            _card.Child = g;
            Content = _card;

            // click = action; drag sideways = dismiss
            Point? down = null;
            _card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) down = e.GetPosition(this); };
            _card.PointerMoved += (_, e) =>
            {
                if (down == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                _slide.X = e.GetPosition(this).X - down.Value.X; _card.Opacity = Math.Max(0.2, 1 - Math.Abs(_slide.X) / 260);
            };
            _card.PointerReleased += (_, e) =>
            {
                if (down == null) return;
                double dx = _slide.X; down = null;
                if (Math.Abs(dx) > 90) { SwipeClose(Math.Sign(dx)); return; }
                if (Math.Abs(dx) > 4) { Tween.Run(_slide, "x", dx, 0, TimeSpan.FromMilliseconds(180), v => _slide.X = v); _card.Opacity = 1; return; }
                onClick?.Invoke(); Close();
            };
            _card.PointerEntered += (_, _) => { _over = true; Tween.Stop(_lifeScale, "life"); _lifeScale.ScaleX = 1; };
            _card.PointerExited += (_, _) => _over = false;

            _secs = item == null && !error ? 5 : error ? 9 : 7;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_secs) };
            _timer.Tick += (_, _) => { _timer.Stop(); if (!_over) FadeClose(); else { _timer.Start(); RunLife(); } };

            Opened += (_, _) =>
            {
                if (ActualTransparencyLevel == WindowTransparencyLevel.None)
                {
                    // no compositor: a transparent margin would show black, so the card fills the window
                    _card.Margin = new Thickness(0); _card.CornerRadius = new CornerRadius(0); _card.BoxShadow = default;
                }
                Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
                _timer.Start();
                RunLife();
                if (error) Motion.Nudge(_card);
            };
            Open.Add(this);
            Closed += (_, _) => { _timer.Stop(); Open.Remove(this); Restack(); };
        }

        void RunLife()
        {
            if (Motion.On) Tween.Run(_lifeScale, "life", 1, 0, TimeSpan.FromSeconds(_secs), v => _lifeScale.ScaleX = v, Ease.Linear);
            else _life.IsVisible = false;
        }

        static PixelRect WorkArea(Window w) => (w.Screens.ScreenFromWindow(w) ?? w.Screens.Primary)?.WorkingArea ?? new PixelRect(0, 0, 1280, 800);
        double Scale => (Screens.ScreenFromWindow(this) ?? Screens.Primary)?.Scaling ?? 1;

        void Place()
        {
            UpdateLayout();
            var wa = WorkArea(this);
            double s = Scale;
            _h = Bounds.Height * s;
            int w = (int)(Bounds.Width * s);
            double offset = Open.Where(o => o != this).Sum(o => o._h);
            int left = Loc.IsFa ? wa.X + 4 : wa.Right - w - 4;
            int top = (int)(wa.Bottom - _h - 4 - offset);
            Position = new PixelPoint(left, top);
            if (!Motion.On) return;
            Motion.Fade(_card, 0, 1, 200);
            Tween.Run(this, "top", top + 24 * s, top, TimeSpan.FromMilliseconds(260), v => Position = new PixelPoint(left, (int)v), Ease.CubicOut);
        }

        void SwipeClose(int dir)
        {
            if (!Motion.On) { Close(); return; }
            Tween.Run(_slide, "x", _slide.X, dir * 420, TimeSpan.FromMilliseconds(200), v => _slide.X = v, Ease.Linear, Close);
            Motion.Fade(_card, _card.Opacity, 0, 200);
        }

        /// <summary>When one toast leaves, the ones above glide down into its place.</summary>
        static void Restack()
        {
            if (Open.Count == 0) return;
            var wa = WorkArea(Open[0]); double y = wa.Bottom - 4;
            foreach (var t in Open)
            {
                y -= t._h;
                var p = t.Position;
                if (Math.Abs(p.Y - y) < 1) continue;
                double from = p.Y, to = y;
                if (Motion.On) Tween.Run(t, "top", from, to, TimeSpan.FromMilliseconds(240), v => t.Position = new PixelPoint(p.X, (int)v), Ease.CubicOut);
                else t.Position = new PixelPoint(p.X, (int)to);
            }
        }

        void FadeClose()
        {
            if (_closing) return;
            _closing = true;
            if (!Motion.On) { Close(); return; }
            Tween.Run(_card, "opacity", _card.Opacity, 0, TimeSpan.FromMilliseconds(250), v => _card.Opacity = v, Ease.Linear, Close);
        }
    }

    /// <summary>"Your computer will shut down in N seconds" with cancel (after-download actions). Runs PowerActions.Execute.</summary>
    public class CountdownWindow : QWindow
    {
        public CountdownWindow(PostAction action)
        {
            Title = "QDM"; Width = 420; SizeToContent = SizeToContent.Height; CanResize = false; Topmost = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            int left = 60;
            var sp = new StackPanel { Margin = new Thickness(24) };
            sp.Children.Add(new TextBlock { Text = Loc.T("AllComplete"), Classes = { "H2" } });
            var msg = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            msg.Bind(TextBlock.ForegroundProperty, msg.GetResourceObservable("TextDimBrush"));
            sp.Children.Add(msg);
            var pb = new ProgressBar { Maximum = 60, Value = 60, Margin = new Thickness(0, 0, 0, 16), FlowDirection = FlowDirection.LeftToRight };
            sp.Children.Add(pb);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            var now = new Button { Content = Loc.T("pa_" + action), Classes = { "PrimaryBtn" }, MinWidth = 120 };
            row.Children.Add(now); row.Children.Add(cancel);
            sp.Children.Add(row);
            Content = sp;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            void Upd() { msg.Text = Loc.F("ShutdownIn", Loc.T("pa_" + action), left); pb.Value = left; }
            Upd();
            t.Tick += (_, _) =>
            {
                // a new download started meanwhile: never shut down under it
                if (DownloadManager.Instance != null && !DownloadManager.Instance.IsIdle) { t.Stop(); Close(); return; }
                left--; Upd(); if (left <= 0) { t.Stop(); Close(); PowerActions.Execute(action); }
            };
            cancel.Click += (_, _) => { t.Stop(); Close(); };
            now.Click += (_, _) => { t.Stop(); Close(); PowerActions.Execute(action); };
            Closed += (_, _) => t.Stop();
            t.Start();
        }
    }

    /// <summary>Drag finished files out of QDM into a file manager, the desktop or any app that takes files (port of QDM.Core.FileDrag).</summary>
    public static class FileDrag
    {
        /// <summary>True while QDM itself is the drag source, so its own drop zone ignores the drag.</summary>
        public static bool Active { get; private set; }

        /// <summary>Starts the drag. Pass the PointerPressedEventArgs that began the gesture (Avalonia needs it).
        /// False when none of the files exists.</summary>
        public static async Task<bool> Start(PointerPressedEventArgs press, Visual source, IEnumerable<string> paths)
        {
            var list = paths.Where(p => !string.IsNullOrEmpty(p) && (File.Exists(p) || Directory.Exists(p))).Distinct().ToArray();
            if (list.Length == 0) return false;
            var top = TopLevel.GetTopLevel(source);
            if (top == null) return false;
            var data = new DataTransfer();
            foreach (var p in list)
            {
                IStorageItem si = File.Exists(p) ? await top.StorageProvider.TryGetFileFromPathAsync(p) : await top.StorageProvider.TryGetFolderFromPathAsync(p);
                if (si != null) data.Add(DataTransferItem.CreateFile(si));
            }
            Active = true;
            try { await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy | DragDropEffects.Link); }
            catch (Exception ex) { Log.Warn("File drag failed: " + ex.Message); }
            finally { Active = false; }
            return true;
        }

        /// <summary>Moved far enough to count as a drag (4 px, the Windows default).</summary>
        public static bool Moved(Point a, Point b) => Math.Abs(a.X - b.X) >= 4 || Math.Abs(a.Y - b.Y) >= 4;
    }

    /// <summary>
    /// The finished-download view of the download window (WPF ProgressWindow when done): drag handle + file name / size · folder,
    /// the full green bar, Close on the left and Open / Open folder on the right. <see cref="DownloadCompleteWindow"/> shows it
    /// in its own window; the ported ProgressWindow can reuse the parts.
    /// </summary>
    public class DownloadDonePanel : DockPanel
    {
        public DownloadItem Item { get; }
        public Border DragHandle { get; }
        public TextBlock DoneName { get; } = new() { FontWeight = FontWeight.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight };
        public TextBlock DoneInfo { get; } = new() { Classes = { "Dim" }, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight };

        public DownloadDonePanel(DownloadItem item)
        {
            Item = item;
            Margin = new Thickness(16, 16, 16, 0); LastChildFill = true;
            var rect = new Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 1.5, StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 2 } };
            rect.Bind(Shape.FillProperty, rect.GetResourceObservable("AccentFaintBrush"));
            rect.Bind(Shape.StrokeProperty, rect.GetResourceObservable("AccentBrush"));
            var arrows = new Avalonia.Controls.Shapes.Path
            {
                Width = 24, Height = 24, Stretch = Stretch.None, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                Data = Geometry.Parse("M12,3 L12,21 M3,12 L21,12 M9,6 L12,3 L15,6 M9,18 L12,21 L15,18 M6,9 L3,12 L6,15 M18,9 L21,12 L18,15"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            arrows.Bind(Shape.StrokeProperty, arrows.GetResourceObservable("AccentBrush"));
            DragHandle = new Border
            {
                Width = 46, Height = 46, Margin = new Thickness(0, 0, 14, 0), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll),
                Child = new Panel { Children = { rect, arrows } }
            };
            ToolTip.SetTip(DragHandle, Loc.T("DragFileTip"));
            SetDock(DragHandle, Dock.Left);
            Children.Add(DragHandle);
            Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { DoneName, DoneInfo } });

            PointerPressedEventArgs press = null; Point from = default;
            DragHandle.PointerPressed += (_, e) => { if (e.GetCurrentPoint(DragHandle).Properties.IsLeftButtonPressed) { press = e; from = e.GetPosition(this); e.Handled = true; } };
            DragHandle.PointerReleased += (_, _) => press = null;
            DragHandle.PointerMoved += async (_, e) =>
            {
                if (press == null) return;
                if (!e.GetCurrentPoint(DragHandle).Properties.IsLeftButtonPressed) { press = null; return; }
                if (!FileDrag.Moved(from, e.GetPosition(this))) return;
                var p = press; press = null;
                if (!await FileDrag.Start(p, DragHandle, new[] { Item.FullPath }))
                    CoreHost.Notify(Loc.T("FileMissing"), Item.FileName, true);
            };
            Refresh();
        }

        public void Refresh()
        {
            DoneName.Text = Item.FileName;
            DoneInfo.Text = (Item.TotalSize > 0 ? Util.FormatSize(Item.TotalSize) + "  ·  " : "") + Item.SaveFolder;
            DoneName.HorizontalAlignment = DoneInfo.HorizontalAlignment = Loc.IsFa ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }

        /// <summary>The download window's bar box (WPF BarBox): 16px rounded track with a 14px bar inside, success colour.</summary>
        public static Grid BarBox(out ProgressBar bar, double value = 100)
        {
            var box = new Grid { Margin = new Thickness(16, 10, 16, 0), Height = 16 };
            var track = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            track.Bind(Border.BackgroundProperty, track.GetResourceObservable("Surface2Brush"));
            track.Bind(Border.BorderBrushProperty, track.GetResourceObservable("BorderBrush"));
            bar = new ProgressBar { Maximum = 100, Value = value, Height = 14, Margin = new Thickness(1), Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight };
            bar.Bind(ProgressBar.ForegroundProperty, bar.GetResourceObservable("SuccessBrush"));
            box.Children.Add(track); box.Children.Add(bar);
            return box;
        }
    }

    /// <summary>
    /// "Download complete" window, identical to the WPF download window in its finished state: QDM caption bar
    /// ("Download complete", minimise, close), drag handle, name / size · folder, full bar, Close | Open folder, Open.
    /// </summary>
    public class DownloadCompleteWindow : QWindow
    {
        static readonly Dictionary<string, DownloadCompleteWindow> OpenFor = new();

        public static void ShowFor(DownloadItem item)
        {
            if (item == null) return;
            if (OpenFor.TryGetValue(item.Id, out var w)) { w.Activate(); return; }
            w = new DownloadCompleteWindow(item);
            OpenFor[item.Id] = w;
            w.Closed += (_, _) => OpenFor.Remove(item.Id);
            w.Show();
        }

        public DownloadDonePanel Done { get; }

        public DownloadCompleteWindow(DownloadItem item)
        {
            Chrome = QChrome.Custom;
            Title = (item.TotalSize > 0 ? "100% " : "") + item.FileName;
            Width = 500; MinWidth = 380; SizeToContent = SizeToContent.Height; CanResize = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var cap = new QTitleBar { Title = Loc.T("DownloadComplete"), BarHeight = 32, ShowMinimize = true, ShowMaximize = false };
            DockPanel.SetDock(cap, Dock.Top);
            Done = new DownloadDonePanel(item);
            var barBox = DownloadDonePanel.BarBox(out _);
            var buttons = new DockPanel { Margin = new Thickness(16, 10, 16, 12), LastChildFill = false };
            var close = new Button { Content = Loc.T("Close"), MinWidth = 76, IsCancel = true };
            var open = new Button { Content = Loc.T("Open"), Classes = { "PrimaryBtn" }, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var folder = new Button { Content = Loc.T("OpenFolder"), Margin = new Thickness(0, 0, 8, 0) };
            close.Click += (_, _) => Close();
            open.Click += (_, _) => { Util.OpenShell(item.FullPath); Close(); };
            folder.Click += (_, _) => Util.ShowInFolder(item.FullPath);
            DockPanel.SetDock(close, Dock.Left);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { open, folder } };
            DockPanel.SetDock(actions, Dock.Right);
            buttons.Children.Add(close); buttons.Children.Add(actions);

            var root = new DockPanel();
            root.Children.Add(cap);
            var body = new StackPanel { Children = { Done, barBox, buttons } };
            root.Children.Add(body);
            Content = root;
            Opened += (_, _) => Ui.Entrance(Done, 6, 220);
        }
    }
}
