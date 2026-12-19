using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using QDM.Core;

namespace QDM.Desktop.Infra
{
    /// <summary>
    /// Developer gallery of the shared UI (start QDM with QDM_GALLERY=controls | dialogs | toast | complete | countdown | settings).
    /// Shows every style class, icon and glyph so ported windows can be compared with the Windows app. Not reachable from the UI.
    /// </summary>
    public static class Gallery
    {
        public static bool Requested => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QDM_GALLERY"));

        public static void Run()
        {
            var mode = Environment.GetEnvironmentVariable("QDM_GALLERY");
            var item = new DownloadItem
            {
                Url = "https://example.com/files/ubuntu-24.04-desktop-amd64.iso", FileName = "ubuntu-24.04-desktop-amd64.iso", Category = "Compressed",
                SaveFolder = Path.Combine(Path.GetTempPath(), "qdm-gallery"), TotalSize = 6_114_656_256
            };
            switch (mode)
            {
                case "dialogs": _ = Dialog.Confirm(Loc.IsFa ? "این دانلود حذف شود؟ فایل روی دیسک باقی می‌ماند." : "Delete this download? The file stays on disk.", Loc.T("Delete")); break;
                case "prompt": _ = Dialog.Prompt("QDM", Loc.T("Url"), "https://example.com/a.zip"); break;
                case "toast":
                    ToastWindow.Show(Loc.T("DownloadComplete"), item.FileName, false, null, item);
                    DispatcherTimer.RunOnce(() => ToastWindow.Show("QDM", Loc.T("InvalidUrl"), true, null), TimeSpan.FromMilliseconds(400));
                    break;
                case "complete": new DownloadCompleteWindow(item).Show(); break;
                case "countdown": new CountdownWindow(PostAction.Shutdown).Show(); break;
                case "settings": new SettingsTabsDemo().Show(); break;
                default: new ControlsDemo().Show(); break;
            }
        }

        sealed class SettingsTabsDemo : QWindow
        {
            public SettingsTabsDemo()
            {
                Title = Loc.T("Options"); Width = 820; Height = 520;
                var tabs = new TabControl { Classes = { "SideTabs" } };
                (string tag, string key)[] pages = { ("\uE80F", "tab_General"), ("\uE968", "tab_Connection"), ("\uE8B7", "tab_Files"), ("\uE774", "tab_Browser"), ("\uE790", "tab_Appearance"), ("\uE9E9", "tab_Advanced") };
                foreach (var (tag, key) in pages)
                    tabs.Items.Add(new TabItem
                    {
                        Classes = { "SideTab" }, Tag = tag, Header = Loc.T(key),
                        Content = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = Loc.T(key), Classes = { "H1" }, Margin = new Thickness(0, 0, 0, 14) },
                                new Border { Classes = { "Card" }, Child = new StackPanel { Children = {
                                    new TextBlock { Text = Loc.T("Language"), Classes = { "H2" } },
                                    new CheckBox { Content = Loc.T("StartWithSystem"), IsChecked = true },
                                    new CheckBox { Content = Loc.T("MinimizeToTray") },
                                    new TextBlock { Text = Loc.T("SaveTo"), Classes = { "Label" }, Margin = new Thickness(2, 10, 2, 5) },
                                    new TextBox { Text = "/home/user/Downloads", FlowDirection = FlowDirection.LeftToRight } } } }
                            }
                        }
                    });
                tabs.SelectedIndex = 0;
                Content = tabs;
            }
        }

        sealed class ControlsDemo : QWindow
        {
            public ControlsDemo()
            {
                Title = "QDM - UI gallery · " + ThemeManager.Current?.DisplayName; Width = 1180; Height = 780;
                var col1 = new StackPanel { Spacing = 10, Width = 360 };
                col1.Children.Add(new TextBlock { Text = "QDM " + (ThemeManager.Current?.DisplayName ?? ""), Classes = { "H1" } });
                col1.Children.Add(new TextBlock { Text = Loc.T("DownloadComplete"), Classes = { "H2" } });
                col1.Children.Add(new TextBlock { Text = Loc.T("SaveTo"), Classes = { "Label" } });
                col1.Children.Add(new TextBlock { Text = Loc.T("DragFileTip"), Classes = { "Dim" } });
                col1.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = {
                    new Button { Content = Loc.T("StartNow"), Classes = { "PrimaryBtn" } },
                    new Button { Content = Loc.T("Cancel") },
                    new Button { Content = Loc.T("Browse"), IsEnabled = false } } });
                col1.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = {
                    new Button { Content = Loc.T("AddUrl"), Tag = "\uE710", Classes = { "ToolBtn" } },
                    new Button { Content = Loc.T("Resume"), Tag = "\uE768", Classes = { "ToolBtn" } },
                    new Button { Content = Loc.T("Options"), Tag = "\uE713", Classes = { "ToolBtn" } },
                    new Button { Content = "\uE74D", Classes = { "IconBtn" } },
                    new Button { Content = "\uE721", Classes = { "IconBtn" } } } });
                col1.Children.Add(new TextBox { PlaceholderText = "https://…", FlowDirection = FlowDirection.LeftToRight });
                col1.Children.Add(new TextBox { Text = "ubuntu-24.04-desktop-amd64.iso", FlowDirection = FlowDirection.LeftToRight });
                col1.Children.Add(new TextBox { Text = "secret", Classes = { "Password" } });
                var cb = new ComboBox { ItemsSource = ThemeManager.Themes.Select(t => t.DisplayName).ToList(), SelectedIndex = 1, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
                col1.Children.Add(cb);
                col1.Children.Add(new CheckBox { Content = Loc.T("StartWithSystem"), IsChecked = true });
                col1.Children.Add(new CheckBox { Content = Loc.T("MinimizeToTray"), IsChecked = false });
                col1.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = {
                    new CheckBox { Classes = { "Tick" }, IsChecked = true }, new CheckBox { Classes = { "Tick" } },
                    new RadioButton { Content = "HTTP", IsChecked = true, GroupName = "g" }, new RadioButton { Content = "SOCKS5", GroupName = "g" } } });
                var pb = new ProgressBar { Value = 64, FlowDirection = FlowDirection.LeftToRight };
                col1.Children.Add(pb);
                col1.Children.Add(new Slider { Minimum = 1, Maximum = 32, Value = 8 });
                col1.Children.Add(new Expander { Header = Loc.T("tab_Advanced"), IsExpanded = true, Content = new TextBlock { Text = Loc.T("LimitHint"), Classes = { "Dim" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 6, 0, 0) } });

                // column 2: card, grid list, nav list, icons, glyphs
                var col2 = new StackPanel { Spacing = 12, Margin = new Thickness(24, 0, 0, 0) };
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,*,*") };
                string[] heads = { Loc.T("FileName"), Loc.T("FileSize"), Loc.T("Status_") };
                for (int i = 0; i < 3; i++) { var hb = new Border { Classes = { "ColHeader" }, Child = new TextBlock { Text = heads[i] } }; Grid.SetColumn(hb, i); header.Children.Add(hb); }
                var grid = new ListBox { Classes = { "Grid" }, Height = 120, SelectedIndex = 1 };
                foreach (var (n, sz, st) in new[] { ("ubuntu.iso", "5.7 GB", "64%"), ("report.pdf", "1.2 MB", Loc.T("st_Completed")), ("song.mp3", "8.4 MB", Loc.T("st_Paused")), ("setup.exe", "92 MB", Loc.T("st_Error")) })
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,*,*") };
                    row.Children.Add(new TextBlock { Text = n, Classes = { "Cell" } });
                    var t2 = new TextBlock { Text = sz, Classes = { "Cell" } }; Grid.SetColumn(t2, 1); row.Children.Add(t2);
                    var t3 = new TextBlock { Text = st, Classes = { "Cell" } }; Grid.SetColumn(t3, 2); row.Children.Add(t3);
                    grid.Items.Add(row);
                }
                col2.Children.Add(new Border { Classes = { "Card" }, Padding = new Thickness(0), Child = new StackPanel { Children = { header, grid } } });
                var nav = new ListBox { Classes = { "NavList" }, SelectedIndex = 0, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
                foreach (var (k, kind) in new[] { ("All", "cat_all"), ("Compressed", "cat_zip"), ("Video", "cat_video"), ("Music", "cat_music") })
                    nav.Items.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new IconView { Kind = kind, Tile = true, Width = 22, Height = 22 }, new TextBlock { Text = k, VerticalAlignment = VerticalAlignment.Center } } });
                col2.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { nav,
                    new Border { Classes = { "Card" }, Width = 300, Child = new StackPanel { Children = { new TextBlock { Text = "Card", Classes = { "H2" } }, new TextBlock { Text = Loc.T("HideTip"), Classes = { "Dim" }, TextWrapping = TextWrapping.Wrap } } } } } });

                var icons = new WrapPanel { MaxWidth = 740 };
                foreach (var k in Icons.Raw.Keys)
                {
                    var tile = k.StartsWith("cat_") || Icons.TileColor(k) != Color.Parse("#64748B") || k is "options" or "more";
                    var iv = new IconView { Kind = k, Width = 30, Height = 30, Margin = new Thickness(3), Tile = tile && !k.StartsWith("file_") };
                    iv.Bind(IconView.BrushProperty, iv.GetResourceObservable("InkBrush"));
                    ToolTip.SetTip(iv, k);
                    icons.Children.Add(iv);
                }
                col2.Children.Add(icons);
                var glyphs = new WrapPanel { MaxWidth = 740 };
                foreach (var code in new[] { "\uE8BB", "\uE711", "\uE921", "\uE922", "\uE923", "\uE70D", "\uE70E", "\uE76C", "\uE73E", "\uE710", "\uE738", "\uE768", "\uE769", "\uE71A", "\uE896", "\uE774", "\uE72C", "\uE895", "\uE714", "\uE7E8", "\uEC4A", "\uE946", "\uE8FD", "\uE8B0", "\uE8A7", "\uE74D", "\uE713", "\uEDE1", "\uE8B5", "\uE9F9", "\uE8A5", "\uE9E9", "\uE9D9", "\uE968", "\uE8E5", "\uE8D7", "\uE8D6", "\uE8C8", "\uE8B7", "\uE838", "\uE8AB", "\uE8A1", "\uE8A0", "\uE83D", "\uE823", "\uE80F", "\uE790", "\uE72E", "\uE721", "\uE71C", "\uE71B", "\uF012" })
                {
                    var gph = new Glyph { Code = code, Size = 16, Margin = new Thickness(6) };
                    ToolTip.SetTip(gph, ((int)code[0]).ToString("X4"));
                    glyphs.Children.Add(new Border { Child = gph });
                }
                col2.Children.Add(glyphs);
                var menuBtn = new Button { Content = "ContextMenu ▾" };
                var cm = new ContextMenu();
                var m1 = new MenuItem { Header = Loc.T("Open"), Tag = "\uE8E5" }; Ui.SetGestureText(m1, "Enter");
                var m2 = new MenuItem { Header = Loc.T("OpenFolder"), Tag = "\uE838" };
                var m3 = new MenuItem { Header = Loc.T("SpeedPopup"), Tag = "\uEC4A", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
                var m4 = new MenuItem { Header = Loc.T("Delete"), Tag = "\uE74D" }; Ui.SetGestureText(m4, "Del");
                var sub = new MenuItem { Header = Loc.T("AfterAllDone"), Tag = "\uE7E8" }; sub.Items.Add(new MenuItem { Header = Loc.T("pa_Shutdown") });
                cm.Items.Add(m1); cm.Items.Add(m2); cm.Items.Add(new Separator()); cm.Items.Add(m3); cm.Items.Add(sub); cm.Items.Add(m4);
                menuBtn.ContextMenu = cm;
                menuBtn.Click += (_, _) => cm.Open(menuBtn);
                ToolTip.SetTip(menuBtn, Loc.T("HideTip"));
                col2.Children.Add(menuBtn);

                Content = new ScrollViewer { Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20), Children = { col1, col2 } } };
                if (Environment.GetEnvironmentVariable("QDM_GALLERY_OPEN") == "menu") Opened += (_, _) => DispatcherTimer.RunOnce(() => cm.Open(menuBtn), TimeSpan.FromMilliseconds(600));
                if (Environment.GetEnvironmentVariable("QDM_GALLERY_OPEN") == "combo") Opened += (_, _) => DispatcherTimer.RunOnce(() => cb.IsDropDownOpen = true, TimeSpan.FromMilliseconds(600));
                Opened += (_, _) => DispatcherTimer.RunOnce(() => Ui.SetSmoothValue(pb, 82), TimeSpan.FromMilliseconds(300));
            }
        }
    }
}
