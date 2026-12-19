using Avalonia.Media;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop
{
    /// <summary>
    /// Compatibility facade over <see cref="ThemeManager"/> and <see cref="Ui"/> for the first Linux / macOS screens.
    /// Every colour comes from the current theme. New code: use {DynamicResource AccentBrush} etc. or ThemeManager.Brush("AccentBrush").
    /// </summary>
    static class QTheme
    {
        public static bool Dark => ThemeManager.IsDark;
        public static IBrush Accent => ThemeManager.Brush("AccentBrush");
        public static IBrush Success => ThemeManager.Brush("SuccessBrush");
        public static IBrush Warning => ThemeManager.Brush("WarningBrush");
        public static IBrush Error => ThemeManager.Brush("ErrorBrush");
        public static IBrush Dim => ThemeManager.Brush("TextDimBrush");
        public static IBrush Surface => ThemeManager.Brush("SurfaceBrush");
        public static IBrush Bg => ThemeManager.Brush("BgBrush");
        public static IBrush Border => ThemeManager.Brush("BorderBrush");

        public static FontFamily Font => Ui.AppFont;
        public static FlowDirection Flow => Ui.Flow;

        /// <summary>Applies the theme and accent stored in settings.</summary>
        public static void Apply() => ThemeManager.ApplyFromSettings();

        public static IBrush ForStatus(DownloadStatus s) => s switch
        {
            DownloadStatus.Completed => Success,
            DownloadStatus.Error => Error,
            DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Retrying => Warning,
            _ => Accent
        };

        /// <summary>Category colours, same as the Windows FileColors (one hue per category).</summary>
        static readonly System.Collections.Generic.Dictionary<string, IBrush> Cat = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ["Video"] = B("#7B4DFF"), ["Music"] = B("#1E9BF0"), ["Documents"] = B("#E5484D"), ["Compressed"] = B("#E7A21B"),
            ["Programs"] = B("#16A974"), ["Images"] = B("#E8457A"), ["General"] = B("#6A7390"), ["All"] = B("#E7A21B"),
            ["Unfinished"] = B("#1E9BF0"), ["Finished"] = B("#16A974"), ["Queue"] = B("#7B4DFF"), ["Grabber"] = B("#00A3B4"), ["Active"] = B("#16A974")
        };
        static IBrush B(string hex) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex));
        public static IBrush ForCategory(string key) => key != null && Cat.TryGetValue(key, out var b) ? b : Cat["General"];
    }
}
