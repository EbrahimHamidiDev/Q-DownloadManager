using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Port of WPF Views/SettingsWindow.xaml(.cs): 960×680 side-tab settings (General, Appearance, Connection, Files, Browser, Advanced).</summary>
    public partial class SettingsWindow : QWindow
    {
        static SettingsWindow _open;

        /// <summary>Opens the settings window (or brings the open one forward). <paramref name="tab"/> = General | Appearance | Connection | Files | Browser | Advanced (or its index).</summary>
        public static void Open(string tab = null)
        {
            if (_open != null) { _open.SelectTab(tab); _open.Activate(); return; }
            var w = new SettingsWindow(tab);
            _open = w;
            w.Closed += (_, _) => { if (_open == w) _open = null; };
            _ = w.ShowAndWait();
        }

        static AppSettings S => CoreHost.Settings;
        static bool IsUnix => !OperatingSystem.IsWindows();
        sealed class Option { public string Key; public string Label; public override string ToString() => Label; }

        string _theme, _accent;
        bool _saved;
        readonly ObservableCollection<SiteLogin> _sites;
        readonly List<CategoryDef> _cats;
        static readonly string[] Accents = { "", "#2563EB", "#7C3AED", "#E11D48", "#EA580C", "#16A34A", "#0891B2", "#CA8A04", "#DB2777", "#64748B" };
        static readonly string[] TabKeys = { "General", "Appearance", "Connection", "Files", "Browser", "Advanced" };

        readonly TabControl Tabs;
        // general
        CheckBox StartWin, ToTray, ClipChk, Notif, ProgWin, StartHiddenChk, TrayProgChk, SleepChk, Sound;
        ComboBox DupBox;
        // appearance
        WrapPanel ThemePanel, AccentPanel;
        CheckBox AnimChk, CatsChk, SegMapChk, GraphChk;
        RadioButton LangFa, LangEn;
        // connection
        ComboBox ConnBox, MaxBox;
        TextBox RetryBox, LimitBox, QuotaMB, QuotaHours;
        CheckBox LimitCheck, QuotaCheck, AutoVpnChk;
        Slider LimitSlider;
        TextBlock QuotaUsed, PxDetected, PxResult;
        RadioButton PxNone, PxSys, PxHttp, PxSocks;
        TextBox PxHost, PxPort, PxUser, PxPass;
        // files
        TextBox FolderBox; CheckBox CatFolders; ListBox CatGrid;
        // browser
        TextBlock PairedList; Button UnpairBtn;
        CheckBox BrowserOn, VideoBtn; TextBox CaptureBox, ExceptBox, MinCapBox;
        TextBox SiteBox, SiteUser, SitePass; ListBox SiteList;
        // advanced
        TextBox TimeoutBox, DelayBox, UaBox;
        CheckBox AvOn; RadioButton AvDef, AvCustom; TextBox AvPath, AvArgs, AvTypes;
        TextBlock YtStatus; Button YtBtn, FfBtn, DenoBtn; ProgressBar ToolProg;
        CheckBox Ipv4Chk; ComboBox CookieBox; string[] _cookieKeys;
        CheckBox TorSeedChk, TorDhtChk, TorEncChk; TextBox TorUpBox, TorPortBox;
        TextBlock VerText, UpdResult; CheckBox AutoUpd;

        public SettingsWindow() : this(null) { }

        public SettingsWindow(string tab)
        {
            Title = Loc.T("SettingsTitle");
            Width = 960; Height = 680; MinWidth = 820; MinHeight = 540;
            _theme = S.Theme; _accent = S.AccentOverride;
            _sites = new ObservableCollection<SiteLogin>(S.SiteLogins ?? new List<SiteLogin>());
            _cats = (S.Categories ?? new List<CategoryDef>()).Select(c => new CategoryDef { Name = c.Name, Extensions = c.Extensions, Folder = c.Folder, Icon = c.Icon }).ToList();

            // window-local styles: WPF "Sec" (Card + bottom margin 14); SideTab selected = SemiBold, hand cursor
            Styles.Add(new Style(x => x.OfType<Border>().Class("Sec")) { Setters = { new Setter(Layoutable.MarginProperty, new Thickness(0, 0, 0, 14)) } });
            Styles.Add(new Style(x => x.OfType<TabItem>().Class("SideTab")) { Setters = { new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)) } });
            Styles.Add(new Style(x => x.OfType<TabItem>().Class("SideTab").Class(":selected")) { Setters = { new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold) } });

            Tabs = new TabControl { Classes = { "SideTabs" } };
            Tabs.Items.Add(Tab("\uE80F", "tab_General", BuildGeneral()));
            Tabs.Items.Add(Tab("\uE790", "tab_Appearance", BuildAppearance()));
            Tabs.Items.Add(Tab("\uE968", "tab_Connection", BuildConnection()));
            Tabs.Items.Add(Tab("\uE8B7", "tab_Files", BuildFiles()));
            Tabs.Items.Add(Tab("\uE774", "tab_Browser", BuildBrowser()));
            Tabs.Items.Add(Tab("\uE9E9", "tab_Advanced", BuildAdvanced()));
            Tabs.SelectionChanged += Tabs_SelectionChanged;
            SelectTab(tab);

            var save = new Button { Classes = { "PrimaryBtn" }, Content = Loc.T("Save"), MinWidth = 110, IsDefault = true };
            save.Click += (_, _) => Save_Click();
            var cancel = new Button { Content = Loc.T("Cancel"), IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            cancel.Click += (_, _) => Close();
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 10),
                Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { save, cancel } }
            };
            bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BgBrush"));
            bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("BorderBrush"));

            var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            root.Children.Add(Tabs);
            Grid.SetRow(bar, 1); root.Children.Add(bar);
            Content = root;
        }

        public void SelectTab(string tab)
        {
            if (string.IsNullOrEmpty(tab)) return;
            int i = int.TryParse(tab, out var n) ? n : Array.FindIndex(TabKeys, k => string.Equals(k, tab, StringComparison.OrdinalIgnoreCase) || string.Equals("tab_" + k, tab, StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i < Tabs.ItemCount) Tabs.SelectedIndex = i;
        }

        // ------------------------------------------------------------ helpers
        static TabItem Tab(string glyph, string key, params Control[] sections)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = Loc.T(key), Classes = { "H1" }, Margin = new Thickness(0, 0, 0, 14) });
            foreach (var s in sections) sp.Children.Add(s);
            return new TabItem { Classes = { "SideTab" }, Tag = glyph, Header = Loc.T(key), Content = sp };
        }
        static Control[] Many(params Control[] c) => c;
        static Border Sec(params Control[] children)
        {
            var sp = new StackPanel();
            foreach (var c in children) sp.Children.Add(c);
            return new Border { Classes = { "Card", "Sec" }, Child = sp };
        }
        static TextBlock H2(string key) => new() { Text = Loc.T(key), Classes = { "H2" } };
        static TextBlock Lbl(string key, Thickness? m = null) { var t = new TextBlock { Text = Loc.T(key), Classes = { "Label" } }; if (m.HasValue) t.Margin = m.Value; return t; }
        static TextBlock Dim(string text = null, Thickness? m = null, bool wrap = false)
        {
            var t = new TextBlock { Text = text, Classes = { "Dim" } };
            if (m.HasValue) t.Margin = m.Value;
            if (wrap) t.TextWrapping = TextWrapping.Wrap;
            return t;
        }
        static CheckBox Chk(string key, bool? on, bool semi = false, Thickness? m = null)
        {
            var c = new CheckBox { Content = Loc.T(key), IsChecked = on };
            if (semi) c.FontWeight = FontWeight.SemiBold;
            if (m.HasValue) c.Margin = m.Value;
            return c;
        }
        static RadioButton Radio(string text, string group, bool on) => new() { Content = text, GroupName = group, IsChecked = on };
        static TextBox Box(string text = null, bool ltr = false, double w = double.NaN)
        {
            var t = new TextBox { Text = text ?? "", Width = w };
            if (!double.IsNaN(w)) t.HorizontalAlignment = HorizontalAlignment.Left;
            if (ltr) t.FlowDirection = FlowDirection.LeftToRight;
            return t;
        }
        static StackPanel Field(string key, Control c) => new() { Children = { Lbl(key), c } };
        /// <summary>WPF Grid with star columns separated by fixed gaps.</summary>
        static Grid Cols(string defs, params (int col, Control c)[] cells)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(defs) };
            foreach (var (col, c) in cells) { Grid.SetColumn(c, col); g.Children.Add(c); }
            return g;
        }
        static StackPanel Row(params Control[] c) { var sp = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var x in c) sp.Children.Add(x); return sp; }
        static Button Btn(string key, Action click, Thickness? m = null)
        {
            var b = new Button { Content = Loc.T(key) };
            if (m.HasValue) b.Margin = m.Value;
            b.Click += (_, _) => click();
            return b;
        }
        static void EnableWith(CheckBox chk, params Control[] targets)
        {
            void Sync() { foreach (var t in targets) t.IsEnabled = chk.IsChecked == true; }
            chk.IsCheckedChanged += (_, _) => Sync(); Sync();
        }
        static void EnableWith(RadioButton r, params Control[] targets)
        {
            void Sync() { foreach (var t in targets) t.IsEnabled = r.IsChecked == true; }
            r.IsCheckedChanged += (_, _) => Sync(); Sync();
        }
        IBrush Res(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : ThemeManager.Brush(key);

        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, Tabs) || !IsLoaded) return;
            var parts = Tabs.GetVisualDescendants().ToList();
            if (parts.OfType<ContentPresenter>().FirstOrDefault(x => x.Name == "PART_SelectedContentHost") is { } page) Ui.Entrance(page, 6, 180);
            if (parts.OfType<ScrollViewer>().FirstOrDefault(x => x.Name == "PageScroll") is { } sv) sv.Offset = new Vector(sv.Offset.X, 0);
        }
    }
}
