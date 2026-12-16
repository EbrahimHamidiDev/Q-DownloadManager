using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QDM.Core
{
    /// <summary>
    /// All of QDM's motion in one place.
    ///  * Only Opacity and RenderTransform/LayoutTransform are animated (GPU friendly).
    ///  * Everything respects the "Smooth animations" setting, Windows' "Show animations" (reduce motion)
    ///    and the graphics tier: on software rendering only essential, short transitions run.
    ///  * Decorative loops (shine, pulses) stop while QDM is minimised or living in the tray.
    ///  * The download engine never waits for any of this: animations only read values the engine already published.
    /// </summary>
    public static class Motion
    {
        static readonly IEasingFunction Out = Fz(new CubicEase { EasingMode = EasingMode.EaseOut });
        static readonly IEasingFunction InOut = Fz(new CubicEase { EasingMode = EasingMode.EaseInOut });
        static IEasingFunction Fz(EasingFunctionBase e) { e.Freeze(); return e; }

        static bool _appVisible = true;
        /// <summary>Raised when QDM is minimised / hidden to tray or comes back; decorative loops listen to it.</summary>
        public static event Action VisibilityChanged;

        /// <summary>Hardware tier: 2 = full GPU, 1 = partial, 0 = software.</summary>
        public static int Tier => RenderCapability.Tier >> 16;

        /// <summary>Any animation at all (setting on and Windows' animations not turned off).</summary>
        public static bool On => App.Settings != null && App.Settings.Animations && SystemParameters.ClientAreaAnimation;

        /// <summary>Extra eye candy (loops, shimmer, cross-fades): also needs a GPU and a visible app.</summary>
        public static bool Decorative => On && Tier >= 1 && _appVisible;

        public static bool AppVisible
        {
            get => _appVisible;
            set { if (_appVisible == value) return; _appVisible = value; VisibilityChanged?.Invoke(); }
        }

        /// <summary>Scales durations down on weaker hardware so nothing feels sluggish.</summary>
        public static Duration D(int ms) => new(TimeSpan.FromMilliseconds(Tier >= 2 ? ms : ms * 0.6));

        public static void Init()
        {
            // 4, 5. tooltips open after Windows' hover delay (~400 ms) and fade in (ToolTip style); Windows fades them out.

            // 48. sliders glide to the clicked point instead of jumping
            EventManager.RegisterClassHandler(typeof(Slider), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(SliderClick), true);

            // 73. maximise / restore: content settles with a quick fade
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is not Window w || w is Views.ToastWindow) return;
                w.StateChanged += (_, _) => { if (w.WindowState != WindowState.Minimized && w.Content is UIElement c) Fade(c, 0.6, 1, 160); };
                HookClose(w);
            }));
        }

        // ------------------------------------------------------------------ primitives
        public static void Fade(UIElement e, double from, double to, int ms, Action done = null)
        {
            if (e == null) return;
            if (!On) { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = to; done?.Invoke(); return; }
            var a = new DoubleAnimation(from, to, D(ms)) { EasingFunction = Out };
            a.Completed += (_, _) => { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = to; done?.Invoke(); };
            e.BeginAnimation(UIElement.OpacityProperty, a, HandoffBehavior.SnapshotAndReplace);
        }

        static ScaleTransform EnsureScale(UIElement e)
        {
            if (e.RenderTransform is ScaleTransform st && !st.IsFrozen) return st;
            if (e is FrameworkElement fe) fe.RenderTransformOrigin = new Point(0.5, 0.5);
            st = new ScaleTransform(1, 1); e.RenderTransform = st; return st;
        }

        /// <summary>3, 66, 72. Dialogs open with fade + a very slight zoom.</summary>
        public static void ZoomIn(UIElement e, double from = 0.97, int ms = 200)
        {
            if (!On || e == null) return;
            var st = EnsureScale(e);
            var a = new DoubleAnimation(from, 1, D(ms)) { EasingFunction = Out };
            a.Completed += (_, _) => { st.BeginAnimation(ScaleTransform.ScaleXProperty, null); st.BeginAnimation(ScaleTransform.ScaleYProperty, null); st.ScaleX = st.ScaleY = 1; };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            Fade(e, 0, 1, ms);
        }

        /// <summary>One small "pop" (selected theme, finished download, checked menu item).</summary>
        public static void Pop(UIElement e, double peak = 1.12, int ms = 260)
        {
            if (!On || e == null) return;
            var st = EnsureScale(e);
            var a = new DoubleAnimationUsingKeyFrames { Duration = D(ms) };
            a.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromPercent(0.4), Out));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), InOut));
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// <summary>17, 54. Subtle horizontal nudge for errors (no flashing).</summary>
        public static void Nudge(UIElement e)
        {
            if (!On || e == null) return;
            var tt = e.RenderTransform as TranslateTransform;
            if (tt == null || tt.IsFrozen) { tt = new TranslateTransform(); e.RenderTransform = tt; }
            var a = new DoubleAnimationUsingKeyFrames { Duration = D(360) };
            foreach (var (v, p) in new[] { (-3.0, 0.15), (3.0, 0.35), (-2.0, 0.55), (1.5, 0.75), (0.0, 1.0) })
                a.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromPercent(p)));
            tt.BeginAnimation(TranslateTransform.XProperty, a);
        }

        /// <summary>28, 29, 75, 82. Gentle breathing opacity for "connecting / retrying / connected" indicators.</summary>
        public static void Breathe(UIElement e, bool on, double low = 0.45)
        {
            if (e == null) return;
            if (!on || !Decorative) { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; return; }
            var a = new DoubleAnimation(1, low, new Duration(TimeSpan.FromMilliseconds(900))) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = InOut };
            Timeline.SetDesiredFrameRate(a, 30);
            e.BeginAnimation(UIElement.OpacityProperty, a);
        }

        /// <summary>62, 76. Spinning glyph (refresh, heavy search).</summary>
        public static void Spin(UIElement e, bool on)
        {
            if (e == null) return;
            if (e is FrameworkElement fe) fe.RenderTransformOrigin = new Point(0.5, 0.5);
            var rt = e.RenderTransform as RotateTransform;
            if (rt == null || rt.IsFrozen) { rt = new RotateTransform(); e.RenderTransform = rt; }
            if (!on || !On) { rt.BeginAnimation(RotateTransform.AngleProperty, null); rt.Angle = 0; return; }
            var a = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(0.9))) { RepeatBehavior = RepeatBehavior.Forever };
            rt.BeginAnimation(RotateTransform.AngleProperty, a);
        }

        // ------------------------------------------------------------------ 2. window close fade
        static readonly HashSet<Window> Closing = new();
        static void HookClose(Window w)
        {
            if (w is Views.MainWindow) return;   // main window hides to tray; it fades through Hide()
            w.Closing += (_, e) =>
            {
                if (e.Cancel || !On || Closing.Contains(w) || w.Content is not UIElement c) return;
                e.Cancel = true;
                Closing.Add(w);
                var st = EnsureScale(c);
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, D(120)));
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, D(120)));
                Fade(c, c.Opacity, 0, 120, () =>
                {
                    // DialogResult is already stored, so ShowDialog() still returns it after this Close()
                    try { w.Close(); } catch { }
                });
            };
            w.Closed += (_, _) => Closing.Remove(w);
        }

        // ------------------------------------------------------------------ 11, 12. list rows
        static readonly HashSet<object> Fresh = new();
        public static void MarkFresh(object item) { if (On) Fresh.Add(item); }

        /// <summary>Call from DataGrid.LoadingRow: resets recycled rows and slides in rows for new downloads.</summary>
        public static void OnRowLoading(DataGridRow row)
        {
            row.BeginAnimation(UIElement.OpacityProperty, null);
            row.Opacity = 1;
            row.LayoutTransform = Transform.Identity;
            row.RenderTransform = Transform.Identity;
            if (row.Item != null && Fresh.Remove(row.Item)) Ui.Entrance(row, 10, 260);
        }

        /// <summary>Rows fade out and their space folds shut, then <paramref name="remove"/> runs.</summary>
        public static void RemoveRows(DataGrid grid, IEnumerable<object> items, Action remove)
        {
            var rows = items.Select(i => grid.ItemContainerGenerator.ContainerFromItem(i) as DataGridRow).Where(r => r != null && r.IsVisible).ToList();
            if (!On || rows.Count == 0 || rows.Count > 60) { remove(); return; }
            int left = rows.Count;
            foreach (var r in rows)
            {
                var sc = new ScaleTransform(1, 1);
                r.LayoutTransform = sc;
                r.IsHitTestVisible = false;
                var fold = new DoubleAnimation(1, 0, D(200)) { BeginTime = TimeSpan.FromMilliseconds(70), EasingFunction = InOut };
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, fold);
                Fade(r, 1, 0, 160, () =>
                {
                    if (--left > 0) return;
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
                    t.Tick += (_, _) => { t.Stop(); foreach (var x in rows) { x.IsHitTestVisible = true; x.LayoutTransform = Transform.Identity; } remove(); };
                    t.Start();
                });
            }
        }

        // ------------------------------------------------------------------ 15-18, 24, 25, 28-30. status cell
        /// <summary>
        /// Attach to the status cell's Grid (children: ProgressBar, TextBlock). Reacts to status changes with
        /// colour fades, a pulse while reconnecting, a nudge on failure and a small pop on completion.
        /// </summary>
        public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
            "State", typeof(DownloadStatus), typeof(Motion), new PropertyMetadata(DownloadStatus.Queued, OnState));
        public static DownloadStatus GetState(DependencyObject o) => (DownloadStatus)o.GetValue(StateProperty);
        public static void SetState(DependencyObject o, DownloadStatus v) => o.SetValue(StateProperty, v);

        static void OnState(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Panel p || p.Children.Count < 2) return;
            var bar = p.Children[0] as ProgressBar; var text = p.Children[1] as TextBlock;
            var old = (DownloadStatus)e.OldValue; var now = (DownloadStatus)e.NewValue;
            bool recycled = !p.IsLoaded;   // a recycled row getting a new item: no theatrics
            Breathe(text, now is DownloadStatus.Retrying or DownloadStatus.Connecting or DownloadStatus.Waiting);
            if (bar != null) Fade(bar, bar.Opacity, now == DownloadStatus.Paused || now == DownloadStatus.Error ? 0.55 : 1, recycled ? 1 : 260);
            if (recycled || old == now) return;
            if (now == DownloadStatus.Completed) { Fade(text, 0.2, 1, 320); Pop(text, 1.08, 320); }
            else if (now == DownloadStatus.Error) { Fade(text, 0.3, 1, 220); Nudge(text); }
            else if (now == DownloadStatus.Paused) Fade(text, 0.4, 1, 220);
        }

        // ------------------------------------------------------------------ 18, 26, 27, 65, 80. counting numbers
        /// <summary>
        /// Use instead of Text for values that tick (speed, percent, counters): the number glides from the old
        /// value to the new one; everything around it (units, words) is kept as is. Persian digits stay Persian.
        /// </summary>
        public static readonly DependencyProperty TweenTextProperty = DependencyProperty.RegisterAttached(
            "TweenText", typeof(string), typeof(Motion), new PropertyMetadata(null, OnTweenText));
        public static string GetTweenText(DependencyObject o) => (string)o.GetValue(TweenTextProperty);
        public static void SetTweenText(DependencyObject o, string v) => o.SetValue(TweenTextProperty, v);

        static readonly DependencyProperty TweenValueProperty = DependencyProperty.RegisterAttached(
            "TweenValue", typeof(double), typeof(Motion), new PropertyMetadata(0.0, OnTweenValue));
        static readonly DependencyProperty TweenFormatProperty = DependencyProperty.RegisterAttached("TweenFormat", typeof(Tuple<string, string, int, bool>), typeof(Motion));
        static readonly Regex Num = new(@"[0-9۰-۹]+(?:[.٫][0-9۰-۹]+)?", RegexOptions.Compiled);

        static bool TryParse(string s, out string pre, out double v, out string post, out int dec, out bool fa)
        {
            pre = post = null; v = 0; dec = 0; fa = false;
            if (string.IsNullOrEmpty(s)) return false;
            var m = Num.Match(s);
            if (!m.Success) return false;
            var raw = m.Value; fa = raw.Any(c => c >= '۰' && c <= '۹');
            var latin = new string(raw.Select(c => c >= '۰' && c <= '۹' ? (char)('0' + (c - '۰')) : c == '٫' ? '.' : c).ToArray());
            if (!double.TryParse(latin, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return false;
            int dot = latin.IndexOf('.'); dec = dot < 0 ? 0 : latin.Length - dot - 1;
            pre = s[..m.Index]; post = s[(m.Index + m.Length)..];
            return true;
        }

        static void OnTweenText(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) return;
            var s = (string)e.NewValue;
            var oldFmt = (Tuple<string, string, int, bool>)tb.GetValue(TweenFormatProperty);
            if (!TryParse(s, out var pre, out var v, out var post, out var dec, out var fa))
            {
                tb.BeginAnimation(TweenValueProperty, null); tb.SetValue(TweenFormatProperty, null); tb.Text = s; return;
            }
            var fmt = Tuple.Create(pre, post, dec, fa);
            double from = (double)tb.GetValue(TweenValueProperty);
            bool same = oldFmt != null && oldFmt.Item1 == pre && oldFmt.Item2 == post;
            tb.SetValue(TweenFormatProperty, fmt);
            // different unit (KB -> MB), first value, off-screen or animations off: just show it
            if (!same || !On || !tb.IsVisible || Math.Abs(from - v) < Math.Pow(10, -dec) / 2)
            {
                tb.BeginAnimation(TweenValueProperty, null); tb.SetValue(TweenValueProperty, v); tb.Text = s; return;
            }
            tb.BeginAnimation(TweenValueProperty, new DoubleAnimation(from, v, D(380)) { EasingFunction = Out }, HandoffBehavior.SnapshotAndReplace);
        }

        static void OnTweenValue(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb || tb.GetValue(TweenFormatProperty) is not Tuple<string, string, int, bool> f) return;
            var n = ((double)e.NewValue).ToString("F" + f.Item3, CultureInfo.InvariantCulture);
            if (f.Item4) n = new string(n.Select(c => c >= '0' && c <= '9' ? (char)('۰' + (c - '0')) : c == '.' ? '٫' : c).ToArray());
            tb.Text = f.Item1 + n + f.Item2;
        }

        // ------------------------------------------------------------------ 60. search highlight
        static string _term = "";
        public static event Action SearchTermChanged;
        public static string SearchTerm { get => _term; set { value ??= ""; if (_term == value) return; _term = value; SearchTermChanged?.Invoke(); } }

        public static readonly DependencyProperty HighlightTextProperty = DependencyProperty.RegisterAttached(
            "HighlightText", typeof(string), typeof(Motion), new PropertyMetadata(null, (d, _) => Highlight(d as TextBlock)));
        public static string GetHighlightText(DependencyObject o) => (string)o.GetValue(HighlightTextProperty);
        public static void SetHighlightText(DependencyObject o, string v)
        {
            o.SetValue(HighlightTextProperty, v);
        }

        static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached("Hooked", typeof(bool), typeof(Motion));
        static void Highlight(TextBlock tb)
        {
            if (tb == null) return;
            if (!(bool)tb.GetValue(HookedProperty))
            {
                tb.SetValue(HookedProperty, true);
                Action h = () => Highlight(tb);
                tb.Loaded += (_, _) => { SearchTermChanged -= h; SearchTermChanged += h; Highlight(tb); };
                tb.Unloaded += (_, _) => SearchTermChanged -= h;
                if (tb.IsLoaded) SearchTermChanged += h;
            }
            var text = GetHighlightText(tb) ?? "";
            int i = string.IsNullOrEmpty(_term) ? -1 : text.IndexOf(_term, StringComparison.CurrentCultureIgnoreCase);
            tb.Inlines.Clear();
            if (i < 0) { tb.Inlines.Add(new Run(text)); return; }
            if (i > 0) tb.Inlines.Add(new Run(text[..i]));
            var hit = new Run(text.Substring(i, _term.Length)) { FontWeight = FontWeights.SemiBold };
            hit.SetResourceReference(TextElement.BackgroundProperty, "AccentSoftBrush");
            hit.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            tb.Inlines.Add(hit);
            if (i + _term.Length < text.Length) tb.Inlines.Add(new Run(text[(i + _term.Length)..]));
        }

        // ------------------------------------------------------------------ 45, 46. theme cross-fade
        /// <summary>Snapshot every open window, apply the change, then fade the snapshot away.</summary>
        public static void CrossFade(Action apply)
        {
            var shots = new List<(AdornerLayer layer, Adorner ad)>();
            if (Decorative)
            {
                foreach (Window w in Application.Current.Windows)
                {
                    if (!w.IsVisible || w.WindowState == WindowState.Minimized || w.Content is not FrameworkElement c || c.ActualWidth < 1) continue;
                    var layer = AdornerLayer.GetAdornerLayer(c);
                    if (layer == null) continue;
                    try
                    {
                        var dpi = VisualTreeHelper.GetDpi(c);
                        var bmp = new RenderTargetBitmap((int)Math.Ceiling(c.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(c.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                        bmp.Render(c); bmp.Freeze();
                        var ad = new SnapshotAdorner(c, bmp);
                        layer.Add(ad); shots.Add((layer, ad));
                    }
                    catch { }
                }
            }
            apply();
            foreach (var (layer, ad) in shots)
            {
                var a = new DoubleAnimation(1, 0, D(320)) { EasingFunction = InOut };
                a.Completed += (_, _) => layer.Remove(ad);
                ad.BeginAnimation(UIElement.OpacityProperty, a);
            }
        }

        sealed class SnapshotAdorner : Adorner
        {
            readonly ImageSource _img;
            public SnapshotAdorner(UIElement e, ImageSource img) : base(e) { _img = img; IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext dc)
            {
                var fe = (FrameworkElement)AdornedElement;
                // the snapshot was taken in screen orientation; undo the mirroring of right-to-left content
                if (fe.FlowDirection == FlowDirection.RightToLeft) { dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, fe.ActualWidth, 0)); }
                dc.DrawImage(_img, new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                if (fe.FlowDirection == FlowDirection.RightToLeft) dc.Pop();
            }
        }

        // ------------------------------------------------------------------ 74. skeleton shimmer
        static readonly Dictionary<UIElement, Adorner> Skeletons = new();
        /// <summary>Covers an element with a soft moving shimmer while its data loads.</summary>
        public static void Skeleton(FrameworkElement e, bool on)
        {
            if (e == null) return;
            if (Skeletons.TryGetValue(e, out var old)) { AdornerLayer.GetAdornerLayer(e)?.Remove(old); Skeletons.Remove(e); }
            if (!on) { Fade(e, 0.3, 1, 200); return; }
            var layer = AdornerLayer.GetAdornerLayer(e);
            if (layer == null) return;
            var ad = new ShimmerAdorner(e);
            layer.Add(ad); Skeletons[e] = ad;
        }

        sealed class ShimmerAdorner : Adorner
        {
            readonly LinearGradientBrush _brush;
            readonly TranslateTransform _move = new();
            public ShimmerAdorner(FrameworkElement e) : base(e)
            {
                IsHitTestVisible = false;
                var baseC = ((SolidColorBrush)Application.Current.FindResource("Surface2Brush")).Color;
                var hi = ((SolidColorBrush)Application.Current.FindResource("BorderBrush")).Color;
                _brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), MappingMode = BrushMappingMode.Absolute };
                _brush.GradientStops.Add(new GradientStop(baseC, 0));
                _brush.GradientStops.Add(new GradientStop(hi, 0.5));
                _brush.GradientStops.Add(new GradientStop(baseC, 1));
                _brush.EndPoint = new Point(Math.Max(60, e.ActualWidth), 0.5);
                _brush.Transform = _move;
                if (Decorative)
                {
                    var a = new DoubleAnimation(-Math.Max(60, e.ActualWidth), Math.Max(60, e.ActualWidth), new Duration(TimeSpan.FromSeconds(1.1))) { RepeatBehavior = RepeatBehavior.Forever };
                    Timeline.SetDesiredFrameRate(a, 30);
                    _move.BeginAnimation(TranslateTransform.XProperty, a);
                }
            }
            protected override void OnRender(DrawingContext dc)
            {
                var fe = (FrameworkElement)AdornedElement;
                dc.DrawRoundedRectangle(_brush, null, new Rect(0, 1, Math.Max(fe.ActualWidth, 60), Math.Max(fe.ActualHeight - 2, 10)), 4, 4);
            }
        }

        // ------------------------------------------------------------------ 48. slider glide
        static void SliderClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Slider s || !On) return;
            if (e.OriginalSource is DependencyObject src && FindParent<Thumb>(src) != null) return;   // dragging the thumb itself
            if (s.Template?.FindName("PART_Track", s) is not Track track) return;
            double v = track.ValueFromPoint(e.GetPosition(track));
            if (double.IsNaN(v)) return;
            if (s.IsSnapToTickEnabled && s.TickFrequency > 0) v = Math.Round(v / s.TickFrequency) * s.TickFrequency;
            v = Math.Clamp(v, s.Minimum, s.Maximum);
            var a = new DoubleAnimation(s.Value, v, D(200)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop };
            a.Completed += (_, _) => s.Value = v;
            s.BeginAnimation(RangeBase.ValueProperty, a);
            s.Value = v;
            e.Handled = true;
        }

        public static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T) d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }
    }
}
