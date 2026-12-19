using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QDM.Core;

namespace QDM.Desktop.Infra
{
    /// <summary>Easing curves with the same maths as WPF's CubicEase / BackEase.</summary>
    public static class Ease
    {
        public static double Linear(double t) => t;
        public static double CubicOut(double t) => 1 - Math.Pow(1 - t, 3);
        public static double CubicInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        /// <summary>WPF BackEase EaseOut with the given Amplitude.</summary>
        public static Func<double, double> BackOut(double amplitude) => t => { var u = 1 - t; return 1 - (u * u * u - u * amplitude * Math.Sin(Math.PI * u)); };
    }

    /// <summary>WPF BackEase (EaseOut) with an Amplitude, for XAML transitions: &lt;infra:BackOut Amplitude="0.5"/&gt;.</summary>
    public class BackOut : Avalonia.Animation.Easings.Easing
    {
        public double Amplitude { get; set; } = 1;
        public override double Ease(double progress) { var u = 1 - progress; return 1 - (u * u * u - u * Amplitude * Math.Sin(Math.PI * u)); }
    }

    /// <summary>WPF CubicEase EaseOut, for XAML transitions.</summary>
    public class CubicOut : Avalonia.Animation.Easings.Easing
    {
        public override double Ease(double progress) => 1 - Math.Pow(1 - progress, 3);
    }

    /// <summary>
    /// A tiny frame-driven tween engine (one shared UI-thread timer). Each (target, channel) pair runs at most one tween:
    /// starting another replaces it, like WPF's BeginAnimation with SnapshotAndReplace.
    /// </summary>
    public sealed class Tween
    {
        static readonly ConditionalWeakTable<object, Dictionary<string, Tween>> Running = new();
        static readonly List<Tween> Active = new();
        static DispatcherTimer _timer;

        object _target; string _channel;
        double _from, _to; double _ms; Func<double, double> _ease; Action<double> _apply; Action _done;
        bool _repeat, _autoReverse; long _start; int _minFrameMs; long _lastFrame;
        public bool IsRunning { get; private set; }

        /// <summary>Animates a value from <paramref name="from"/> to <paramref name="to"/>, calling <paramref name="apply"/> each frame.</summary>
        public static Tween Run(object target, string channel, double from, double to, TimeSpan duration, Action<double> apply,
            Func<double, double> ease = null, Action done = null, bool repeat = false, bool autoReverse = false, int fps = 60)
        {
            Stop(target, channel);
            var t = new Tween
            {
                _target = target, _channel = channel, _from = from, _to = to, _ms = Math.Max(1, duration.TotalMilliseconds), _ease = ease ?? Ease.CubicOut,
                _apply = apply, _done = done, _repeat = repeat, _autoReverse = autoReverse, _start = Stopwatch.GetTimestamp(), _minFrameMs = 1000 / Math.Max(1, fps) - 2, IsRunning = true
            };
            var map = Running.GetOrCreateValue(target);
            map[channel] = t;
            Active.Add(t);
            apply(from);
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
                _timer.Tick += (_, _) => Tick();
            }
            if (!_timer.IsEnabled) _timer.Start();
            return t;
        }

        /// <summary>Stops the tween on this channel (the value stays where it is, like BeginAnimation(p, null) + set).</summary>
        public static void Stop(object target, string channel)
        {
            if (target == null || !Running.TryGetValue(target, out var map) || !map.TryGetValue(channel, out var t)) return;
            t.IsRunning = false; Active.Remove(t); map.Remove(channel);
        }

        public static bool IsActive(object target, string channel) => target != null && Running.TryGetValue(target, out var map) && map.ContainsKey(channel);

        static void Tick()
        {
            var now = Stopwatch.GetTimestamp();
            foreach (var t in Active.ToArray())
            {
                if (!t.IsRunning) continue;
                double el = (now - t._start) * 1000.0 / Stopwatch.Frequency;
                if (t._minFrameMs > 20 && (now - t._lastFrame) * 1000.0 / Stopwatch.Frequency < t._minFrameMs && el < t._ms) continue;
                t._lastFrame = now;
                double p = el / t._ms;
                if (t._repeat)
                {
                    if (t._autoReverse) { var c = p % 2; p = c > 1 ? 2 - c : c; }
                    else p %= 1;
                    t.Apply(p); continue;
                }
                if (p >= 1)
                {
                    t.Apply(1);
                    t.IsRunning = false; Active.Remove(t);
                    if (Running.TryGetValue(t._target, out var map) && map.TryGetValue(t._channel, out var cur) && cur == t) map.Remove(t._channel);
                    try { t._done?.Invoke(); } catch (Exception ex) { Log.Warn("Animation callback failed: " + ex.Message); }
                    continue;
                }
                t.Apply(p);
            }
            if (Active.Count == 0) _timer.Stop();
        }

        void Apply(double p)
        {
            try { _apply(_from + (_to - _from) * _ease(Math.Clamp(p, 0, 1))); }
            catch (Exception ex) { IsRunning = false; Active.Remove(this); Log.Warn("Animation failed: " + ex.Message); }
        }
    }

    /// <summary>
    /// All of QDM's motion in one place (port of src/QDM/Core/Motion.cs).
    ///  * Only Opacity and RenderTransform are animated.
    ///  * Everything respects the "Smooth animations" setting (AppSettings.Animations) and the system's reduce-motion
    ///    preference (GNOME / GTK "enable-animations", macOS "Reduce motion", or QDM_REDUCE_MOTION=1).
    ///  * Decorative loops (shine, pulses, shimmer) stop while QDM is minimised or living in the tray (AppVisible = false).
    /// </summary>
    public static class Motion
    {
        static bool _appVisible = true;
        /// <summary>Raised when QDM is minimised / hidden to tray or comes back; decorative loops listen to it.</summary>
        public static event Action VisibilityChanged;

        static bool? _sysReduce;
        /// <summary>The desktop asked for reduced motion (checked once per run).</summary>
        public static bool SystemReduceMotion => _sysReduce ??= DetectReduceMotion();

        /// <summary>Any animation at all (setting on and the system's animations not turned off).</summary>
        public static bool On => CoreHost.Settings != null && CoreHost.Settings.Animations && !SystemReduceMotion;

        /// <summary>Extra eye candy (loops, shimmer, cross-fades): also needs a visible app.</summary>
        public static bool Decorative => On && _appVisible;

        public static bool AppVisible
        {
            get => _appVisible;
            set { if (_appVisible == value) return; _appVisible = value; VisibilityChanged?.Invoke(); }
        }

        /// <summary>Duration helper (kept for parity with WPF's Motion.D).</summary>
        public static TimeSpan D(int ms) => TimeSpan.FromMilliseconds(ms);

        static bool DetectReduceMotion()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("QDM_REDUCE_MOTION") is string v && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase))) return true;
                if (OperatingSystem.IsMacOS()) return Run("defaults", "read com.apple.universalaccess reduceMotion")?.Trim() == "1";
                if (OperatingSystem.IsLinux()) return Run("gsettings", "get org.gnome.desktop.interface enable-animations")?.Trim() == "false";
            }
            catch { }
            return false;
        }

        static string Run(string exe, string args)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
                if (p == null) return null;
                if (!p.WaitForExit(800)) { try { p.Kill(); } catch { } return null; }
                return p.StandardOutput.ReadToEnd();
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ transforms
        internal static T EnsureTransform<T>(Visual e) where T : Transform, new()
        {
            if (e.RenderTransform is T t) return t;
            e.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            t = new T(); e.RenderTransform = t; return t;
        }

        // ------------------------------------------------------------------ primitives
        /// <summary>Opacity from → to. With animations off it jumps to the end value (and still calls done).</summary>
        public static void Fade(Visual e, double from, double to, int ms, Action done = null)
        {
            if (e == null) return;
            if (!On) { Tween.Stop(e, "opacity"); e.Opacity = to; done?.Invoke(); return; }
            Tween.Run(e, "opacity", from, to, D(ms), v => e.Opacity = v, Ease.CubicOut, () => { e.Opacity = to; done?.Invoke(); });
        }

        /// <summary>Dialogs open with fade + a very slight zoom.</summary>
        public static void ZoomIn(Visual e, double from = 0.97, int ms = 200)
        {
            if (!On || e == null) return;
            var st = EnsureTransform<ScaleTransform>(e);
            Tween.Run(e, "scale", from, 1, D(ms), v => { st.ScaleX = v; st.ScaleY = v; }, Ease.CubicOut);
            Fade(e, 0, 1, ms);
        }

        /// <summary>One small "pop" (selected theme, finished download, checked menu item).</summary>
        public static void Pop(Visual e, double peak = 1.12, int ms = 260)
        {
            if (!On || e == null) return;
            var st = EnsureTransform<ScaleTransform>(e);
            // 0 → 40%: up to peak (ease out); 40% → 100%: back to 1 (ease in-out)
            Tween.Run(e, "scale", 0, 1, D(ms), p =>
            {
                double v = p < 0.4 ? 1 + (peak - 1) * Ease.CubicOut(p / 0.4) : peak + (1 - peak) * Ease.CubicInOut((p - 0.4) / 0.6);
                st.ScaleX = v; st.ScaleY = v;
            }, Ease.Linear);
        }

        /// <summary>Subtle horizontal nudge for errors (no flashing).</summary>
        public static void Nudge(Visual e)
        {
            if (!On || e == null) return;
            var tt = EnsureTransform<TranslateTransform>(e);
            var keys = new[] { (0.0, 0.0), (0.15, -3.0), (0.35, 3.0), (0.55, -2.0), (0.75, 1.5), (1.0, 0.0) };
            Tween.Run(e, "nudge", 0, 1, D(360), p =>
            {
                for (int i = 1; i < keys.Length; i++)
                    if (p <= keys[i].Item1) { var (p0, v0) = keys[i - 1]; var (p1, v1) = keys[i]; tt.X = v0 + (v1 - v0) * (p - p0) / (p1 - p0); return; }
                tt.X = 0;
            }, Ease.Linear);
        }

        /// <summary>Gentle breathing opacity for "connecting / retrying / connected" indicators (30 fps).</summary>
        public static void Breathe(Visual e, bool on, double low = 0.45)
        {
            if (e == null) return;
            if (!on || !Decorative) { if (Tween.IsActive(e, "breathe")) { Tween.Stop(e, "breathe"); e.Opacity = 1; } return; }
            if (Tween.IsActive(e, "breathe")) return;
            Tween.Run(e, "breathe", 1, low, TimeSpan.FromMilliseconds(900), v => e.Opacity = v, Ease.CubicInOut, null, repeat: true, autoReverse: true, fps: 30);
        }

        /// <summary>Spinning glyph (refresh, heavy search).</summary>
        public static void Spin(Visual e, bool on)
        {
            if (e == null) return;
            var rt = EnsureTransform<RotateTransform>(e);
            if (!on || !On) { Tween.Stop(e, "spin"); rt.Angle = 0; return; }
            if (Tween.IsActive(e, "spin")) return;
            Tween.Run(e, "spin", 0, 360, TimeSpan.FromSeconds(0.9), v => rt.Angle = v, Ease.Linear, null, repeat: true);
        }

        // ------------------------------------------------------------------ window close fade
        static readonly HashSet<Window> Closing = new();
        /// <summary>Content shrinks to 98.5% and fades in 120 ms, then the window really closes. QWindow calls this.</summary>
        public static void HookClose(Window w)
        {
            w.Closing += (_, e) =>
            {
                if (e.Cancel || !On || Closing.Contains(w) || w.Content is not Visual c || !w.IsVisible) return;
                e.Cancel = true;
                Closing.Add(w);
                var st = EnsureTransform<ScaleTransform>(c);
                Tween.Run(c, "scale", 1, 0.985, D(120), v => { st.ScaleX = v; st.ScaleY = v; });
                Fade(c, c.Opacity, 0, 120, () => { try { w.Close(); } catch { } });
            };
            w.Closed += (_, _) => Closing.Remove(w);
        }

        // ------------------------------------------------------------------ list rows (ListBox stands in for WPF's DataGrid)
        static readonly HashSet<object> Fresh = new();
        /// <summary>Mark a just-added item so its row slides in when it first appears.</summary>
        public static void MarkFresh(object item) { if (On && item != null) Fresh.Add(item); }

        /// <summary>Call from ItemsControl.ContainerPrepared: resets recycled rows and slides in rows for new downloads.</summary>
        public static void OnRowLoading(Control row, object item)
        {
            if (row == null) return;
            Tween.Stop(row, "opacity"); row.Opacity = 1; row.RenderTransform = null;
            if (item != null && Fresh.Remove(item)) Ui.Entrance(row, 10, 260);
        }

        /// <summary>Rows fade out, then <paramref name="remove"/> runs.</summary>
        public static void RemoveRows(ItemsControl list, IEnumerable<object> items, Action remove)
        {
            var rows = items.Select(i => list.ContainerFromItem(i)).Where(r => r != null && r.IsEffectivelyVisible).ToList();
            if (!On || rows.Count == 0 || rows.Count > 60) { remove(); return; }
            int left = rows.Count;
            foreach (var r in rows)
            {
                r.IsHitTestVisible = false;
                var st = EnsureTransform<ScaleTransform>(r);
                Tween.Run(r, "scale", 1, 0, D(200), v => st.ScaleY = v, Ease.CubicInOut);
                Fade(r, 1, 0, 160, () =>
                {
                    if (--left > 0) return;
                    DispatcherTimer.RunOnce(() => { foreach (var x in rows) { x.IsHitTestVisible = true; x.RenderTransform = null; x.Opacity = 1; } remove(); }, TimeSpan.FromMilliseconds(130));
                });
            }
        }

        // ------------------------------------------------------------------ status cell
        static readonly ConditionalWeakTable<Panel, object> LastState = new();
        /// <summary>
        /// Port of the Motion.State attached property: call with the status cell's panel (children: ProgressBar, TextBlock)
        /// whenever the status may have changed. Colour fades, pulse while reconnecting, nudge on failure, pop on completion.
        /// </summary>
        public static void SetState(Panel p, DownloadStatus now, bool recycled = false)
        {
            if (p == null || p.Children.Count < 2) return;
            var bar = p.Children[0] as ProgressBar; var text = p.Children[1] as TextBlock;
            DownloadStatus? old = LastState.TryGetValue(p, out var o) ? (DownloadStatus)o : null;
            LastState.AddOrUpdate(p, now);
            Breathe(text, now is DownloadStatus.Retrying or DownloadStatus.Connecting or DownloadStatus.Waiting);
            if (bar != null) Fade(bar, bar.Opacity, now == DownloadStatus.Paused || now == DownloadStatus.Error ? 0.55 : 1, recycled ? 1 : 260);
            if (recycled || old == null || old == now) return;
            if (now == DownloadStatus.Completed) { Fade(text, 0.2, 1, 320); Pop(text, 1.08, 320); }
            else if (now == DownloadStatus.Error) { Fade(text, 0.3, 1, 220); Nudge(text); }
            else if (now == DownloadStatus.Paused) Fade(text, 0.4, 1, 220);
        }

        // ------------------------------------------------------------------ counting numbers
        sealed class TweenState { public string Pre, Post; public int Dec; public bool Fa; public double Value; public string Text; }
        static readonly ConditionalWeakTable<TextBlock, TweenState> Tweens = new();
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

        public static string GetTweenText(TextBlock tb) => tb != null && Tweens.TryGetValue(tb, out var st) ? st.Text : tb?.Text;

        /// <summary>
        /// Use instead of Text for values that tick (speed, percent, counters): the number glides from the old value to the
        /// new one; everything around it (units, words) is kept as is. Persian digits stay Persian.
        /// </summary>
        public static void SetTweenText(TextBlock tb, string s)
        {
            if (tb == null) return;
            var st = Tweens.GetOrCreateValue(tb);
            if (st.Text == s) return;
            st.Text = s;
            if (!TryParse(s, out var pre, out var v, out var post, out var dec, out var fa))
            {
                Tween.Stop(tb, "tweentext"); st.Pre = null; tb.Text = s; return;
            }
            double from = st.Value;
            bool same = st.Pre == pre && st.Post == post;
            st.Pre = pre; st.Post = post; st.Dec = dec; st.Fa = fa;
            // different unit (KB -> MB), first value, off-screen or animations off: just show it
            if (!same || !On || !tb.IsEffectivelyVisible || Math.Abs(from - v) < Math.Pow(10, -dec) / 2)
            {
                Tween.Stop(tb, "tweentext"); st.Value = v; tb.Text = s; return;
            }
            Tween.Run(tb, "tweentext", from, v, D(380), x =>
            {
                st.Value = x;
                var n = x.ToString("F" + st.Dec, CultureInfo.InvariantCulture);
                if (st.Fa) n = new string(n.Select(c => c >= '0' && c <= '9' ? (char)('۰' + (c - '0')) : c == '.' ? '٫' : c).ToArray());
                tb.Text = st.Pre + n + st.Post;
            }, Ease.CubicOut);
        }

        // ------------------------------------------------------------------ search highlight
        static string _term = "";
        public static event Action SearchTermChanged;
        public static string SearchTerm { get => _term; set { value ??= ""; if (_term == value) return; _term = value; SearchTermChanged?.Invoke(); } }

        static readonly ConditionalWeakTable<TextBlock, string> HiText = new();
        /// <summary>Shows <paramref name="text"/> with the current <see cref="SearchTerm"/> match highlighted (semibold, accent on AccentSoft).</summary>
        public static void SetHighlightText(TextBlock tb, string text)
        {
            if (tb == null) return;
            bool hooked = HiText.TryGetValue(tb, out _);
            HiText.AddOrUpdate(tb, text ?? "");
            if (!hooked)
            {
                Action h = () => Highlight(tb);
                tb.AttachedToVisualTree += (_, _) => { SearchTermChanged -= h; SearchTermChanged += h; Highlight(tb); };
                tb.DetachedFromVisualTree += (_, _) => SearchTermChanged -= h;
                if (tb.IsAttachedToVisualTree()) SearchTermChanged += h;
            }
            Highlight(tb);
        }

        static void Highlight(TextBlock tb)
        {
            if (!HiText.TryGetValue(tb, out var text)) return;
            int i = string.IsNullOrEmpty(_term) ? -1 : text.IndexOf(_term, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) { tb.Inlines = null; tb.Text = text; return; }
            var inl = new InlineCollection();
            if (i > 0) inl.Add(new Run(text[..i]));
            var hit = new Run(text.Substring(i, _term.Length)) { FontWeight = FontWeight.SemiBold };
            hit.Bind(TextElement.BackgroundProperty, hit.GetResourceObservable("AccentSoftBrush"));
            hit.Bind(TextElement.ForegroundProperty, hit.GetResourceObservable("AccentBrush"));
            inl.Add(hit);
            if (i + _term.Length < text.Length) inl.Add(new Run(text[(i + _term.Length)..]));
            tb.Inlines = inl;
        }

        // ------------------------------------------------------------------ theme cross-fade
        /// <summary>Snapshot every open window, apply the change, then fade the snapshot away (320 ms).</summary>
        public static void CrossFade(Action apply)
        {
            var shots = new List<(AdornerLayer layer, Image img)>();
            if (Decorative && Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
            {
                foreach (var w in d.Windows)
                {
                    if (!w.IsVisible || w.WindowState == WindowState.Minimized || w.Content is not Control c || c.Bounds.Width < 1) continue;
                    var layer = AdornerLayer.GetAdornerLayer(c);
                    if (layer == null) continue;
                    try
                    {
                        var scale = w.RenderScaling;
                        var bmp = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(c.Bounds.Width * scale), (int)Math.Ceiling(c.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
                        bmp.Render(c);
                        var img = new Image { Source = bmp, Stretch = Stretch.Fill, IsHitTestVisible = false, Width = c.Bounds.Width, Height = c.Bounds.Height, FlowDirection = FlowDirection.LeftToRight };
                        AdornerLayer.SetAdornedElement(img, c);
                        layer.Children.Add(img); shots.Add((layer, img));
                    }
                    catch { }
                }
            }
            apply();
            foreach (var (layer, img) in shots)
                Tween.Run(img, "opacity", 1, 0, D(320), v => img.Opacity = v, Ease.CubicInOut, () => { layer.Children.Remove(img); (img.Source as IDisposable)?.Dispose(); });
        }

        // ------------------------------------------------------------------ skeleton shimmer
        static readonly Dictionary<Control, Border> Skeletons = new();
        /// <summary>Covers an element with a soft moving shimmer while its data loads.</summary>
        public static void Skeleton(Control e, bool on)
        {
            if (e == null) return;
            if (Skeletons.TryGetValue(e, out var old)) { Tween.Stop(old, "shimmer"); AdornerLayer.GetAdornerLayer(e)?.Children.Remove(old); Skeletons.Remove(e); }
            if (!on) { Fade(e, 0.3, 1, 200); return; }
            var layer = AdornerLayer.GetAdornerLayer(e);
            if (layer == null) return;
            var baseC = ThemeManager.ColorOf("Surface2Brush"); var hi = ThemeManager.ColorOf("BorderBrush");
            double w = Math.Max(60, e.Bounds.Width);
            var move = new TranslateTransform();
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Absolute), EndPoint = new RelativePoint(w, 0.5, RelativeUnit.Absolute),
                GradientStops = { new GradientStop(baseC, 0), new GradientStop(hi, 0.5), new GradientStop(baseC, 1) }, Transform = move
            };
            var ad = new Border { Background = brush, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1), IsHitTestVisible = false };
            AdornerLayer.SetAdornedElement(ad, e);
            layer.Children.Add(ad); Skeletons[e] = ad;
            if (Decorative) Tween.Run(ad, "shimmer", -w, w, TimeSpan.FromSeconds(1.1), v => move.X = v, Ease.Linear, null, repeat: true, fps: 30);
        }
    }

    /// <summary>Port of src/QDM/Core/Ui.cs: direction, font, entrance / fade helpers and smooth progress bars.</summary>
    public static class Ui
    {
        /// <summary>Persian: right-to-left. English: left-to-right.</summary>
        public static FlowDirection Flow => Loc.IsFa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        /// <summary>Inter for Latin text and digits, Vazirmatn for Persian (per-glyph fallback), exactly as the Windows app.</summary>
        public static FontFamily AppFont { get; private set; } = MakeFont();
        public static readonly FontFamily VazirFont = new("avares://QDM/Assets/Fonts#Vazirmatn");
        public static readonly FontFamily InterFont = new("avares://QDM/Assets/Fonts#Inter");

        static FontFamily MakeFont() => Loc.IsFa
            ? new FontFamily("avares://QDM/Assets/Fonts#Inter, avares://QDM/Assets/Fonts#Vazirmatn")
            : new FontFamily("avares://QDM/Assets/Fonts#Inter, avares://QDM/Assets/Fonts#Vazirmatn");

        /// <summary>Publishes AppFont / VazirFont resources and keeps them in step with the language. Call once at startup.</summary>
        public static void Init()
        {
            ApplyFont();
            Loc.LanguageChanged -= OnLang;
            Loc.LanguageChanged += OnLang;
        }

        static void OnLang() => Dispatcher.UIThread.Post(() =>
        {
            ApplyFont();
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
                foreach (var w in d.Windows) ApplyFlow(w);
        });

        static void ApplyFont()
        {
            AppFont = MakeFont();
            if (Application.Current == null) return;
            Application.Current.Resources["AppFont"] = AppFont;
            Application.Current.Resources["VazirFont"] = VazirFont;
            Application.Current.Resources["InterFont"] = InterFont;
        }

        /// <summary>
        /// Persian mirrors the window's content only. A <see cref="QWindow"/> keeps its drawn caption (QWindow.Chrome = Standard)
        /// left-to-right, the way the native Windows title bar stays.
        /// </summary>
        public static void ApplyFlow(Window w)
        {
            if (w == null) return;
            if (w is QWindow q) { q.ApplyFlow(); return; }
            w.FlowDirection = Flow;
        }

        /// <summary>Fade + slight upward slide.</summary>
        public static void Entrance(Visual e, double offset = 8, int ms = 220)
        {
            if (!Motion.On || e == null) return;
            var tt = new TranslateTransform(0, offset);
            e.RenderTransform = tt;
            e.Opacity = 0;
            Tween.Run(e, "opacity", 0, 1, TimeSpan.FromMilliseconds(ms), v => e.Opacity = v, Ease.CubicOut, () => e.Opacity = 1);
            Tween.Run(e, "move", offset, 0, TimeSpan.FromMilliseconds(ms), v => tt.Y = v, Ease.CubicOut, () => { if (e.RenderTransform == tt) e.RenderTransform = null; });
        }

        /// <summary>Quick cross-fade used when switching pages (settings tabs, categories).</summary>
        public static void FadeIn(Visual e, int ms = 160)
        {
            if (e == null || !Motion.On) return;
            Tween.Run(e, "opacity", 0.25, 1, TimeSpan.FromMilliseconds(ms), v => e.Opacity = v, Ease.CubicOut, () => e.Opacity = 1);
        }

        /// <summary>Gentle hover zoom for cards.</summary>
        public static void Scale(Visual e, double to, int ms = 140)
        {
            if (e == null) return;
            var st = Motion.EnsureTransform<ScaleTransform>(e);
            if (!Motion.On) { Tween.Stop(e, "scale"); st.ScaleX = st.ScaleY = to; return; }
            Tween.Run(e, "scale", st.ScaleX, to, TimeSpan.FromMilliseconds(ms), v => { st.ScaleX = v; st.ScaleY = v; }, Ease.CubicOut);
        }

        /// <summary>Fade an element in or out and collapse it (IsVisible = false) at the end.</summary>
        public static void Show(Visual e, bool visible, int ms = 160)
        {
            if (e == null) return;
            if (!Motion.On) { Tween.Stop(e, "opacity"); e.Opacity = 1; e.IsVisible = visible; return; }
            if (visible)
            {
                if (e.IsVisible && e.Opacity >= 1) return;
                e.IsVisible = true;
                Tween.Run(e, "opacity", e.Opacity >= 1 ? 0 : e.Opacity, 1, TimeSpan.FromMilliseconds(ms), v => e.Opacity = v, Ease.CubicOut);
            }
            else
            {
                if (!e.IsVisible) return;
                Tween.Run(e, "opacity", e.Opacity, 0, TimeSpan.FromMilliseconds(ms), v => e.Opacity = v, Ease.CubicOut, () => { e.IsVisible = false; e.Opacity = 1; });
            }
        }

        // ------------------------------------------------------------------ smooth progress
        /// <summary>Bind progress to this instead of Value: the bar glides to the new value instead of jumping (480 ms).</summary>
        public static readonly AttachedProperty<double> SmoothValueProperty =
            AvaloniaProperty.RegisterAttached<RangeBase, double>("SmoothValue", typeof(Ui));
        public static double GetSmoothValue(RangeBase o) => o.GetValue(SmoothValueProperty);
        public static void SetSmoothValue(RangeBase o, double v) => o.SetValue(SmoothValueProperty, v);

        static Ui()
        {
            SmoothValueProperty.Changed.AddClassHandler<RangeBase>((rb, e) => OnSmoothValue(rb, e.GetNewValue<double>()));
        }

        static void OnSmoothValue(RangeBase rb, double to)
        {
            double from = rb.Value;
            // big jumps (new item in a recycled row, reset) or animations off: no tween. The final stretch to 100% always glides.
            if (!Motion.On || (Math.Abs(to - from) > 25 && to < 100) || !rb.IsEffectivelyVisible)
            {
                Tween.Stop(rb, "value"); rb.Value = to; return;
            }
            Tween.Run(rb, "value", from, to, TimeSpan.FromMilliseconds(480), v => rb.Value = v, Ease.CubicOut);
        }

        // ------------------------------------------------------------------ menu gesture text
        /// <summary>The WPF MenuItem.InputGestureText ("Ctrl+N"), shown at the right of a menu item by the QDM MenuItem template.</summary>
        public static readonly AttachedProperty<string> GestureTextProperty =
            AvaloniaProperty.RegisterAttached<MenuItem, string>("GestureText", typeof(Ui));
        public static string GetGestureText(MenuItem o) => o.GetValue(GestureTextProperty);
        public static void SetGestureText(MenuItem o, string v) => o.SetValue(GestureTextProperty, v);

        /// <summary>The hint text of a TextBox in the WPF app was its Tag; in Avalonia use TextBox.PlaceholderText (the QDM template draws it the same way).</summary>
        public static TextBlock L(string key, string cls = "Label") => new() { Text = Loc.T(key), Classes = { cls } };
    }
}
