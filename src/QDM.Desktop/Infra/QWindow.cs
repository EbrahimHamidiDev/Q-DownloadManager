using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using QDM.Core;

namespace QDM.Desktop.Infra
{
    /// <summary>How a <see cref="QWindow"/> gets its title bar.</summary>
    public enum QChrome
    {
        /// <summary>QWindow draws the Windows title bar itself (icon, title, minimise / maximise / close) above the content.
        /// It stays left-to-right in Persian, like the native Windows caption. The default: dialogs look the same on every OS.</summary>
        Standard,
        /// <summary>No system or drawn caption: the window puts a <see cref="QTitleBar"/> in its own layout (WPF windows with
        /// WindowChrome: MainWindow, ProgressWindow). The whole content mirrors in Persian, as in WPF.</summary>
        Custom,
        /// <summary>The desktop's own title bar.</summary>
        Native
    }

    /// <summary>
    /// Base for every QDM window (port of QDM.Views.QWindow): theme background, AppFont 13px, direction by language, app icon,
    /// 1px frame, the open animation (dialogs zoom in, big windows fade and rise), the close fade, and the title bar.
    /// Set <see cref="Chrome"/> before the window is shown. Setting Content (in code or XAML) puts it inside the frame;
    /// read it back through <see cref="Body"/>.
    /// </summary>
    public class QWindow : Window
    {
        /// <summary>Chrome for windows that do not choose one.</summary>
        public static QChrome DefaultChrome { get; set; } = QChrome.Standard;

        static WindowIcon _icon;
        static Bitmap _logo;
        /// <summary>The QDM logo (qdm256.png) for title bars.</summary>
        public static Bitmap Logo => _logo ??= Load();
        static Bitmap Load() { try { return new Bitmap(AssetLoader.Open(new Uri("avares://QDM/Assets/qdm256.png"))); } catch { return null; } }

        protected override Type StyleKeyOverride => typeof(Window);

        readonly Panel _root = new();
        readonly Border _frame = new() { BorderThickness = new Thickness(1) };
        readonly DockPanel _dock = new();
        readonly Border _host = new();
        readonly Panel _grips = new() { IsHitTestVisible = true };
        bool _wrapping, _shown;
        QChrome _chrome = DefaultChrome;

        /// <summary>The drawn caption (Chrome = Standard); null otherwise.</summary>
        public QTitleBar TitleBar { get; private set; }

        /// <summary>Main window: gets the full fade-and-rise entrance instead of the dialog zoom (WPF MainWindowMarker).</summary>
        public bool IsMainWindow { get; set; }

        /// <summary>Plays the open / close animations (default true; Motion.On still decides).</summary>
        public bool Animate { get; set; } = true;

        public QChrome Chrome
        {
            get => _chrome;
            set { if (_chrome == value) return; _chrome = value; BuildChrome(); }
        }

        /// <summary>What the window shows inside its frame (the value you assigned to Content).</summary>
        public Control Body => _host.Child;

        public QWindow()
        {
            try { Icon = _icon ??= new WindowIcon(AssetLoader.Open(new Uri("avares://QDM/Assets/qdm.ico"))); } catch { }
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _frame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
            _frame.Child = _dock;
            _dock.Children.Add(_host);
            _root.Children.Add(_frame);
            _root.Children.Add(_grips);
            _wrapping = true; Content = _root; _wrapping = false;
            BuildChrome();
            ApplyFlow();
            Motion.HookClose(this);
            Loc.LanguageChanged += OnLanguage;
            Closed += (_, _) => Loc.LanguageChanged -= OnLanguage;
            PropertyChanged += (_, e) =>
            {
                if (e.Property == CanResizeProperty || e.Property == WindowStateProperty) { BuildGrips(); TitleBar?.SyncButtons(); }
            };
        }

        void OnLanguage() => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyFlow);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ContentProperty && !_wrapping)
            {
                var v = change.NewValue;
                _wrapping = true;
                try
                {
                    Content = _root;   // releases the new value as the window's logical child first
                    _host.Child = v as Control ?? (v == null ? null : new TextBlock { Text = v.ToString(), Margin = new Thickness(20) });
                }
                finally { _wrapping = false; }
            }
        }

        void BuildChrome()
        {
            if (TitleBar != null) { _dock.Children.Remove(TitleBar); TitleBar = null; }
            switch (_chrome)
            {
                case QChrome.Native:
                    WindowDecorations = WindowDecorations.Full;
                    _frame.BorderThickness = new Thickness(0);
                    break;
                case QChrome.Custom:
                    WindowDecorations = WindowDecorations.None;
                    _frame.BorderThickness = new Thickness(1);
                    break;
                default:
                    WindowDecorations = WindowDecorations.None;
                    _frame.BorderThickness = new Thickness(1);
                    TitleBar = new QTitleBar { BindToWindowTitle = true, FlowDirection = FlowDirection.LeftToRight };
                    DockPanel.SetDock(TitleBar, Dock.Top);
                    _dock.Children.Insert(0, TitleBar);
                    break;
            }
            BuildGrips();
            ApplyFlow();
        }

        /// <summary>Re-applies the direction: drawn caption left-to-right, content by language (Custom: all of it by language).</summary>
        public void ApplyFlow()
        {
            FlowDirection = FlowDirection.LeftToRight;
            if (TitleBar != null) TitleBar.FlowDirection = FlowDirection.LeftToRight;
            _host.FlowDirection = Ui.Flow;
        }

        // ------------------------------------------------------------------ resize edges (no system frame)
        void BuildGrips()
        {
            _grips.Children.Clear();
            if (_chrome == QChrome.Native || !CanResize || WindowState != WindowState.Normal) return;
            const double t = 6;
            void G(WindowEdge edge, HorizontalAlignment h, VerticalAlignment v, double w, double hh, StandardCursorType cur)
            {
                var b = new Border { Background = Brushes.Transparent, HorizontalAlignment = h, VerticalAlignment = v, Cursor = new Cursor(cur) };
                if (!double.IsNaN(w)) b.Width = w;
                if (!double.IsNaN(hh)) b.Height = hh;
                b.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { BeginResizeDrag(edge, e); e.Handled = true; } };
                _grips.Children.Add(b);
            }
            G(WindowEdge.North, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, t / 2, StandardCursorType.TopSide);
            G(WindowEdge.South, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, t, StandardCursorType.BottomSide);
            G(WindowEdge.West, HorizontalAlignment.Left, VerticalAlignment.Stretch, t, double.NaN, StandardCursorType.LeftSide);
            G(WindowEdge.East, HorizontalAlignment.Right, VerticalAlignment.Stretch, t, double.NaN, StandardCursorType.RightSide);
            G(WindowEdge.NorthWest, HorizontalAlignment.Left, VerticalAlignment.Top, t * 2, t * 2, StandardCursorType.TopLeftCorner);
            G(WindowEdge.NorthEast, HorizontalAlignment.Right, VerticalAlignment.Top, t * 2, t / 2, StandardCursorType.TopRightCorner);
            G(WindowEdge.SouthWest, HorizontalAlignment.Left, VerticalAlignment.Bottom, t * 2, t * 2, StandardCursorType.BottomLeftCorner);
            G(WindowEdge.SouthEast, HorizontalAlignment.Right, VerticalAlignment.Bottom, t * 2, t * 2, StandardCursorType.BottomRightCorner);
        }

        // ------------------------------------------------------------------ open animation
        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (_shown) return;
            _shown = true;
            if (!Animate || _host.Child == null) return;
            // dialogs (owned / fixed size) zoom in very slightly; big windows fade and rise
            if (!IsMainWindow && (Owner != null || !CanResize)) Motion.ZoomIn(_host);
            else Ui.Entrance(_host);
        }

        /// <summary>Shows the window as a dialog of <paramref name="owner"/> when it is visible, otherwise as a normal window, and
        /// completes when it closes.</summary>
        public System.Threading.Tasks.Task ShowAndWait(Window owner = null)
        {
            owner ??= DefaultOwner();
            if (owner != null && owner.IsVisible && owner != this)
            {
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                return ShowDialog(owner);
            }
            var tcs = new System.Threading.Tasks.TaskCompletionSource();
            Closed += (_, _) => tcs.TrySetResult();
            Show();
            return tcs.Task;
        }

        /// <summary>The window dialogs belong to when no owner is given: the main window when it is visible (as in WPF).</summary>
        public static Window DefaultOwner()
        {
            var m = App.MainWin;
            return m != null && m.IsVisible && m.WindowState != WindowState.Minimized ? m : null;
        }

        /// <summary>A Label-style TextBlock with a localized text (WPF QWindow.L).</summary>
        public static TextBlock L(string key, string cls = "Label") => Ui.L(key, cls);
    }

    /// <summary>
    /// The QDM caption bar (WPF ProgressWindow / MainWindow title bars): SidebarBrush background, 16px logo, 12px title,
    /// CapBtn minimise / maximise and CloseBtn close. Drag to move, double-click to maximise. Put extra caption buttons
    /// (e.g. the download window's Hide) in <see cref="Extra"/>, or a search box in <see cref="Center"/>.
    /// </summary>
    public class QTitleBar : Grid
    {
        readonly Image _logo = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _title = new() { FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly StackPanel _caps = new() { Orientation = Orientation.Horizontal };
        public Button MinButton { get; } = new() { Classes = { "CapBtn" }, Content = "\uE921" };
        public Button MaxButton { get; } = new() { Classes = { "CapBtn" }, Content = "\uE922" };
        public Button CloseButton { get; } = new() { Classes = { "CloseBtn" }, Content = "\uE8BB" };
        /// <summary>Caption buttons placed before minimise (same height as the bar).</summary>
        public StackPanel Extra { get; } = new() { Orientation = Orientation.Horizontal };
        /// <summary>Middle area (between the title and the caption buttons), e.g. the main window's search box.</summary>
        public Border Center { get; } = new() { VerticalAlignment = VerticalAlignment.Center };

        public bool BindToWindowTitle { get; set; }
        /// <summary>null = only when the window can be resized.</summary>
        public bool? ShowMinimize { get; set; }
        /// <summary>null = only when the window can be resized.</summary>
        public bool? ShowMaximize { get; set; }
        /// <summary>When set, the close button runs this instead of Window.Close().</summary>
        public Action CloseAction { get; set; }

        public string Title { get => _title.Text; set => _title.Text = value; }
        public TextBlock TitleText => _title;
        public Image LogoImage => _logo;

        /// <summary>Bar height (WPF: 32 for dialogs and the download window, 34 for the main window).</summary>
        public double BarHeight
        {
            get => Height;
            set { Height = value; foreach (var c in _caps.Children) if (c is Button b) b.Height = value; foreach (var c in Extra.Children) if (c is Button b) b.Height = value; }
        }

        Window _win;

        public QTitleBar()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto");
            Bind(BackgroundProperty, this.GetResourceObservable("SidebarBrush"));
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), IsHitTestVisible = false };
            _logo.Source = QWindow.Logo;
            RenderOptions.SetBitmapInterpolationMode(_logo, BitmapInterpolationMode.HighQuality);
            left.Children.Add(_logo); left.Children.Add(_title);
            Children.Add(left);
            SetColumn(Center, 1); Children.Add(Center);
            SetColumn(Extra, 2); Children.Add(Extra);
            _caps.Children.Add(MinButton); _caps.Children.Add(MaxButton); _caps.Children.Add(CloseButton);
            SetColumn(_caps, 3); Children.Add(_caps);
            BarHeight = 32;
            MinButton.Click += (_, _) => { if (_win != null) _win.WindowState = WindowState.Minimized; };
            MaxButton.Click += (_, _) => ToggleMax();
            CloseButton.Click += (_, _) => { if (CloseAction != null) CloseAction(); else _win?.Close(); };
            PointerPressed += (_, e) =>
            {
                if (_win == null || e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                if (e.Source is Visual v && IsInButton(v)) return;
                if (e.ClickCount == 2) { ToggleMax(); e.Handled = true; return; }
                _win.BeginMoveDrag(e);
            };
        }

        bool IsInButton(Visual v)
        {
            for (var p = v; p != null && p != this; p = p.GetVisualParent()) if (p is Button || p is TextBox) return true;
            return false;
        }

        void ToggleMax()
        {
            if (_win == null || !_win.CanResize || ShowMaximize == false) return;
            _win.WindowState = _win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _win = TopLevel.GetTopLevel(this) as Window;
            if (_win == null) return;
            if (BindToWindowTitle) _title.Bind(TextBlock.TextProperty, _win.GetObservable(Window.TitleProperty));
            SyncButtons();
        }

        /// <summary>Shows / hides minimise and maximise for the window's state; the maximise glyph follows (E922 / E923).
        /// Like WPF: a fixed-size window (ResizeMode="NoResize") shows only close unless ShowMinimize / ShowMaximize say otherwise.</summary>
        public void SyncButtons()
        {
            if (_win == null) return;
            MinButton.IsVisible = ShowMinimize ?? _win.CanResize;
            MaxButton.IsVisible = ShowMaximize ?? _win.CanResize;
            MaxButton.Content = _win.WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        }
    }

    static class VisualExt
    {
        public static Visual GetVisualParent(this Visual v) => Avalonia.VisualTree.VisualExtensions.GetVisualParent(v);
    }
}
