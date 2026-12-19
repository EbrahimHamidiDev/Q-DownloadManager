using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using QDM.Core;

namespace QDM.Desktop.Infra
{
    /// <summary>One QDM colour theme. Same fields, keys and colours as the Windows app (src/QDM/Core/ThemeManager.cs).</summary>
    public class ThemeDef
    {
        public string Key, NameEn, NameFa;
        public bool Dark;
        public string Bg, Sidebar, Surface, Surface2, Border, Text, TextDim, Accent, Accent2, Hover, Success, Warning, Error;
        public string DisplayName => Loc.IsFa ? NameFa : NameEn;
    }

    /// <summary>
    /// Port of the WPF ThemeManager. <see cref="Apply"/> writes the same resource keys into Application.Current.Resources,
    /// so every {DynamicResource BgBrush} etc. follows the theme live.
    /// </summary>
    public static class ThemeManager
    {
        public static readonly List<ThemeDef> Themes = new()
        {
            new() { Key="Classic", NameEn="Classic", NameFa="کلاسیک", Dark=false, Bg="#FFFFFF", Sidebar="#F7F8FA", Surface="#FFFFFF", Surface2="#F1F3F6", Border="#DADDE3", Text="#1F2430", TextDim="#6B7280", Accent="#2563EB", Accent2="#3B82F6", Hover="#EEF4FF", Success="#16A34A", Warning="#D97706", Error="#DC2626" },
            new() { Key="Midnight", NameEn="Midnight", NameFa="نیمه‌شب", Dark=true, Bg="#0F1220", Sidebar="#0B0E19", Surface="#171B2E", Surface2="#20263D", Border="#2A3150", Text="#E8EBF7", TextDim="#8D94B3", Accent="#6C7BFF", Accent2="#A35CFF", Hover="#232A45", Success="#2BD99F", Warning="#FFB547", Error="#FF5C7A" },
            new() { Key="Dark", NameEn="Graphite", NameFa="گرافیتی", Dark=true, Bg="#161616", Sidebar="#111111", Surface="#1E1E1E", Surface2="#272727", Border="#333333", Text="#F0F0F0", TextDim="#9A9A9A", Accent="#3B9EFF", Accent2="#00D4FF", Hover="#2C2C2C", Success="#3DDC84", Warning="#FFC14D", Error="#FF5F56" },
            new() { Key="Light", NameEn="Clean Light", NameFa="روشن آبی", Dark=false, Bg="#F4F6FB", Sidebar="#EAEEF7", Surface="#FFFFFF", Surface2="#F0F3FA", Border="#DCE1EE", Text="#1B2133", TextDim="#6A7390", Accent="#3F6BFF", Accent2="#7B4DFF", Hover="#E7ECFA", Success="#16A974", Warning="#E39A1C", Error="#E5484D" },
            new() { Key="Dracula", NameEn="Dracula", NameFa="دراکولا", Dark=true, Bg="#21222C", Sidebar="#191A21", Surface="#282A36", Surface2="#343746", Border="#44475A", Text="#F8F8F2", TextDim="#A2A6C2", Accent="#BD93F9", Accent2="#FF79C6", Hover="#3A3D4F", Success="#50FA7B", Warning="#F1FA8C", Error="#FF5555" },
            new() { Key="Nord", NameEn="Nord", NameFa="نورد", Dark=true, Bg="#242933", Sidebar="#1F232B", Surface="#2E3440", Surface2="#3B4252", Border="#434C5E", Text="#ECEFF4", TextDim="#A3ADC2", Accent="#88C0D0", Accent2="#81A1C1", Hover="#3B4252", Success="#A3BE8C", Warning="#EBCB8B", Error="#BF616A" },
            new() { Key="Forest", NameEn="Forest", NameFa="جنگلی", Dark=true, Bg="#0F1A15", Sidebar="#0B140F", Surface="#15241D", Surface2="#1C2F26", Border="#26402F", Text="#E3F2EA", TextDim="#8DB09F", Accent="#2ECC71", Accent2="#1ABC9C", Hover="#1F3529", Success="#4ADE80", Warning="#FBBF24", Error="#F87171" },
            new() { Key="Sunset", NameEn="Sunset", NameFa="غروب", Dark=true, Bg="#1C1216", Sidebar="#160E11", Surface="#26181E", Surface2="#321F27", Border="#472A36", Text="#FBEAEF", TextDim="#C29AA9", Accent="#FF7A59", Accent2="#FF3D8B", Hover="#3A2430", Success="#3DD68C", Warning="#FFC857", Error="#FF4D6D" },
            new() { Key="Ocean", NameEn="Ocean", NameFa="اقیانوسی", Dark=true, Bg="#0A1724", Sidebar="#07111B", Surface="#0F2133", Surface2="#152C42", Border="#1E3A55", Text="#E2F1FF", TextDim="#86A6C4", Accent="#00B4D8", Accent2="#0077B6", Hover="#18324B", Success="#2DD4BF", Warning="#FCD34D", Error="#FB7185" },
            new() { Key="Rose", NameEn="Rose", NameFa="رز", Dark=false, Bg="#FFF5F7", Sidebar="#FCE8EE", Surface="#FFFFFF", Surface2="#FDEEF2", Border="#F5D3DD", Text="#3A1F29", TextDim="#94606F", Accent="#E8457A", Accent2="#B23CFF", Hover="#FBE1E9", Success="#16A34A", Warning="#D97706", Error="#DC2626" },
            new() { Key="Coffee", NameEn="Coffee", NameFa="قهوه‌ای", Dark=true, Bg="#1B1512", Sidebar="#15100D", Surface="#241C18", Surface2="#30251F", Border="#43342B", Text="#F3E9E1", TextDim="#B59F8F", Accent="#D4A373", Accent2="#E76F51", Hover="#382B24", Success="#90BE6D", Warning="#F9C74F", Error="#F94144" },
            new() { Key="Solarized", NameEn="Solarized", NameFa="سولارایز", Dark=true, Bg="#00212B", Sidebar="#001B23", Surface="#002B36", Surface2="#073642", Border="#0E4452", Text="#EEE8D5", TextDim="#93A1A1", Accent="#B58900", Accent2="#CB4B16", Hover="#0A3D4A", Success="#859900", Warning="#B58900", Error="#DC322F" },
            new() { Key="Purple", NameEn="Royal Purple", NameFa="بنفش سلطنتی", Dark=true, Bg="#140E24", Sidebar="#0F0A1C", Surface="#1C1430", Surface2="#271C40", Border="#36275A", Text="#EFE8FF", TextDim="#A797CC", Accent="#9D4EDD", Accent2="#FF6AD5", Hover="#2C2048", Success="#57CC99", Warning="#FFD166", Error="#EF476F" },
            new() { Key="Mint", NameEn="Mint", NameFa="نعنایی", Dark=false, Bg="#F2FBF8", Sidebar="#E3F5EE", Surface="#FFFFFF", Surface2="#EAF7F2", Border="#CDEBDF", Text="#14302A", TextDim="#5E8379", Accent="#10B981", Accent2="#06B6D4", Hover="#DDF3EA", Success="#059669", Warning="#D97706", Error="#DC2626" },
            new() { Key="Cyber", NameEn="Cyberpunk", NameFa="سایبرپانک", Dark=true, Bg="#0B0B12", Sidebar="#07070C", Surface="#13131E", Surface2="#1B1B2B", Border="#2A2A44", Text="#F5F5FF", TextDim="#9B9BC0", Accent="#F7E400", Accent2="#00F0FF", Hover="#20203A", Success="#00FF9C", Warning="#FF9E00", Error="#FF2A6D" },
        };

        /// <summary>The theme in use (null until the first <see cref="Apply"/>).</summary>
        public static ThemeDef Current { get; private set; }
        /// <summary>The accent actually in use (the override when one is set).</summary>
        public static string CurrentAccent { get; private set; }
        /// <summary>Raised after the resources were replaced.</summary>
        public static event Action ThemeChanged;

        public static ThemeDef Find(string key) => Themes.Find(x => x.Key == key) ?? Themes[0];

        static Color C(string hex) => Color.Parse(hex);
        static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

        /// <summary>Applies a theme (unknown key = Classic, like Windows) and an optional accent colour (#RRGGBB).</summary>
        public static void Apply(string key, string accentOverride = null)
        {
            var t = Find(key);
            Current = t;
            var app = Application.Current;
            if (app == null) return;
            var r = app.Resources;
            var accent = string.IsNullOrWhiteSpace(accentOverride) ? t.Accent : accentOverride;
            Color ac;
            try { ac = C(accent); } catch { accent = t.Accent; ac = C(accent); }
            CurrentAccent = accent;
            void B(string k, string hex) => r[k] = new ImmutableSolidColorBrush(C(hex));
            B("BgBrush", t.Bg); B("SidebarBrush", t.Sidebar); B("SurfaceBrush", t.Surface); B("Surface2Brush", t.Surface2);
            B("BorderBrush", t.Border); B("TextBrush", t.Text); B("TextDimBrush", t.TextDim); B("AccentBrush", accent);
            B("Accent2Brush", t.Accent2); B("HoverBrush", t.Hover); B("SuccessBrush", t.Success); B("WarningBrush", t.Warning); B("ErrorBrush", t.Error);
            var a2 = C(t.Accent2);
            r["AccentFaintBrush"] = new ImmutableSolidColorBrush(Color.FromArgb(0x18, ac.R, ac.G, ac.B));
            // selection: light themes get a clean pale tint, dark themes a deeper one (same as Windows)
            r["AccentSoftBrush"] = new ImmutableSolidColorBrush(Color.FromArgb((byte)(t.Dark ? 0x40 : 0x24), ac.R, ac.G, ac.B));
            r["AccentGradient"] = Gradient(ac, a2, new RelativePoint(0, 0, RelativeUnit.Relative), new RelativePoint(1, 1, RelativeUnit.Relative));
            r["AccentGradientH"] = Gradient(ac, a2, new RelativePoint(0, 0.5, RelativeUnit.Relative), new RelativePoint(1, 0.5, RelativeUnit.Relative));
            r["AccentTextBrush"] = new ImmutableSolidColorBrush(Luma(ac) > 0.6 ? Colors.Black : Colors.White);
            r["ShadowColor"] = t.Dark ? Colors.Black : Color.FromArgb(0x55, 0x40, 0x50, 0x80);
            r["IsDarkTheme"] = t.Dark;
            r["InkBrush"] = new ImmutableSolidColorBrush(C(t.Dark ? t.Text : t.TextDim));
            // Avalonia extras: the accent as a Color and the shadows of cards / menus in the theme's shadow colour
            r["AccentColor"] = ac;
            var sh = t.Dark ? Colors.Black : Color.FromArgb(0x55, 0x40, 0x50, 0x80);
            r["CardShadow"] = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 24, Color = Color.FromArgb((byte)(0.25 * sh.A), sh.R, sh.G, sh.B) });
            r["MenuShadow"] = new BoxShadows(new BoxShadow { OffsetY = 3, Blur = 14, Color = Color.FromArgb((byte)(0.22 * sh.A), sh.R, sh.G, sh.B) });
            r["GlowShadow"] = new BoxShadows(new BoxShadow { Blur = 18, Color = Color.FromArgb(140, ac.R, ac.G, ac.B) });

            // Fluent keys, so controls QDM does not restyle (NumericUpDown, pickers…) follow the theme too
            r["SystemAccentColor"] = ac;
            r["SystemAccentColorLight1"] = ac; r["SystemAccentColorLight2"] = ac; r["SystemAccentColorLight3"] = ac;
            r["SystemAccentColorDark1"] = ac; r["SystemAccentColorDark2"] = ac; r["SystemAccentColorDark3"] = ac;

            app.RequestedThemeVariant = t.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
            ThemeChanged?.Invoke();
        }

        static IBrush Gradient(Color a, Color b, RelativePoint start, RelativePoint end) =>
            new ImmutableLinearGradientBrush(new[] { new ImmutableGradientStop(0, a), new ImmutableGradientStop(1, b) }, 1, null, null, GradientSpreadMethod.Pad, start, end);

        /// <summary>Applies the theme stored in settings (Theme + AccentOverride).</summary>
        public static void ApplyFromSettings() => Apply(CoreHost.Settings?.Theme ?? "Midnight", CoreHost.Settings?.AccentOverride);

        /// <summary>A theme brush by key (BgBrush, AccentBrush, …) from the application resources.</summary>
        public static IBrush Brush(string key)
        {
            if (Application.Current != null && Application.Current.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) && v is IBrush b) return b;
            return Brushes.Transparent;
        }

        public static Color ColorOf(string key)
        {
            if (Application.Current != null && Application.Current.TryGetResource(key, Application.Current.ActualThemeVariant, out var v))
            {
                if (v is Color c) return c;
                if (v is ISolidColorBrush s) return s.Color;
            }
            return Colors.Transparent;
        }

        public static bool IsDark => Current?.Dark ?? true;
    }
}
