using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QDM.Core;

namespace QDM.Views
{
    /// <summary>Base for all QDM windows: theme, font, RTL and dark title bar.</summary>
    public class QWindow : Window
    {
        public QWindow()
        {
            Style = (Style)Application.Current.FindResource("QWindow");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/qdm.ico")); } catch { }
            SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
            if (Owner == null && App.MainWin != null && App.MainWin.IsVisible && !ReferenceEquals(App.MainWin, this)) { try { Owner = App.MainWin; } catch { } }
            if (Owner == null) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        public static TextBlock L(string key, string style = "Label") => new() { Text = Loc.T(key), Style = (Style)Application.Current.FindResource(style) };
    }

    public static class Dialog
    {
        static Window Build(string title, string message, out StackPanel buttons, out TextBox input, bool withInput, string initial, bool multiline = false)
        {
            var w = new QWindow { Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, MinWidth = 380, MaxWidth = 620 };
            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 18) };
            root.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H2") });
            root.Children.Add(new TextBox
            {
                Text = message, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                Foreground = (Brush)Application.Current.FindResource("TextDimBrush"), Margin = new Thickness(0, 0, 0, 14), MaxWidth = 560
            });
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

        public static bool Confirm(string message, string title = null)
        {
            var w = Build(title ?? "QDM", message, out var bp, out _, false, null);
            bool res = false;
            var yes = new Button { Content = Loc.T("Yes"), Style = (Style)Application.Current.FindResource("PrimaryBtn"), MinWidth = 90, IsDefault = true };
            var no = new Button { Content = Loc.T("No"), MinWidth = 90, Margin = new Thickness(8, 0, 8, 0), IsCancel = true };
            yes.Click += (_, _) => { res = true; w.Close(); };
            no.Click += (_, _) => w.Close();
            yes.Margin = new Thickness(0); no.Margin = new Thickness(8, 0, 0, 0); bp.Children.Add(yes); bp.Children.Add(no);
            w.ShowDialog();
            return res;
        }

        /// <summary>Up to three buttons; returns the index pressed, or -1 when closed.</summary>
        public static int Choose(string message, params string[] options)
        {
            var w = Build("QDM", message, out var bp, out _, false, null);
            int res = -1;
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;
                var b = new Button { Content = options[i], MinWidth = 90, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0) };
                if (i == 0) { b.Style = (Style)Application.Current.FindResource("PrimaryBtn"); b.IsDefault = true; }
                if (i == options.Length - 1) b.IsCancel = true;
                b.Click += (_, _) => { res = idx; w.Close(); };
                bp.Children.Add(b);
            }
            w.ShowDialog();
            return res;
        }

        public static void Info(string message, string title = null)
        {
            var w = Build(title ?? "QDM", message, out var bp, out _, false, null);
            var ok = new Button { Content = Loc.T("OK"), Style = (Style)Application.Current.FindResource("PrimaryBtn"), MinWidth = 90, IsDefault = true, IsCancel = true };
            ok.Click += (_, _) => w.Close();
            bp.Children.Add(ok);
            w.ShowDialog();
        }

        public static string Prompt(string title, string message, string initial, bool allowEmpty = false)
        {
            var w = Build(title, message, out var bp, out var tb, true, initial);
            string res = null;
            var ok = new Button { Content = Loc.T("OK"), Style = (Style)Application.Current.FindResource("PrimaryBtn"), MinWidth = 90, IsDefault = true };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 90, Margin = new Thickness(8, 0, 8, 0), IsCancel = true };
            ok.Click += (_, _) => { res = tb.Text; w.Close(); };
            cancel.Click += (_, _) => w.Close();
            cancel.Margin = new Thickness(8, 0, 0, 0); bp.Children.Add(ok); bp.Children.Add(cancel);
            w.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
            w.ShowDialog();
            return res;
        }
    }

    /// <summary>Modern toast notification in the corner of the screen.</summary>
    public class ToastWindow : Window
    {
        static readonly System.Collections.Generic.List<ToastWindow> Open = new();

        public static void Show(string title, string msg, bool error, Action onClick, DownloadItem item)
        {
            var t = new ToastWindow(title, msg, error, onClick, item);
            t.Show();
        }

        ToastWindow(string title, string msg, bool error, Action onClick, DownloadItem item)
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = true;
            ResizeMode = ResizeMode.NoResize; Width = 370; SizeToContent = SizeToContent.Height; ShowActivated = false;
            FlowDirection = Loc.Instance.Flow;
            FontFamily = (FontFamily)Application.Current.FindResource("AppFont");
            var accent = (Brush)Application.Current.FindResource(error ? "ErrorBrush" : "AccentBrush");
            var card = new Border
            {
                Margin = new Thickness(12), CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 12, 10, 12),
                Background = (Brush)Application.Current.FindResource("SurfaceBrush"), BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"), BorderThickness = new Thickness(1),
                Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("CardShadow"), Cursor = System.Windows.Input.Cursors.Hand
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var badge = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(9), Background = (Brush)Application.Current.FindResource("Surface2Brush"), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            badge.Child = new IconView { Kind = error ? "close" : item != null ? item.IconKind : "link", Brush = accent, Width = 20, Height = 20 };
            g.Children.Add(badge);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = (Brush)Application.Current.FindResource("TextBrush") });
            sp.Children.Add(new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap, MaxHeight = 60, Margin = new Thickness(0, 3, 0, 0), FontSize = 12, Foreground = (Brush)Application.Current.FindResource("TextDimBrush") });
            if (item != null && !error)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                var open = new Button { Content = Loc.T("OpenFile"), Style = (Style)Application.Current.FindResource("PrimaryBtn"), Padding = new Thickness(12, 5, 12, 5), FontSize = 12 };
                open.Click += (_, e) => { e.Handled = true; Util.OpenShell(item.FullPath); Close(); };
                var folder = new Button { Content = Loc.T("OpenFolder"), Padding = new Thickness(12, 5, 12, 5), FontSize = 12, Margin = new Thickness(8, 0, 8, 0) };
                folder.Click += (_, e) => { e.Handled = true; Util.ShowInFolder(item.FullPath); Close(); };
                row.Children.Add(open); row.Children.Add(folder);
                sp.Children.Add(row);
            }
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var x = new Button { Content = "\uE711", Style = (Style)Application.Current.FindResource("IconBtn"), Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Top };
            x.Click += (_, e) => { e.Handled = true; Close(); };
            Grid.SetColumn(x, 2); g.Children.Add(x);
            // 56. thin bar that shrinks while the toast is showing
            var life = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = accent, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -8), RenderTransformOrigin = new Point(0, 0.5) };
            var lifeScale = new ScaleTransform(1, 1); life.RenderTransform = lifeScale;
            Grid.SetColumnSpan(life, 3); g.Children.Add(life);
            card.Child = g;
            card.MouseLeftButtonUp += (_, _) => { onClick?.Invoke(); Close(); };
            Content = card;

            Loaded += (_, _) =>
            {
                var wa = SystemParameters.WorkArea;
                double offset = Open.Where(o => o != this).Sum(o => o.ActualHeight);
                Left = Loc.IsFa ? wa.Left + 4 : wa.Right - ActualWidth - 4;
                Top = wa.Bottom - ActualHeight - 4 - offset;
                if (!Motion.On) return;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                BeginAnimation(TopProperty, new DoubleAnimation(Top + 24, Top, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            };
            Open.Add(this);
            Closed += (_, _) => { Open.Remove(this); Restack(); };
            var secs = item == null && !error ? 5 : error ? 9 : 7;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(secs) };
            timer.Tick += (_, _) => { timer.Stop(); if (!IsMouseOver) FadeClose(); else { timer.Start(); RunLife(); } };
            timer.Start();
            void RunLife() { if (Motion.On) lifeScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0, TimeSpan.FromSeconds(secs))); else life.Visibility = Visibility.Collapsed; }
            Loaded += (_, _) => RunLife();
            MouseEnter += (_, _) => { lifeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); lifeScale.ScaleX = 1; };
            if (error) Loaded += (_, _) => Motion.Nudge(card);   // 54
            // 57. drag sideways to dismiss
            double downX = double.NaN; var slide = new TranslateTransform(); card.RenderTransform = slide;
            card.PreviewMouseLeftButtonDown += (_, e) => downX = e.GetPosition(this).X;
            card.PreviewMouseMove += (_, e) =>
            {
                if (double.IsNaN(downX) || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
                slide.X = e.GetPosition(this).X - downX; card.Opacity = Math.Max(0.2, 1 - Math.Abs(slide.X) / 260);
            };
            card.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (double.IsNaN(downX)) return;
                double dx = slide.X; downX = double.NaN;
                if (Math.Abs(dx) > 90) { e.Handled = true; SwipeClose(Math.Sign(dx)); }
                else if (Math.Abs(dx) > 4) { e.Handled = true; slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180))); card.Opacity = 1; }
            };
            _slide = slide; _card = card;
        }

        TranslateTransform _slide; Border _card;
        void SwipeClose(int dir)
        {
            if (!Motion.On) { Close(); return; }
            var a = new DoubleAnimation(_slide.X, dir * 420, TimeSpan.FromMilliseconds(200));
            a.Completed += (_, _) => Close();
            _slide.BeginAnimation(TranslateTransform.XProperty, a);
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        }

        /// <summary>58. When one toast leaves, the ones above glide down into its place.</summary>
        static void Restack()
        {
            var wa = SystemParameters.WorkArea; double y = wa.Bottom - 4;
            foreach (var t in Open)
            {
                y -= t.ActualHeight;
                if (Math.Abs(t.Top - y) < 1) continue;
                if (Motion.On) t.BeginAnimation(TopProperty, new DoubleAnimation(t.Top, y, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                else t.Top = y;
            }
        }

        void FadeClose()
        {
            var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
            a.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, a);
        }
    }

    /// <summary>"Your computer will shut down in N seconds" with cancel.</summary>
    public class CountdownWindow : QWindow
    {
        public CountdownWindow(PostAction action)
        {
            Title = "QDM"; Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; Topmost = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            int left = 60;
            var sp = new StackPanel { Margin = new Thickness(24) };
            sp.Children.Add(new TextBlock { Text = Loc.T("AllComplete"), Style = (Style)FindResource("H2") });
            var msg = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextDimBrush"), Margin = new Thickness(0, 0, 0, 12) };
            sp.Children.Add(msg);
            var pb = new ProgressBar { Maximum = 60, Value = 60, Margin = new Thickness(0, 0, 0, 16) };
            sp.Children.Add(pb);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 100, IsCancel = true };
            var now = new Button { Content = Loc.T("pa_" + action), Style = (Style)FindResource("PrimaryBtn"), MinWidth = 120, Margin = new Thickness(8, 0, 8, 0) };
            now.Margin = new Thickness(0); cancel.Margin = new Thickness(8, 0, 0, 0); row.Children.Add(now); row.Children.Add(cancel);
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
            t.Start();
        }
    }

    /// <summary>Help › View log: the last part of qdm.log, newest at the bottom.</summary>
    public class LogWindow : QWindow
    {
        static LogWindow _open;
        public static void Open()
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new LogWindow(); _open.Closed += (_, _) => _open = null; _open.Show();
        }

        readonly TextBox _box;
        LogWindow()
        {
            Title = Loc.T("LogTitle"); Width = 760; Height = 480; MinWidth = 480; MinHeight = 280;
            var root = new DockPanel { Margin = new Thickness(16) };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(bar, Dock.Bottom);
            var refresh = new Button { Content = Loc.T("Refresh"), MinWidth = 90 };
            var folder = new Button { Content = Loc.T("OpenFolder"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            var close = new Button { Content = Loc.T("Close"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true, Style = (Style)Application.Current.FindResource("PrimaryBtn") };
            refresh.Click += (_, _) => Load();
            folder.Click += (_, _) => Util.ShowInFolder(Log.FilePath);
            close.Click += (_, _) => Close();
            bar.Children.Add(refresh); bar.Children.Add(folder); bar.Children.Add(close);
            root.Children.Add(bar);
            _box = new TextBox
            {
                IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, FlowDirection = FlowDirection.LeftToRight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap, VerticalContentAlignment = VerticalAlignment.Top, AcceptsReturn = true
            };
            root.Children.Add(_box);
            Content = root;
            Load();
        }

        void Load()
        {
            var t = Log.ReadAll();
            if (t.Length > 200_000) t = t[^200_000..];
            _box.Text = string.IsNullOrEmpty(t) ? Loc.T("LogEmpty") : t;
            _box.ScrollToEnd();
        }
    }
}
