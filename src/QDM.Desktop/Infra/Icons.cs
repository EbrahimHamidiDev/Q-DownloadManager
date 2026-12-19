using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace QDM.Desktop.Infra
{
    /// <summary>Monochrome line icons (24x24 grid, 1.8 stroke). Copied 1:1 from the Windows app (src/QDM/Core/Icons.cs).
    /// Mode 0 = stroke, 1 = faint fill + stroke, 2 = solid fill, 3 = accent line, 4 = accent solid, 5 = white knock-out line.</summary>
    public static class Icons
    {
        internal static readonly Dictionary<string, (int mode, string data)[]> Raw = new()
        {
            // category / file-type glyphs: each kind gets its own symbol instead of a plain folder
            ["cat_all"] = new[] { (1, "M3 13.5 L5.6 5.6 A2 2 0 0 1 7.5 4.25 H16.5 A2 2 0 0 1 18.4 5.6 L21 13.5 V18 A2.75 2.75 0 0 1 18.25 20.75 H5.75 A2.75 2.75 0 0 1 3 18 Z"), (0, "M3 13.5 H8 L9.5 16 H14.5 L16 13.5 H21"), (3, "M12 6.5 V12 M9.6 9.8 L12 12.2 L14.4 9.8") },
            ["cat_video"] = new[] { (1, "M6,4.5 H18 A3,3 0 0 1 21,7.5 V16.5 A3,3 0 0 1 18,19.5 H6 A3,3 0 0 1 3,16.5 V7.5 A3,3 0 0 1 6,4.5 Z"), (0, "M3 8.5 H21 M3 15.5 H21 M7.5 4.5 V8.5 M16.5 4.5 V8.5 M7.5 15.5 V19.5 M16.5 15.5 V19.5"), (4, "M10.5 10.3 L14 12 L10.5 13.7 Z") },
            ["cat_music"] = new[] { (0, "M9 17.5 V5.8 L19 3.8 V15.5"), (1, "M3.9999999999999996,17.5 A2.6,2.6 0 1 0 9.2,17.5 A2.6,2.6 0 1 0 3.9999999999999996,17.5 Z"), (1, "M14.000000000000002,15.5 A2.6,2.6 0 1 0 19.200000000000003,15.5 A2.6,2.6 0 1 0 14.000000000000002,15.5 Z"), (3, "M9 9 L19 7") },
            ["cat_doc"] = new[] { (1, "M7 2.75 H13.5 L19 8.25 V19 A2.25 2.25 0 0 1 16.75 21.25 H7 A2.25 2.25 0 0 1 4.75 19 V5 A2.25 2.25 0 0 1 7 2.75 Z"), (0, "M13.5 2.75 V7 A1.25 1.25 0 0 0 14.75 8.25 H19"), (3, "M8.5 12.5 H15 M8.5 16 H13") },
            ["cat_zip"] = new[] { (1, "M6.0,7.5 H18.0 A2.5,2.5 0 0 1 20.5,10.0 V18.0 A2.5,2.5 0 0 1 18.0,20.5 H6.0 A2.5,2.5 0 0 1 3.5,18.0 V10.0 A2.5,2.5 0 0 1 6.0,7.5 Z"), (0, "M2.75 4 H21.25 V7.5 H2.75 Z"), (3, "M10 11.5 H14") },
            ["cat_app"] = new[] { (1, "M5.5,3.5 H8.5 A2,2 0 0 1 10.5,5.5 V8.5 A2,2 0 0 1 8.5,10.5 H5.5 A2,2 0 0 1 3.5,8.5 V5.5 A2,2 0 0 1 5.5,3.5 Z"), (1, "M15.5,3.5 H18.5 A2,2 0 0 1 20.5,5.5 V8.5 A2,2 0 0 1 18.5,10.5 H15.5 A2,2 0 0 1 13.5,8.5 V5.5 A2,2 0 0 1 15.5,3.5 Z"), (1, "M5.5,13.5 H8.5 A2,2 0 0 1 10.5,15.5 V18.5 A2,2 0 0 1 8.5,20.5 H5.5 A2,2 0 0 1 3.5,18.5 V15.5 A2,2 0 0 1 5.5,13.5 Z"), (3, "M17 13.5 V20.5 M13.5 17 H20.5") },
            ["cat_img"] = new[] { (1, "M6,4 H18 A3,3 0 0 1 21,7 V17 A3,3 0 0 1 18,20 H6 A3,3 0 0 1 3,17 V7 A3,3 0 0 1 6,4 Z"), (0, "M3.5 16.5 L8.5 11.8 L12.5 15.3 L15.2 13 L20.5 17.5"), (4, "M13.7,8.7 A1.8,1.8 0 1 0 17.3,8.7 A1.8,1.8 0 1 0 13.7,8.7 Z") },
            ["cat_general"] = new[] { (1, "M7 2.75 H13.5 L19 8.25 V19 A2.25 2.25 0 0 1 16.75 21.25 H7 A2.25 2.25 0 0 1 4.75 19 V5 A2.25 2.25 0 0 1 7 2.75 Z"), (0, "M13.5 2.75 V7 A1.25 1.25 0 0 0 14.75 8.25 H19") },
            ["cat_unfinished"] = new[] { (0, "M12 3 A9 9 0 1 0 21 12"), (3, "M12 3 A9 9 0 0 1 21 12"), (0, "M12 7.5 V12 L15 13.8") },
            ["cat_done"] = new[] { (1, "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z"), (3, "M8.2 12.3 L10.9 15 L15.9 9.6") },
            ["cat_queue"] = new[] { (0, "M9 6 H20 M9 12 H20 M9 18 H20"), (4, "M3.1,6 A1.4,1.4 0 1 0 5.9,6 A1.4,1.4 0 1 0 3.1,6 Z"), (4, "M3.1,12 A1.4,1.4 0 1 0 5.9,12 A1.4,1.4 0 1 0 3.1,12 Z"), (4, "M3.1,18 A1.4,1.4 0 1 0 5.9,18 A1.4,1.4 0 1 0 3.1,18 Z") },
            ["cat_queue_run"] = new[] { (0, "M9 6 H20 M9 12 H14 M9 18 H20"), (4, "M16 9.2 L21 12 L16 14.8 Z"), (4, "M3.1,6 A1.4,1.4 0 1 0 5.9,6 A1.4,1.4 0 1 0 3.1,6 Z"), (4, "M3.1,12 A1.4,1.4 0 1 0 5.9,12 A1.4,1.4 0 1 0 3.1,12 Z"), (4, "M3.1,18 A1.4,1.4 0 1 0 5.9,18 A1.4,1.4 0 1 0 3.1,18 Z") },
            ["add"] = new[] { (1, "M8.5,3 H15.5 A5.5,5.5 0 0 1 21,8.5 V15.5 A5.5,5.5 0 0 1 15.5,21 H8.5 A5.5,5.5 0 0 1 3,15.5 V8.5 A5.5,5.5 0 0 1 8.5,3 Z"), (3, "M12 8 V16 M8 12 H16") },
            ["torrent"] = new[] { (1, "M5 3 H9.5 V12 A2.5 2.5 0 0 0 14.5 12 V3 H19 V12 A7 7 0 0 1 5 12 Z"), (3, "M5 7 H9.5 M14.5 7 H19") },
            ["resume"] = new[] { (1, "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z"), (4, "M10.2 8.4 L15.8 12 L10.2 15.6 Z") },
            ["stop"] = new[] { (1, "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z"), (3, "M10 9 V15 M14 9 V15") },
            ["stopall"] = new[] { (1, "M8.3 3 H15.7 L21 8.3 V15.7 L15.7 21 H8.3 L3 15.7 V8.3 Z"), (4, "M10.5,9 H13.5 A1.5,1.5 0 0 1 15,10.5 V13.5 A1.5,1.5 0 0 1 13.5,15 H10.5 A1.5,1.5 0 0 1 9,13.5 V10.5 A1.5,1.5 0 0 1 10.5,9 Z") },
            ["delete"] = new[] { (1, "M6 7.5 H18 L17.1 19.2 A2 2 0 0 1 15.1 21 H8.9 A2 2 0 0 1 6.9 19.2 Z"), (0, "M3.8 7.5 H20.2 M9.5 7.5 V4.8 A1 1 0 0 1 10.5 3.8 H13.5 A1 1 0 0 1 14.5 4.8 V7.5"), (3, "M10 11.5 V17 M14 11.5 V17") },
            ["delcomp"] = new[] { (1, "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z"), (3, "M8.2 12.3 L10.9 15 L15.9 9.6") },
            ["options"] = new[] { (1, "M10.3 2.9 H13.7 L14.2 5.2 A7.3 7.3 0 0 1 16.1 6.3 L18.3 5.5 L20 8.4 L18.3 10 A7.3 7.3 0 0 1 18.3 14 L20 15.6 L18.3 18.5 L16.1 17.7 A7.3 7.3 0 0 1 14.2 18.8 L13.7 21.1 H10.3 L9.8 18.8 A7.3 7.3 0 0 1 7.9 17.7 L5.7 18.5 L4 15.6 L5.7 14 A7.3 7.3 0 0 1 5.7 10 L4 8.4 L5.7 5.5 L7.9 6.3 A7.3 7.3 0 0 1 9.8 5.2 Z"), (3, "M9.2,12 A2.8,2.8 0 1 0 14.8,12 A2.8,2.8 0 1 0 9.2,12 Z") },
            ["scheduler"] = new[] { (1, "M4,13 A8,8 0 1 0 20,13 A8,8 0 1 0 4,13 Z"), (0, "M4.5 4.8 L6.6 2.9 M19.5 4.8 L17.4 2.9"), (3, "M12 9 V13 L14.8 14.8") },
            ["startq"] = new[] { (1, "M6,4 H14 A3,3 0 0 1 17,7 V17 A3,3 0 0 1 14,20 H6 A3,3 0 0 1 3,17 V7 A3,3 0 0 1 6,4 Z"), (0, "M6.5 8.5 H13.5 M6.5 12 H11"), (4, "M15 12.5 L21.5 16.75 L15 21 Z") },
            ["stopq"] = new[] { (1, "M6,4 H14 A3,3 0 0 1 17,7 V17 A3,3 0 0 1 14,20 H6 A3,3 0 0 1 3,17 V7 A3,3 0 0 1 6,4 Z"), (0, "M6.5 8.5 H13.5 M6.5 12 H11"), (4, "M16.4,14.5 H19.6 A1.4,1.4 0 0 1 21,15.9 V19.1 A1.4,1.4 0 0 1 19.6,20.5 H16.4 A1.4,1.4 0 0 1 15,19.1 V15.9 A1.4,1.4 0 0 1 16.4,14.5 Z") },
            ["grabber"] = new[] { (1, "M3,11 A8,8 0 1 0 19,11 A8,8 0 1 0 3,11 Z"), (0, "M3 11 H19 M11 3 C8.6 5.4 8.6 16.6 11 19 M11 3 C13.4 5.4 13.4 16.6 11 19"), (4, "M13.4,18 A4.6,4.6 0 1 0 22.6,18 A4.6,4.6 0 1 0 13.4,18 Z"), (5, "M18 15.6 V20.2 M15.9 18.2 L18 20.3 L20.1 18.2") },
            ["video"] = new[] { (1, "M5.5,5.5 H13.0 A3,3 0 0 1 16.0,8.5 V15.5 A3,3 0 0 1 13.0,18.5 H5.5 A3,3 0 0 1 2.5,15.5 V8.5 A3,3 0 0 1 5.5,5.5 Z"), (0, "M16 10 L21.5 7 V17 L16 14"), (4, "M7.5 9.5 L12 12 L7.5 14.5 Z") },
            ["more"] = new[] { (0, "M5 12 H5.01 M12 12 H12.01 M19 12 H19.01") },
            ["file_video"] = new[] { (1, "M6.5,3.0 H17.5 A2.5,2.5 0 0 1 20.0,5.5 V18.5 A2.5,2.5 0 0 1 17.5,21.0 H6.5 A2.5,2.5 0 0 1 4.0,18.5 V5.5 A2.5,2.5 0 0 1 6.5,3.0 Z"), (2, "M10 9v6l5-3z") },
            ["file_music"] = new[] { (1, "M6.5,3.0 H17.5 A2.5,2.5 0 0 1 20.0,5.5 V18.5 A2.5,2.5 0 0 1 17.5,21.0 H6.5 A2.5,2.5 0 0 1 4.0,18.5 V5.5 A2.5,2.5 0 0 1 6.5,3.0 Z"), (0, "M10.5 16V8.5l5-1.5V14.5"), (2, "M7.4,16.0 A1.6,1.6 0 1 0 10.6,16.0 A1.6,1.6 0 1 0 7.4,16.0 Z"), (2, "M12.4,14.5 A1.6,1.6 0 1 0 15.6,14.5 A1.6,1.6 0 1 0 12.4,14.5 Z") },
            ["file_doc"] = new[] { (1, "M6 3h8l4 4v14H6z"), (0, "M14 3v4h4M9 12h6M9 15h6M9 18h4") },
            ["file_zip"] = new[] { (1, "M6.5,3.0 H17.5 A2.5,2.5 0 0 1 20.0,5.5 V18.5 A2.5,2.5 0 0 1 17.5,21.0 H6.5 A2.5,2.5 0 0 1 4.0,18.5 V5.5 A2.5,2.5 0 0 1 6.5,3.0 Z"), (0, "M12 3v2M12 7v2M12 11v2"), (2, "M11.5,13.0 H12.5 A1.0,1.0 0 0 1 13.5,14.0 V16.0 A1.0,1.0 0 0 1 12.5,17.0 H11.5 A1.0,1.0 0 0 1 10.5,16.0 V14.0 A1.0,1.0 0 0 1 11.5,13.0 Z") },
            ["file_app"] = new[] { (1, "M5.5,4.0 H18.5 A2.5,2.5 0 0 1 21.0,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20.0 H5.5 A2.5,2.5 0 0 1 3.0,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4.0 Z"), (0, "M3 8.5h18"), (2, "M9 12h6v5H9z") },
            ["file_img"] = new[] { (1, "M5.5,4.0 H18.5 A2.5,2.5 0 0 1 21.0,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20.0 H5.5 A2.5,2.5 0 0 1 3.0,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4.0 Z"), (0, "M7.3,9.5 A1.7,1.7 0 1 0 10.7,9.5 A1.7,1.7 0 1 0 7.3,9.5 Z"), (0, "m4 18 5-5 4 4 3-3 4 4") },
            ["folder"] = new[] { (1, "M3 6.5A1.5 1.5 0 0 1 4.5 5h4l2 2h9A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z") },
            ["file_gen"] = new[] { (1, "M6 3h8l4 4v14H6z"), (0, "M14 3v4h4") },
            ["chev_down"] = new[] { (0, "M7 10l5 5 5-5") },
            ["chev_right"] = new[] { (0, "M10 7l5 5-5 5") },
            ["search"] = new[] { (0, "M4.5,11.0 A6.5,6.5 0 1 0 17.5,11.0 A6.5,6.5 0 1 0 4.5,11.0 Z"), (0, "M16 16l4.5 4.5") },
            ["close"] = new[] { (0, "M7 7l10 10M17 7 7 17") },
            ["speed"] = new[] { (0, "M4 16a8 8 0 1 1 16 0"), (0, "M12 16l4-5") },
            ["show"] = new[] { (1, "M5.5,4.0 H18.5 A2.5,2.5 0 0 1 21.0,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20.0 H5.5 A2.5,2.5 0 0 1 3.0,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4.0 Z"), (0, "M3 9h18") },
            ["exit"] = new[] { (0, "M14 4h4a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-4M10 8l-4 4 4 4M6 12h10") },
            ["folder_open"] = new[] { (1, "M3 6.5A1.5 1.5 0 0 1 4.5 5h4l2 2h9A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z") },
            ["plus"] = new[] { (0, "M12 5 V19 M5 12 H19") },
            ["pencil"] = new[] { (0, "M4 20 H8 L19 9 L15 5 L4 16 Z M13.5 6.5 L17.5 10.5") },
            ["trash"] = new[] { (0, "M4 7 H20 M9 7 V4 H15 V7 M6 7 L7 20 H17 L18 7 M10 11 V17 M14 11 V17") },
            ["grip"] = new[] { (2, "M7.7,6 A1.3,1.3 0 1 0 10.3,6 A1.3,1.3 0 1 0 7.7,6 Z"), (2, "M13.7,6 A1.3,1.3 0 1 0 16.3,6 A1.3,1.3 0 1 0 13.7,6 Z"), (2, "M7.7,12 A1.3,1.3 0 1 0 10.3,12 A1.3,1.3 0 1 0 7.7,12 Z"), (2, "M13.7,12 A1.3,1.3 0 1 0 16.3,12 A1.3,1.3 0 1 0 13.7,12 Z"), (2, "M7.7,18 A1.3,1.3 0 1 0 10.3,18 A1.3,1.3 0 1 0 7.7,18 Z"), (2, "M13.7,18 A1.3,1.3 0 1 0 16.3,18 A1.3,1.3 0 1 0 13.7,18 Z") },
            ["download"] = new[] { (0, "M12 4 V15 M7.5 10.5 L12 15 L16.5 10.5 M5 19.5 H19") },
            ["link"] = new[] { (0, "M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1") },
        };

        /// <summary>Each action and category has its own colour; the glyph and its soft tile use it.</summary>
        static readonly Dictionary<string, Color> TileColors = new()
        {
            ["add"] = C("#2F80ED"), ["torrent"] = C("#E11D48"), ["resume"] = C("#16A34A"), ["stop"] = C("#E8A317"), ["stopall"] = C("#E5484D"), ["delete"] = C("#E5484D"),
            ["delcomp"] = C("#0EA5A4"), ["options"] = C("#64748B"), ["scheduler"] = C("#8B5CF6"), ["startq"] = C("#0EA5E9"), ["stopq"] = C("#F97316"),
            ["grabber"] = C("#6366F1"), ["video"] = C("#EC4899"), ["more"] = C("#64748B"),
            ["cat_all"] = C("#2F80ED"), ["cat_zip"] = C("#D97706"), ["cat_doc"] = C("#2563EB"), ["cat_music"] = C("#DB2777"), ["cat_app"] = C("#0EA5A4"),
            ["cat_video"] = C("#7C3AED"), ["cat_img"] = C("#16A34A"), ["cat_general"] = C("#64748B"), ["cat_unfinished"] = C("#E8A317"), ["cat_done"] = C("#16A34A"),
            ["cat_queue"] = C("#64748B"), ["cat_queue_run"] = C("#0EA5E9"),
        };
        static readonly Dictionary<string, (int mode, Geometry g)[]> Cache = new();
        static Color C(string hex) => Color.Parse(hex);
        public static Color TileColor(string key) => key != null && TileColors.TryGetValue(key, out var c) ? c : C("#64748B");
        public static bool Has(string key) => key != null && Raw.ContainsKey(key);

        public static (int mode, Geometry g)[] Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return Array.Empty<(int, Geometry)>();
            if (Cache.TryGetValue(key, out var c)) return c;
            if (!Raw.TryGetValue(key, out var raw)) return Array.Empty<(int, Geometry)>();
            var res = new (int, Geometry)[raw.Length];
            for (int i = 0; i < raw.Length; i++) res[i] = (raw[i].mode, Geometry.Parse(raw[i].data));
            Cache[key] = res;
            return res;
        }
    }

    /// <summary>Draws an <see cref="Icons"/> entry. Same properties as the WPF IconView: Kind, Brush, Accent, Tile. Default size 20x20.</summary>
    public class IconView : Control
    {
        public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<IconView, string>(nameof(Kind));
        public static readonly StyledProperty<IBrush> BrushProperty = AvaloniaProperty.Register<IconView, IBrush>(nameof(Brush), Brushes.Gray);
        /// <summary>Colour of the icon's key detail (play, plus, check…); follows the theme accent unless set.</summary>
        public static readonly StyledProperty<IBrush> AccentProperty = AvaloniaProperty.Register<IconView, IBrush>(nameof(Accent));
        /// <summary>Draws the icon in its own colour on a soft rounded tile (toolbar, categories).</summary>
        public static readonly StyledProperty<bool> TileProperty = AvaloniaProperty.Register<IconView, bool>(nameof(Tile));

        public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public IBrush Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
        public IBrush Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
        public bool Tile { get => GetValue(TileProperty); set => SetValue(TileProperty, value); }

        static IconView() => AffectsRender<IconView>(KindProperty, BrushProperty, AccentProperty, TileProperty);

        public IconView()
        {
            Width = 20; Height = 20;
            this[!AccentProperty] = this.GetResourceObservable("AccentBrush").ToBinding();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); ThemeManager.ThemeChanged += InvalidateVisual; }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); ThemeManager.ThemeChanged -= InvalidateVisual; }

        public override void Render(DrawingContext dc)
        {
            var w = Bounds.Width; var h = Bounds.Height;
            // transparent backdrop so the whole box is clickable (tree arrows)
            dc.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));
            var parts = Icons.Get(Kind);
            if (parts.Length == 0 || Brush == null) return;
            double s = Math.Min(w, h) / 24.0;
            if (s <= 0) return;
            if (Tile)
            {
                var col = Icons.TileColor(Kind);
                bool dark = ThemeManager.IsDark;
                double box = Math.Min(w, h);
                // WPF LinearGradientBrush(c1, c2, 90°) = top to bottom
                var g = new ImmutableLinearGradientBrush(new[]
                {
                    new ImmutableGradientStop(0, Color.FromArgb((byte)(dark ? 77 : 51), col.R, col.G, col.B)),
                    new ImmutableGradientStop(1, Color.FromArgb((byte)(dark ? 41 : 20), col.R, col.G, col.B))
                }, 1, null, null, GradientSpreadMethod.Pad, new RelativePoint(0, 0, RelativeUnit.Relative), new RelativePoint(0, 1, RelativeUnit.Relative));
                dc.DrawRectangle(g, null, new RoundedRect(new Rect((w - box) / 2, (h - box) / 2, box, box), box * 0.28));
                var cb = new ImmutableSolidColorBrush(dark ? Lighten(col) : col);
                DrawGlyph(dc, parts, s * 0.75, cb, cb, w, h);
                return;
            }
            DrawGlyph(dc, parts, s, Brush, Accent ?? Brush, w, h);
        }

        static Color Lighten(Color c) => Color.FromRgb((byte)(c.R + (255 - c.R) * 0.18), (byte)(c.G + (255 - c.G) * 0.18), (byte)(c.B + (255 - c.B) * 0.18));

        static void DrawGlyph(DrawingContext dc, (int mode, Geometry g)[] parts, double s, IBrush brush, IBrush acc, double w, double h)
        {
            var pen = new Pen(brush, 1.6, null, PenLineCap.Round, PenLineJoin.Round);
            var apen = new Pen(acc, 1.8, null, PenLineCap.Round, PenLineJoin.Round);
            var afill = new Pen(acc, 1.0, null, PenLineCap.Flat, PenLineJoin.Round);
            var white = new Pen(Brushes.White, 1.5, null, PenLineCap.Round, PenLineJoin.Round);
            var m = Matrix.CreateScale(s, s) * Matrix.CreateTranslation((w - 24 * s) / 2, (h - 24 * s) / 2);
            using (dc.PushTransform(m))
            {
                foreach (var (mode, g) in parts)
                {
                    switch (mode)
                    {
                        case 2: dc.DrawGeometry(brush, null, g); break;          // solid ink
                        case 3: dc.DrawGeometry(null, apen, g); break;           // accent line
                        case 4: dc.DrawGeometry(acc, afill, g); break;           // accent solid
                        case 5: dc.DrawGeometry(null, white, g); break;          // knock-out line on an accent badge
                        case 1:                                                  // line with soft tint
                            using (dc.PushOpacity(0.16)) dc.DrawGeometry(brush, null, g);
                            dc.DrawGeometry(null, pen, g); break;
                        default: dc.DrawGeometry(null, pen, g); break;           // line
                    }
                }
            }
        }
    }

    /// <summary>
    /// Replacement for the Segoe Fluent Icons / Segoe MDL2 glyphs the Windows app shows with TextBlock Style="Icon"
    /// (those fonts do not exist on Linux / macOS). <see cref="Code"/> takes the same character ("\uE8BB", "&amp;#xE8BB;")
    /// or an <see cref="Icons"/> kind ("folder"). Thin 1px-like strokes, coloured by the inherited Foreground.
    /// </summary>
    public class Glyph : Control
    {
        public static readonly StyledProperty<object> CodeProperty = AvaloniaProperty.Register<Glyph, object>(nameof(Code));
        /// <summary>Glyph box in px; the WPF FontSize of the icon TextBlock it replaces.</summary>
        public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Size), 16);
        public static readonly StyledProperty<IBrush> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Glyph>();

        public object Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }
        public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
        public IBrush Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

        static Glyph()
        {
            AffectsRender<Glyph>(CodeProperty, SizeProperty, ForegroundProperty);
            AffectsMeasure<Glyph>(SizeProperty);
            FlowDirectionProperty.OverrideDefaultValue<Glyph>(FlowDirection.LeftToRight);
        }

        public Glyph() { FlowDirection = FlowDirection.LeftToRight; VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center; HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center; IsHitTestVisible = false; }

        protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

        /// <summary>(fill, path) on a 24x24 grid; fill = solid shape, otherwise a stroke.</summary>
        static readonly Dictionary<string, (bool fill, string data)[]> Map = new()
        {
            ["\uE8BB"] = new[] { (false, "M4 4 L20 20 M20 4 L4 20") },                                  // ChromeClose
            ["\uE711"] = new[] { (false, "M5 5 L19 19 M19 5 L5 19") },                                  // Cancel
            ["\uE921"] = new[] { (false, "M3 12 H21") },                                                // ChromeMinimize
            ["\uE922"] = new[] { (false, "M3.5 3.5 H20.5 V20.5 H3.5 Z") },                              // ChromeMaximize
            ["\uE923"] = new[] { (false, "M3.5 7.5 H16.5 V20.5 H3.5 Z M7.5 7.5 V3.5 H20.5 V16.5 H16.5") }, // ChromeRestore
            ["\uE70D"] = new[] { (false, "M4 8.5 L12 16.5 L20 8.5") },                                  // ChevronDown
            ["\uE70E"] = new[] { (false, "M4 15.5 L12 7.5 L20 15.5") },                                 // ChevronUp
            ["\uE76C"] = new[] { (false, "M8.5 4 L16.5 12 L8.5 20") },                                  // ChevronRight
            ["\uE76B"] = new[] { (false, "M15.5 4 L7.5 12 L15.5 20") },                                 // ChevronLeft
            ["\uE73E"] = new[] { (false, "M3.5 12.5 L9 18 L20.5 6.5") },                                // CheckMark
            ["\uE710"] = new[] { (false, "M12 3 V21 M3 12 H21") },                                      // Add
            ["\uE738"] = new[] { (false, "M3 12 H21") },                                                // Remove
            ["\uE768"] = new[] { (false, "M7 4 L19 12 L7 20 Z") },                                      // Play
            ["\uE769"] = new[] { (false, "M8 4 V20 M16 4 V20") },                                       // Pause
            ["\uE71A"] = new[] { (false, "M5 5 H19 V19 H5 Z") },                                        // Stop
            ["\uE896"] = new[] { (false, "M12 3 V16 M6.5 10.5 L12 16 L17.5 10.5 M4 20.5 H20") },        // Download
            ["\uE774"] = new[] { (false, "M3 12 A9 9 0 1 0 21 12 A9 9 0 1 0 3 12 Z M3 12 H21 M12 3 C8.5 6.5 8.5 17.5 12 21 M12 3 C15.5 6.5 15.5 17.5 12 21") }, // Globe
            ["\uE72C"] = new[] { (false, "M19.5 12 A7.5 7.5 0 1 1 16.8 6.2 M17.5 2.5 V6.8 H13.2") },   // Refresh
            ["\uE895"] = new[] { (false, "M4.5 11 A7.5 7.5 0 0 1 17.5 6.5 M18 3 V7 H14 M19.5 13 A7.5 7.5 0 0 1 6.5 17.5 M6 21 V17 H10") }, // Sync
            ["\uE714"] = new[] { (false, "M3 6.5 H15 V17.5 H3 Z M15 10 L21 6.5 V17.5 L15 14") },        // Video
            ["\uE7E8"] = new[] { (false, "M12 3 V11.5 M7 5.8 A8 8 0 1 0 17 5.8") },                     // PowerButton
            ["\uEC4A"] = new[] { (false, "M3.5 17 A8.5 8.5 0 1 1 20.5 17 M12 15 L16 9.5") },            // Speed
            ["\uE946"] = new[] { (false, "M3 12 A9 9 0 1 0 21 12 A9 9 0 1 0 3 12 Z M12 11 V17 M12 7.5 V7.6") }, // Info
            ["\uE8FD"] = new[] { (false, "M9 6 H21 M9 12 H21 M9 18 H21 M4 6 H4.1 M4 12 H4.1 M4 18 H4.1") }, // BulletedList
            ["\uE8B0"] = new[] { (false, "M3 5 H21 M3 10 H21 M3 15 H13 M3 20 H13 M16.5 14 L21 17 L16.5 20 Z") }, // queues
            ["\uE8A7"] = new[] { (false, "M10 4 H4 V20 H20 V14 M14 4 H20 V10 M20 4 L11 13") },          // OpenInNewWindow
            ["\uE74D"] = new[] { (false, "M4 6 H20 M9 6 V3.5 H15 V6 M6 6 L7 21 H17 L18 6 M10 10 V17 M14 10 V17") }, // Delete
            ["\uE107"] = new[] { (false, "M4 6 H20 M9 6 V3.5 H15 V6 M6 6 L7 21 H17 L18 6 M10 10 V17 M14 10 V17") }, // Delete (old)
            ["\uE713"] = new[] { (false, "M10.3 2.9 H13.7 L14.2 5.2 A7.3 7.3 0 0 1 16.1 6.3 L18.3 5.5 L20 8.4 L18.3 10 A7.3 7.3 0 0 1 18.3 14 L20 15.6 L18.3 18.5 L16.1 17.7 A7.3 7.3 0 0 1 14.2 18.8 L13.7 21.1 H10.3 L9.8 18.8 A7.3 7.3 0 0 1 7.9 17.7 L5.7 18.5 L4 15.6 L5.7 14 A7.3 7.3 0 0 1 5.7 10 L4 8.4 L5.7 5.5 L7.9 6.3 A7.3 7.3 0 0 1 9.8 5.2 Z M9.2 12 A2.8 2.8 0 1 0 14.8 12 A2.8 2.8 0 1 0 9.2 12 Z") }, // Settings
            ["\uEDE1"] = new[] { (false, "M12 15 V3 M7.5 7.5 L12 3 L16.5 7.5 M4 12 V21 H20 V12") },     // Export
            ["\uE8B5"] = new[] { (false, "M12 3 V15 M7.5 10.5 L12 15 L16.5 10.5 M4 12 V21 H20 V12") },  // Import
            ["\uE9F9"] = new[] { (false, "M5 3 H15 L19 7 V21 H5 Z M8.5 11 H15.5 M8.5 14.5 H15.5 M8.5 18 H12.5") }, // ReportDocument (log)
            ["\uE8A5"] = new[] { (false, "M5 3 H14 L19 8 V21 H5 Z M14 3 V8 H19") },                     // Document
            ["\uE9E9"] = new[] { (false, "M4 6 H20 M4 12 H20 M4 18 H20"), (true, "M7,6 A2,2 0 1 0 11,6 A2,2 0 1 0 7,6 Z M13,12 A2,2 0 1 0 17,12 A2,2 0 1 0 13,12 Z M5,18 A2,2 0 1 0 9,18 A2,2 0 1 0 5,18 Z") }, // advanced (sliders)
            ["\uE9D9"] = new[] { (false, "M2.5 12 H7 L9.5 5 L14 19 L16.5 12 H21.5") },                   // Diagnostic
            ["\uE968"] = new[] { (false, "M9.5 3 H14.5 V8 H9.5 Z M3 16 H8 V21 H3 Z M16 16 H21 V21 H16 Z M12 8 V12 M5.5 16 V12 H18.5 V16") }, // Network
            ["\uE8E5"] = new[] { (false, "M3 6.5 A1.5 1.5 0 0 1 4.5 5 H9 L11 7 H19.5 A1.5 1.5 0 0 1 21 8.5 V17.5 A1.5 1.5 0 0 1 19.5 19 H4.5 A1.5 1.5 0 0 1 3 17.5 Z M12 10.5 V16 M9.5 13 L12 10.5 L14.5 13") }, // OpenFile
            ["\uE8D7"] = new[] { (false, "M4 14.5 A4.5 4.5 0 1 0 13 14.5 A4.5 4.5 0 1 0 4 14.5 Z M11.7 11.3 L20 3 M17 6 L19.5 8.5 M15 8 L16.8 9.8") }, // Permissions / key
            ["\uE8D6"] = new[] { (false, "M9 17.5 V5.5 L19 3.5 V15.5 M4 17.5 A2.5 2.5 0 1 0 9 17.5 A2.5 2.5 0 1 0 4 17.5 Z M14 15.5 A2.5 2.5 0 1 0 19 15.5 A2.5 2.5 0 1 0 14 15.5 Z") }, // Audio
            ["\uE8C8"] = new[] { (false, "M8 8 H20 V21 H8 Z M16 8 V3 H4 V16 H8") },                     // Copy
            ["\uE8B7"] = new[] { (false, "M3 6.5 A1.5 1.5 0 0 1 4.5 5 H9 L11 7 H19.5 A1.5 1.5 0 0 1 21 8.5 V17.5 A1.5 1.5 0 0 1 19.5 19 H4.5 A1.5 1.5 0 0 1 3 17.5 Z") }, // Folder
            ["\uE838"] = new[] { (false, "M3 18 V6.5 A1.5 1.5 0 0 1 4.5 5 H9 L11 7 H18 A1.5 1.5 0 0 1 19.5 8.5 V10 M3 18 L6 10 H21.5 L18.5 18 Z") }, // FolderOpen
            ["\uE8AB"] = new[] { (false, "M4 8 H19 M15 4 L19 8 L15 12 M20 16 H5 M9 12 L5 16 L9 20") },  // Switch
            ["\uE8A1"] = new[] { (false, "M3 5 H21 V19 H3 Z M6.5 9 H17.5 M6.5 12 H17.5 M6.5 15 H13") },  // text labels
            ["\uE8A0"] = new[] { (false, "M3 4.5 H21 V19.5 H3 Z M9 4.5 V19.5") },                       // OpenPane
            ["\uE83D"] = new[] { (false, "M12 3 L19.5 6 V11.5 C19.5 16 16.3 19.5 12 21 C7.7 19.5 4.5 16 4.5 11.5 V6 Z M8.5 12 L11 14.5 L15.5 9.5") }, // scan (shield)
            ["\uE823"] = new[] { (false, "M3 12 A9 9 0 1 0 21 12 A9 9 0 1 0 3 12 Z M12 7 V12 L15.5 14") }, // Recent / clock
            ["\uE80F"] = new[] { (false, "M3.5 11 L12 3.5 L20.5 11 M5.5 9.5 V20.5 H10 V14.5 H14 V20.5 H18.5 V9.5") }, // Home
            ["\uE790"] = new[] { (false, "M12 3 A9 9 0 1 0 12 21 C13.5 21 13.8 19.5 13 18.5 C12 17.3 12.8 15.5 14.5 15.5 H17 A4 4 0 0 0 21 11.5 C21 6.8 17 3 12 3 Z"), (true, "M6.5,12 A1.3,1.3 0 1 0 9.1,12 A1.3,1.3 0 1 0 6.5,12 Z M9.2,7.8 A1.3,1.3 0 1 0 11.8,7.8 A1.3,1.3 0 1 0 9.2,7.8 Z M14,7.8 A1.3,1.3 0 1 0 16.6,7.8 A1.3,1.3 0 1 0 14,7.8 Z") }, // Color
            ["\uE72E"] = new[] { (false, "M5 10.5 H19 V21 H5 Z M8 10.5 V7 A4 4 0 0 1 16 7 V10.5") },     // Lock
            ["\uE721"] = new[] { (false, "M3.5 10 A6.5 6.5 0 1 0 16.5 10 A6.5 6.5 0 1 0 3.5 10 Z M15 15 L21 21") }, // Search
            ["\uE71C"] = new[] { (false, "M3 4 H21 L14 12.5 V20 L10 18 V12.5 Z") },                     // Filter
            ["\uE71B"] = new[] { (false, "M10 14 A4 4 0 0 0 15.7 14 L18.7 11 A4 4 0 0 0 13 5.3 L12 6.3 M14 10 A4 4 0 0 0 8.3 10 L5.3 13 A4 4 0 0 0 11 18.7 L12 17.7") }, // Link
            ["\uF012"] = new[] { (false, "M5 3 H19 V21 H5 Z M12 3 V5 M12 7 V9 M12 11 V13 M10.5 14 H13.5 V18 H10.5 Z") }, // Zip
            ["\uE8E1"] = new[] { (false, "M7 10 V21 H3.5 V10 Z M7 10 L11 3 C12.8 3 13.6 4.3 13 6 L12 9.5 H19 A2 2 0 0 1 21 12 L19 19.5 A2 2 0 0 1 17 21 H7") }, // Like
            ["\uE7BA"] = new[] { (false, "M12 3 L21.5 20 H2.5 Z M12 9.5 V14.5 M12 17 V17.1") },          // Warning
            ["\uE783"] = new[] { (false, "M3 12 A9 9 0 1 0 21 12 A9 9 0 1 0 3 12 Z M12 7.5 V13 M12 16.4 V16.5") }, // Error
        };
        static readonly Dictionary<string, (bool fill, Geometry g)[]> GeoCache = new();

        public static bool Has(string code) => code != null && (Map.ContainsKey(code) || Icons.Has(code));

        public override void Render(DrawingContext dc)
        {
            var code = Code?.ToString();
            if (string.IsNullOrEmpty(code)) return;
            var fg = Foreground ?? Brushes.Gray;
            double w = Bounds.Width, h = Bounds.Height, box = Math.Min(Math.Min(w, h), Size);
            if (box <= 0) return;
            double s = box / 24.0;
            var m = Matrix.CreateScale(s, s) * Matrix.CreateTranslation((w - box) / 2, (h - box) / 2);
            if (!Map.ContainsKey(code))
            {
                // fall back to the coloured line icons when given a kind
                var parts = Icons.Get(code);
                if (parts.Length == 0) return;
                var pen0 = new Pen(fg, 1.6, null, PenLineCap.Round, PenLineJoin.Round);
                using (dc.PushTransform(m))
                    foreach (var (mode, g) in parts)
                    {
                        if (mode is 2 or 4) dc.DrawGeometry(fg, null, g);
                        else dc.DrawGeometry(null, pen0, g);
                    }
                return;
            }
            if (!GeoCache.TryGetValue(code, out var geos))
            {
                var raw = Map[code];
                geos = new (bool, Geometry)[raw.Length];
                for (int i = 0; i < raw.Length; i++) geos[i] = (raw[i].fill, Geometry.Parse(raw[i].data));
                GeoCache[code] = geos;
            }
            // MDL2 glyphs are drawn with a hairline that stays about 1px at any size
            double px = Math.Max(1.0, box / 14.0);
            var pen = new Pen(fg, px / s, null, PenLineCap.Round, PenLineJoin.Round);
            using (dc.PushTransform(m))
                foreach (var (fill, g) in geos)
                {
                    if (fill) dc.DrawGeometry(fg, null, g);
                    else dc.DrawGeometry(null, pen, g);
                }
        }
    }
}
