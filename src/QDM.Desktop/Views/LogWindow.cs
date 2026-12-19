using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>Help › View log: the last part of qdm.log, newest at the bottom (port of WPF QDM.Views.LogWindow in Views/Dialogs.cs).</summary>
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
            var close = new Button { Content = Loc.T("Close"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true, Classes = { "PrimaryBtn" } };
            refresh.Click += (_, _) => Load();
            folder.Click += (_, _) => Util.ShowInFolder(Log.FilePath);
            close.Click += (_, _) => Close();
            bar.Children.Add(refresh); bar.Children.Add(folder); bar.Children.Add(close);
            root.Children.Add(bar);
            _box = new TextBox
            {
                IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, DejaVu Sans Mono, Menlo, monospace"), FontSize = 12, FlowDirection = FlowDirection.LeftToRight,
                TextWrapping = TextWrapping.NoWrap, VerticalContentAlignment = VerticalAlignment.Top, AcceptsReturn = true
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_box, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_box, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            root.Children.Add(_box);
            Content = root;
            Load();
        }

        void Load()
        {
            var t = Log.ReadAll();
            if (t.Length > 200_000) t = t[^200_000..];
            _box.Text = string.IsNullOrEmpty(t) ? Loc.T("LogEmpty") : t;
            _box.CaretIndex = _box.Text?.Length ?? 0;
        }
    }
}
