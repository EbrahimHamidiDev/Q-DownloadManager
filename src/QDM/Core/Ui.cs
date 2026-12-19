using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QDM.Core
{
    /// <summary>
    /// Global UI plumbing: one font for every element (menus, popups, tooltips and dialogs included),
    /// lightweight entrance animations and smooth progress bars.
    /// </summary>
    /// <summary>Implemented by the main window so it gets the full entrance instead of the dialog zoom.</summary>
    public interface MainWindowMarker { }

    public static class Ui
    {
        /// <summary>Persian: right-to-left. English: left-to-right.</summary>
        public static FlowDirection Flow => Loc.IsFa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        /// <summary>Inter for Latin text and digits, Vazirmatn for Persian (WPF falls back per glyph), Segoe UI last.</summary>
        public static readonly FontFamily AppFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Inter, ./Assets/Fonts/#Vazirmatn, Segoe UI");

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object> Shown = new();
        static readonly IEasingFunction Ease = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
        static IEasingFunction Freeze(CubicEase e) { e.Freeze(); return e; }

        public static void Init()
        {
            // Default font for every text element in the process. Popups (ContextMenu, ToolTip, ComboBox drop-down)
            // live in their own visual tree and do not inherit from the window, so they need it as well.
            void Over(DependencyProperty p, Type t, bool inherits)
            {
                // let WPF register the control's own metadata first; overriding before its static
                // constructor runs makes that constructor throw (TextBox did exactly that)
                try { System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle); } catch { }
                try { p.OverrideMetadata(t, new FrameworkPropertyMetadata(AppFont, inherits ? FrameworkPropertyMetadataOptions.Inherits : FrameworkPropertyMetadataOptions.None)); }
                catch { /* metadata already set for this type */ }
            }
            Over(TextElement.FontFamilyProperty, typeof(TextElement), true);
            Over(TextBlock.FontFamilyProperty, typeof(TextBlock), true);
            Over(Control.FontFamilyProperty, typeof(Window), true);
            Over(Control.FontFamilyProperty, typeof(ContextMenu), true);
            Over(Control.FontFamilyProperty, typeof(ToolTip), true);
            Over(Control.FontFamilyProperty, typeof(Menu), true);
            Over(Control.FontFamilyProperty, typeof(MenuItem), true);
            Over(Control.FontFamilyProperty, typeof(TextBox), true);
            Over(Control.FontFamilyProperty, typeof(PasswordBox), true);
            Over(Control.FontFamilyProperty, typeof(ComboBox), true);

            Application.Current.Resources["AppFont"] = AppFont;

            // Every window's content fades and rises in on first show.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, args) =>
            {
                if (s is Window fw) ApplyFlow(fw);
                if (s is Window w && w is not Views.ToastWindow && w.Content is UIElement c && !Shown.TryGetValue(w, out object seen))
                {
                    Shown.Add(w, null);
                    // dialogs (owned / fixed size) zoom in very slightly; big windows fade and rise
                    if (w is not MainWindowMarker && (w.Owner != null || w.ResizeMode == ResizeMode.NoResize)) Motion.ZoomIn(c);
                    else Entrance(c);
                }
            }));
            Motion.Init();
        }

        /// <summary>
        /// Persian mirrors the window's content only. The window itself stays left-to-right so the native title bar
        /// keeps the Windows layout: app icon and title on the left, minimise / maximise / close on the right.
        /// (Setting RightToLeft on the Window would make Windows mirror the caption buttons too.)
        /// </summary>
        public static void ApplyFlow(Window w)
        {
            if (w == null) return;
            w.FlowDirection = FlowDirection.LeftToRight;
            if (w.Content is FrameworkElement fe) fe.FlowDirection = Ui.Flow;
        }

        /// <summary>Fade + slight upward slide (GPU-friendly: opacity and render transform only).</summary>
        public static void Entrance(UIElement e, double offset = 8, int ms = 220)
        {
            if (!Motion.On) return;
            var tt = new TranslateTransform(0, offset);
            e.RenderTransform = tt;
            e.Opacity = 0;
            var d = new Duration(TimeSpan.FromMilliseconds(ms));
            var fade = new DoubleAnimation(0, 1, d) { EasingFunction = Ease };
            var move = new DoubleAnimation(offset, 0, d) { EasingFunction = Ease };
            fade.Completed += (_, _) => { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; };
            move.Completed += (_, _) => { tt.BeginAnimation(TranslateTransform.YProperty, null); e.RenderTransform = Transform.Identity; };
            e.BeginAnimation(UIElement.OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, move);
        }

        /// <summary>Quick cross-fade used when switching pages (settings tabs, categories).</summary>
        public static void FadeIn(UIElement e, int ms = 160)
        {
            if (e == null || !Motion.On) return;
            var a = new DoubleAnimation(0.25, 1, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = Ease };
            a.Completed += (_, _) => { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; };
            e.BeginAnimation(UIElement.OpacityProperty, a);
        }

        /// <summary>Gentle hover zoom for cards (expects a ScaleTransform as RenderTransform).</summary>
        public static void Scale(UIElement e, double to, int ms = 140)
        {
            if (e.RenderTransform is not ScaleTransform st || st.IsFrozen) { st = new ScaleTransform(1, 1); e.RenderTransform = st; }
            if (!Motion.On) { st.ScaleX = st.ScaleY = to; return; }
            var a = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = Ease };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// <summary>Fade an element in or out and collapse it at the end.</summary>
        public static void Show(UIElement e, bool visible, int ms = 160)
        {
            if (e == null) return;
            if (!Motion.On) { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; return; }
            if (visible)
            {
                if (e.Visibility == Visibility.Visible && e.Opacity >= 1) return;
                e.Visibility = Visibility.Visible;
                var a = new DoubleAnimation(e.Opacity >= 1 ? 0 : e.Opacity, 1, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = Ease };
                e.BeginAnimation(UIElement.OpacityProperty, a);
            }
            else
            {
                if (e.Visibility != Visibility.Visible) return;
                var a = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = Ease };
                a.Completed += (_, _) => { if (e.Opacity <= 0.01) { e.Visibility = Visibility.Collapsed; e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; } };
                e.BeginAnimation(UIElement.OpacityProperty, a);
            }
        }

        // ------------------------------------------------------------------ smooth progress
        /// <summary>Bind progress to this instead of Value: the bar glides to the new value instead of jumping.</summary>
        public static readonly DependencyProperty SmoothValueProperty = DependencyProperty.RegisterAttached(
            "SmoothValue", typeof(double), typeof(Ui), new PropertyMetadata(0.0, OnSmoothValue));
        public static double GetSmoothValue(DependencyObject o) => (double)o.GetValue(SmoothValueProperty);
        public static void SetSmoothValue(DependencyObject o, double v) => o.SetValue(SmoothValueProperty, v);

        static void OnSmoothValue(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not RangeBase rb) return;
            double to = (double)e.NewValue, from = rb.Value;
            // big jumps (new item in a recycled row, reset) or animations off: no tween
            // 25: the final stretch to 100% always glides, even after a long gap
            if (!Motion.On || (Math.Abs(to - from) > 25 && to < 100) || !rb.IsVisible)
            {
                rb.BeginAnimation(RangeBase.ValueProperty, null);
                rb.Value = to;
                return;
            }
            rb.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(480))) { EasingFunction = Ease }, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
