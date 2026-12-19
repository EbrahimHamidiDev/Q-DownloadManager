using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Animation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>A combo box entry (WPF Option): key + localized label.</summary>
    public class QueueOption
    {
        public string Key { get; init; }
        public string Label { get; init; }
        public override string ToString() => Label;
    }

    /// <summary>Column widths shared by the files header and its rows; narrow windows drop the size column.</summary>
    public class QueueLayout
    {
        double _sizeW = 86, _statusW = 210; bool _sizeVis = true;
        public event Action Changed;
        public double SizeW { get => _sizeW; set { if (_sizeW != value) { _sizeW = value; Changed?.Invoke(); } } }
        public double StatusW { get => _statusW; set { if (_statusW != value) { _statusW = value; Changed?.Invoke(); } } }
        public bool SizeVis { get => _sizeVis; set { if (_sizeVis != value) { _sizeVis = value; Changed?.Invoke(); } } }
    }

    /// <summary>One queue in the side list.</summary>
    public class QueueRow : ObservableObject
    {
        public DownloadQueue Queue { get; }
        public QueueRow(DownloadQueue q) { Queue = q; }
        private string _name, _sub; private IBrush _dot; private double _progress;
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Sub { get => _sub; set => Set(ref _sub, value); }
        public IBrush Dot { get => _dot; set => Set(ref _dot, value); }
        public double Progress { get => _progress; set => Set(ref _progress, value); }
    }

    /// <summary>One file of the selected queue: its place in the order and a queue-flavoured status.</summary>
    public class QueueFileRow : ObservableObject
    {
        public DownloadItem Item { get; }
        private int _index; private bool _dragging;
        public QueueFileRow(DownloadItem item, int index) { Item = item; _index = index; item.PropertyChanged += OnItem; }
        public void Detach() => Item.PropertyChanged -= OnItem;
        void OnItem(object s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.Progress) or nameof(DownloadItem.Speed) or nameof(DownloadItem.Error))
                DownloadManager.Ui(() => { Raise(nameof(StatusKind)); Raise(nameof(StatusText)); Raise(nameof(ActiveText)); });
            else if (e.PropertyName is nameof(DownloadItem.FileName) or nameof(DownloadItem.SizeText))
                DownloadManager.Ui(() => Raise(nameof(Item)));
        }
        public int Index { get => _index; set { if (Set(ref _index, value)) Raise(nameof(IndexText)); } }
        public string IndexText => Loc.Num(_index);
        public bool Dragging { get => _dragging; set => Set(ref _dragging, value); }
        public string StatusKind => Item.Status switch
        {
            DownloadStatus.Completed => "done",
            DownloadStatus.Error => "error",
            DownloadStatus.Paused => "paused",
            _ => Item.IsActive ? "active" : "idle"
        };
        public string StatusText => Item.Status switch
        {
            DownloadStatus.Completed => Loc.T("q_FileDone"),
            DownloadStatus.Error => Loc.T("st_Error"),
            DownloadStatus.Queued or DownloadStatus.Waiting => Loc.T("q_FilePending"),
            DownloadStatus.Paused => Item.Progress > 0 ? Loc.Status(DownloadStatus.Paused) + "  " + Loc.Digits($"{Item.Progress:0}%") : Loc.T("q_FilePending"),
            _ => Loc.Status(Item.Status)
        };
        public string ActiveText => Item.Status == DownloadStatus.Downloading
            ? $"{Item.Progress:0}%" + (Item.Speed > 0 ? "  " + Util.FormatSize(Item.Speed) + "/s" : "")
            : Loc.Status(Item.Status);
    }

    /// <summary>Theme-resource bindings that can be swapped imperatively (WPF trigger setters of DynamicResource values).</summary>
    static class Dyn
    {
        static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, IDisposable>> Map = new();
        public static void Res(Control host, AvaloniaObject o, AvaloniaProperty p, string key)
        {
            Clear(o, p);
            Map.GetOrCreateValue(o)[p] = o.Bind(p, host.GetResourceObservable(key));
        }
        public static void Res(Control c, AvaloniaProperty p, string key) => Res(c, c, p, key);
        public static void Val(AvaloniaObject o, AvaloniaProperty p, object v) { Clear(o, p); o.SetValue(p, v); }
        static void Clear(AvaloniaObject o, AvaloniaProperty p)
        {
            if (Map.TryGetValue(o, out var d) && d.TryGetValue(p, out var b)) { b.Dispose(); d.Remove(p); }
        }
        /// <summary>WPF HoverIn / HoverOut storyboards: fade in .12s, out .22s.</summary>
        public static void Hover(Visual hv, bool on)
        {
            hv.Transitions = Motion.On ? new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(on ? 120 : 220) } } : null;
            hv.Opacity = on ? 1 : 0;
        }
    }

    /// <summary>
    /// Queue manager: queues on the start side, the selected queue's files (drag to reorder) and its schedule.
    /// Replaces the old scheduler window. Changes apply at once; the system scheduler is synced on close.
    /// </summary>
    public class QueueWindow : QWindow
    {
        static QueueWindow _open;
        public static bool AnyOpen => _open != null;

        DownloadManager M => DownloadManager.Instance;
        readonly ObservableCollection<QueueRow> _queues = new();
        readonly ObservableCollection<QueueFileRow> _files = new();
        readonly Dictionary<DayOfWeek, ToggleButton> _days = new();
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        readonly QueueLayout _lay = new();
        DownloadQueue _q;
        string _filesSig = "";
        bool _loading, _tasksDirty, _sched;

        static readonly IBrush GreenB = new ImmutableSolidColorBrush(Color.Parse("#16A34A")), AmberB = new ImmutableSolidColorBrush(Color.Parse("#F59E0B")), GreyB = new ImmutableSolidColorBrush(Color.Parse("#9CA3AF"));
        static IBrush Tint(IBrush b, byte alpha) { var c = ((ISolidColorBrush)b).Color; return new ImmutableSolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); }

        // ---- named parts (WPF x:Name)
        ColumnDefinition SideCol;
        ListBox QueueList, FilesList;
        Button NewBtn, RenameBtn, DeleteBtn, StartBtn, StopBtn, RemoveBtn, UpBtn, DownBtn;
        TextBlock QName, PillText, SumRight, SumFiles, SumDone, SumActive, SumPending, EmptyText, NextRunText, AfterHint;
        Border Pill, DropLine, TabFiles, TabSched, Ghost;
        Ellipse PillDot;
        ProgressBar QBar;
        ComboBox ParallelBox, RepeatBox, AfterBox;
        Canvas DropLayer;
        Panel FilesPage, SchedPage;
        CheckBox AutoStartCheck, RunClosedCheck, AutoStopCheck;
        TextBox StartBox, StopBox;
        WrapPanel DaysPanel;
        Grid ColHeader;
        TextBlock HeadSize, HeadStatus;

        /// <summary>Opens (or brings forward) the queue manager on a queue; <paramref name="scheduler"/> opens the Schedule tab.</summary>
        public static QueueWindow Open(DownloadQueue q = null, bool scheduler = false)
        {
            if (_open == null)
            {
                _open = new QueueWindow();
                var owner = DefaultOwner();
                if (owner != null) _open.Show(owner); else _open.Show();
            }
            else
            {
                if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
                _open.Activate();
            }
            _open.Select(q ?? DownloadManager.Instance.Queues.FirstOrDefault());
            _open.SelectTab(scheduler);
            return _open;
        }

        QueueWindow()
        {
            Title = Loc.T("QueueManager");
            Width = 960; Height = 640; MinWidth = 640; MinHeight = 460; CanResize = true;
            Content = Build();

            QueueList.ItemsSource = _queues;
            FilesList.ItemsSource = _files;
            ParallelBox.ItemsSource = Enumerable.Range(1, 10).Select(n => new QueueOption { Key = n.ToString(CultureInfo.InvariantCulture), Label = Loc.Num(n) }).ToList();
            RepeatBox.ItemsSource = new[] { QueueRepeat.Once, QueueRepeat.Daily, QueueRepeat.Days }.Select(r => new QueueOption { Key = r.ToString(), Label = Loc.T("rep_" + r) }).ToList();
            AfterBox.ItemsSource = new[] { PostAction.None, PostAction.Exit, PostAction.Sleep, PostAction.Shutdown }.Select(p => new QueueOption { Key = p.ToString(), Label = Loc.T("pa_" + p) }).ToList();
            // Persian week starts on Saturday
            var order = Loc.IsFa
                ? new[] { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                : new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            foreach (var d in order)
            {
                var chip = Chip(Loc.T("day_" + (int)d));
                chip.Tag = d;
                chip.Click += (_, _) => Day_Click();
                _days[d] = chip;
                DaysPanel.Children.Add(chip);
            }

            SyncQueueRows();
            M.QueuesChanged += OnQueuesChanged;
            M.Queues.CollectionChanged += OnQueuesCollection;
            M.Items.CollectionChanged += OnItemsChanged;
            _timer.Tick += (_, _) => RefreshAll();
            _timer.Start();
            PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) FitLayout(); };
            Closed += OnClosed;
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.F2 && FocusManager?.GetFocusedElement() is not TextBox) { Rename_Click(); e.Handled = true; }
            }, RoutingStrategies.Tunnel);
            SelectTab(false);
            FitLayout();
        }

        void OnQueuesChanged() => DownloadManager.Ui(RefreshAll);
        void OnQueuesCollection(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => DownloadManager.Ui(() => { SyncQueueRows(); RefreshAll(); });
        void OnItemsChanged(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => DownloadManager.Ui(() => RefreshFiles());

        void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            M.QueuesChanged -= OnQueuesChanged;
            M.Queues.CollectionChanged -= OnQueuesCollection;
            M.Items.CollectionChanged -= OnItemsChanged;
            foreach (var r in _files) r.Detach();
            _files.Clear();
            CommitTimes(silent: true);
            M.Save();
            if (_tasksDirty) SystemTasks.Sync(M.Queues);
            if (_open == this) _open = null;
        }

        // ================================================================ building (QueueWindow.xaml)
        T Res<T>(T c, AvaloniaProperty p, string key) where T : Control { Dyn.Res(this, c, p, key); return c; }

        static TextBlock Dim(string text = null, double size = 0)
        {
            var t = new TextBlock { Text = text, Classes = { "Dim" } };
            if (size > 0) t.FontSize = size;
            return t;
        }

        Border Line(Thickness t, Control child = null, Thickness? pad = null)
        {
            var b = new Border { BorderThickness = t, Child = child };
            if (pad != null) b.Padding = pad.Value;
            return Res(b, Border.BorderBrushProperty, "BorderBrush");
        }

        Control Build()
        {
            var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            var main = new Grid();
            SideCol = new ColumnDefinition(230, GridUnitType.Pixel);
            main.ColumnDefinitions.Add(SideCol);
            main.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            root.Children.Add(main);

            // ============ queues (start side)
            var side = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
            Res(side, Border.BackgroundProperty, "SidebarBrush"); Res(side, Border.BorderBrushProperty, "BorderBrush");
            var sideDock = new DockPanel();
            var qh = Dim(Loc.T("QueuesHeader"), 12.5); qh.FontWeight = FontWeight.SemiBold; qh.Margin = new Thickness(16, 14, 12, 6);
            DockPanel.SetDock(qh, Dock.Top); sideDock.Children.Add(qh);
            NewBtn = SqButton(true, "plus", "AccentTextBrush", 18, "NewQueue");
            RenameBtn = SqButton(false, "pencil", "TextBrush", 17, "RenameQueue");
            DeleteBtn = SqButton(false, "trash", "ErrorBrush", 17, "DeleteQueue");
            NewBtn.Click += (_, _) => NewQueue_Click();
            RenameBtn.Click += (_, _) => Rename_Click();
            DeleteBtn.Click += (_, _) => Delete_Click();
            var sideBar = Line(new Thickness(0, 1, 0, 0), new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { NewBtn, RenameBtn, DeleteBtn } }, new Thickness(8, 10));
            DockPanel.SetDock(sideBar, Dock.Bottom); sideDock.Children.Add(sideBar);
            QueueList = new ListBox { Padding = new Thickness(0, 2), ItemContainerTheme = QueueItemTheme(), ItemTemplate = new FuncDataTemplate<QueueRow>((_, _) => new QueueRowView(), true) };
            ScrollViewer.SetHorizontalScrollBarVisibility(QueueList, ScrollBarVisibility.Disabled);
            QueueList.SelectionChanged += (_, _) => { if (QueueList.SelectedItem is QueueRow r) ApplyQueue(r.Queue); };
            QueueList.DoubleTapped += (_, e) => { if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) != null) Rename_Click(); };
            sideDock.Children.Add(QueueList);
            side.Child = sideDock;
            main.Children.Add(side);

            // ============ selected queue
            var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            Grid.SetColumn(right, 1);
            Res(right, Panel.BackgroundProperty, "SurfaceBrush");
            main.Children.Add(right);

            var head = new StackPanel { Margin = new Thickness(20, 14, 20, 6) };
            QName = new TextBlock { FontSize = 17, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
            PillDot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            PillText = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 2, 11, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { PillDot, PillText } } };
            head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { QName, Pill } });
            var sums = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            SumRight = Dim(null, 12.5); DockPanel.SetDock(SumRight, Dock.Right); sums.Children.Add(SumRight);
            TextBlock S() => new TextBlock { Classes = { "Dim" }, FontSize = 12.5, Margin = new Thickness(0, 0, 16, 0) };
            SumFiles = S(); SumDone = S(); SumActive = S(); SumPending = S();
            var sumLeft = new WrapPanel { Children = { SumFiles, SumDone, SumActive, SumPending } };
            DockPanel.SetDock(sumLeft, Dock.Left); sums.Children.Add(sumLeft);
            head.Children.Add(sums);
            QBar = new ProgressBar { Height = 8, Margin = new Thickness(1, 0), Maximum = 100, Background = Brushes.Transparent };
            Res(QBar, ProgressBar.ForegroundProperty, "SuccessBrush");
            head.Children.Add(Track(10, 5, QBar, new Thickness(0, 8, 0, 0)));
            right.Children.Add(head);

            // tabs
            var tabsDock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetRow(tabsDock, 1);
            TabFiles = TopTab(Loc.T("QueueFiles"), () => SelectTab(false));
            TabSched = TopTab(Loc.T("QueueSchedule"), () => SelectTab(true));
            var strip = Line(new Thickness(0, 0, 0, 1), new StackPanel { Orientation = Orientation.Horizontal, Children = { TabFiles, TabSched } }, new Thickness(20, 0));
            DockPanel.SetDock(strip, Dock.Top); tabsDock.Children.Add(strip);
            FilesPage = BuildFiles();
            SchedPage = BuildSchedule();
            tabsDock.Children.Add(new Panel { Children = { FilesPage, SchedPage } });
            right.Children.Add(tabsDock);

            // footer
            var close = new Button { Content = Loc.T("Close"), MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
            close.Click += (_, _) => Close();
            var foot = Line(new Thickness(0, 1, 0, 0), close, new Thickness(16, 10));
            Grid.SetRow(foot, 1);
            root.Children.Add(foot);
            return root;
        }

        /// <summary>A 1px-bordered rounded track with a thin bar inside (queue entry 5px, header 10px).</summary>
        Grid Track(double height, double radius, ProgressBar bar, Thickness margin)
        {
            var bg = new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1) };
            Res(bg, Border.BackgroundProperty, "Surface2Brush"); Res(bg, Border.BorderBrushProperty, "BorderBrush");
            bar.FlowDirection = FlowDirection.LeftToRight == Ui.Flow ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
            return new Grid { Height = height, Margin = margin, Children = { bg, bar } };
        }

        Button SqButton(bool primary, string icon, string brush, double size, string tip)
        {
            var iv = new IconView { Kind = icon, Width = size, Height = size };
            Res(iv, IconView.BrushProperty, brush);
            var b = new Button { Width = 34, Height = 34, Padding = new Thickness(0), Margin = new Thickness(4, 0), Content = iv };
            if (primary) b.Classes.Add("PrimaryBtn");
            ToolTip.SetTip(b, Loc.T(tip));
            return b;
        }

        Button ActBtn(bool primary, string glyph, string text, Action click, string tip = null)
        {
            var b = new Button { Padding = primary ? new Thickness(14, 5) : new Thickness(12, 5), FontSize = 12.5, Margin = new Thickness(0, 0, 6, 0), MinHeight = 32 };
            if (primary) b.Classes.Add("PrimaryBtn");
            var g = new Glyph { Code = glyph, Size = 12, VerticalAlignment = VerticalAlignment.Center };
            if (primary) Res(g, Glyph.ForegroundProperty, "AccentTextBrush");
            if (text == null) { b.Padding = new Thickness(11, 5); b.Content = g; }
            else { g.Margin = new Thickness(0, 0, 7, 0); b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { g, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } }; }
            if (tip != null) ToolTip.SetTip(b, tip);
            b.Click += (_, _) => click();
            return b;
        }

        /// <summary>WPF TopTab: padding 16,7, radius 7,7,0,0; selected = Surface + border + SemiBold, hover = Text.</summary>
        Border TopTab(string header, Action select)
        {
            var tb = new TextBlock { Text = header, TextTrimming = TextTrimming.None };
            var bd = new Border { Padding = new Thickness(16, 7), Margin = new Thickness(0, 0, 2, -1), CornerRadius = new CornerRadius(7, 7, 0, 0), BorderThickness = new Thickness(1, 1, 1, 0),
                BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Child = tb };
            bd.PointerPressed += (_, e) => { if (e.GetCurrentPoint(bd).Properties.IsLeftButtonPressed) select(); };
            bd.PropertyChanged += (_, e) => { if (e.Property == IsPointerOverProperty) StyleTab(bd); };
            return bd;
        }

        void StyleTab(Border bd)
        {
            bool sel = (bd == TabSched) == _sched;
            var tb = (TextBlock)bd.Child;
            if (sel)
            {
                Dyn.Res(this, bd, Border.BackgroundProperty, "SurfaceBrush");
                Dyn.Res(this, bd, Border.BorderBrushProperty, "BorderBrush");
                tb.FontWeight = FontWeight.SemiBold;
            }
            else
            {
                Dyn.Val(bd, Border.BackgroundProperty, Brushes.Transparent);
                Dyn.Val(bd, Border.BorderBrushProperty, Brushes.Transparent);
                tb.FontWeight = FontWeight.Normal;
            }
            Dyn.Res(this, tb, TextBlock.ForegroundProperty, sel || bd.IsPointerOver ? "TextBrush" : "TextDimBrush");
        }

        void SelectTab(bool sched)
        {
            bool changed = _sched != sched || !(FilesPage.IsVisible ^ SchedPage.IsVisible);
            _sched = sched;
            FilesPage.IsVisible = !sched;
            SchedPage.IsVisible = sched;
            StyleTab(TabFiles); StyleTab(TabSched);
            if (changed) Ui.FadeIn(sched ? SchedPage : FilesPage, 160);
        }

        /// <summary>WPF Chip: radius 14, padding 12,4; accent when checked, accent border on hover, .45 when disabled.</summary>
        ToggleButton Chip(string text)
        {
            var t = new ToggleButton { Content = text, Cursor = new Cursor(StandardCursorType.Hand), Margin = new Thickness(0, 0, 6, 6), FontSize = 12, Focusable = true };
            t.Theme = new ControlTheme(typeof(ToggleButton));
            Border bd = null;
            t.Template = new FuncControlTemplate<ToggleButton>((c, ns) =>
            {
                var cp = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                cp[!ContentPresenter.ContentProperty] = c[!ContentControl.ContentProperty];
                bd = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 4), BorderThickness = new Thickness(1), Child = cp };
                return bd;
            });
            void Sync()
            {
                if (bd == null) return;
                bool on = t.IsChecked == true;
                Dyn.Res(this, bd, Border.BackgroundProperty, on ? "AccentBrush" : "SurfaceBrush");
                Dyn.Res(this, bd, Border.BorderBrushProperty, on || t.IsPointerOver ? "AccentBrush" : "BorderBrush");
                Dyn.Res(this, t, TemplatedControl.ForegroundProperty, on ? "AccentTextBrush" : "TextBrush");
                t.Opacity = t.IsEffectivelyEnabled ? 1 : 0.45;
            }
            t.TemplateApplied += (_, _) => Sync();
            t.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToggleButton.IsCheckedProperty || e.Property == IsPointerOverProperty || e.Property == IsEffectivelyEnabledProperty) Sync();
            };
            return t;
        }

        /// <summary>WPF QueueItem: margin 8,2; hover fade (.12 / .22s) and soft accent selection, radius 8, padding 10,8.</summary>
        ControlTheme QueueItemTheme()
        {
            return new ControlTheme(typeof(ListBoxItem))
            {
                Setters =
                {
                    new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)),
                    new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                    new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((item, ns) =>
                    {
                        Dyn.Res(this, item, TemplatedControl.ForegroundProperty, "TextBrush");
                        var hv = new Border { CornerRadius = new CornerRadius(8), Opacity = 0 };
                        Dyn.Res(this, hv, Border.BackgroundProperty, "HoverBrush");
                        var cp = new ContentPresenter { Name = "PART_ContentPresenter", HorizontalContentAlignment = HorizontalAlignment.Stretch };
                        cp[!ContentPresenter.ContentProperty] = item[!ContentControl.ContentProperty];
                        cp[!ContentPresenter.ContentTemplateProperty] = item[!ContentControl.ContentTemplateProperty];
                        var bd = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8), Background = Brushes.Transparent, Child = cp };
                        void Sel() { if (item.IsSelected) Dyn.Res(this, bd, Border.BackgroundProperty, "AccentSoftBrush"); else Dyn.Val(bd, Border.BackgroundProperty, Brushes.Transparent); }
                        item.PropertyChanged += (_, e) =>
                        {
                            if (e.Property == IsPointerOverProperty) Dyn.Hover(hv, item.IsPointerOver);
                            else if (e.Property == ListBoxItem.IsSelectedProperty) Sel();
                        };
                        Sel();
                        return new Panel { Margin = new Thickness(8, 2), Background = Brushes.Transparent, Children = { hv, bd } };
                    }))
                }
            };
        }

        /// <summary>WPF FileRow: 34px, bottom border; hover / soft accent selection; 0.35 opacity while dragged.</summary>
        ControlTheme FileRowTheme()
        {
            return new ControlTheme(typeof(ListBoxItem))
            {
                Setters =
                {
                    new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                    new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((item, ns) =>
                    {
                        Dyn.Res(this, item, TemplatedControl.ForegroundProperty, "TextBrush");
                        var cp = new ContentPresenter { Name = "PART_ContentPresenter", VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                        cp[!ContentPresenter.ContentProperty] = item[!ContentControl.ContentProperty];
                        cp[!ContentPresenter.ContentTemplateProperty] = item[!ContentControl.ContentTemplateProperty];
                        var bd = new Border { Height = 34, BorderThickness = new Thickness(0, 0, 0, 1), Background = Brushes.Transparent, Child = cp };
                        Dyn.Res(this, bd, Border.BorderBrushProperty, "BorderBrush");
                        void Sync()
                        {
                            if (item.IsSelected) Dyn.Res(this, bd, Border.BackgroundProperty, "AccentSoftBrush");
                            else if (item.IsPointerOver && !_dragActive) Dyn.Res(this, bd, Border.BackgroundProperty, "HoverBrush");
                            else Dyn.Val(bd, Border.BackgroundProperty, Brushes.Transparent);
                        }
                        item.PropertyChanged += (_, e) => { if (e.Property == IsPointerOverProperty || e.Property == ListBoxItem.IsSelectedProperty) Sync(); };
                        Sync();
                        return bd;
                    }))
                }
            };
        }

        Panel BuildFiles()
        {
            var dock = new DockPanel();
            StartBtn = ActBtn(true, "\uE768", Loc.T("StartQueue"), Start_Click);
            StopBtn = ActBtn(false, "\uE71A", Loc.T("StopQueue"), Stop_Click);
            var sep = new Border { Width = 1, Height = 20, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            Res(sep, Border.BackgroundProperty, "BorderBrush");
            var add = ActBtn(false, "\uE710", Loc.T("AddDownload"), AddDownload_Click);
            RemoveBtn = ActBtn(false, "\uE738", Loc.T("RemoveFromQueue"), RemoveFromQueue_Click);
            UpBtn = ActBtn(false, "\uE70E", null, () => Move(-1), Loc.T("MoveUp"));
            DownBtn = ActBtn(false, "\uE70D", null, () => Move(1), Loc.T("MoveDown"));
            var bar = Line(new Thickness(0, 0, 0, 1), new WrapPanel { Children = { StartBtn, StopBtn, sep, add, RemoveBtn, UpBtn, DownBtn } }, new Thickness(20, 9, 14, 9));
            DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);

            var bottom = new DockPanel { LastChildFill = false };
            var maxLbl = new TextBlock { Text = Loc.T("MaxSimultaneous"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(maxLbl, Dock.Left); bottom.Children.Add(maxLbl);
            ParallelBox = new ComboBox { Width = 70, HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemTemplate = new FuncDataTemplate<QueueOption>((o, _) => OptText(o), false) };
            ParallelBox.SelectionChanged += (_, _) => Parallel_Changed();
            DockPanel.SetDock(ParallelBox, Dock.Left); bottom.Children.Add(ParallelBox);
            var hint = Dim(Loc.T("DragHint"), 12); hint.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(hint, Dock.Right); bottom.Children.Add(hint);
            var foot = Line(new Thickness(0, 1, 0, 0), bottom, new Thickness(20, 8));
            DockPanel.SetDock(foot, Dock.Bottom); dock.Children.Add(foot);

            var grid = new Grid { Margin = new Thickness(10, 0), RowDefinitions = new RowDefinitions("Auto,*") };
            // column header
            ColHeader = new Grid { Margin = new Thickness(0, 0, 10, 0), ColumnDefinitions = new ColumnDefinitions("30,34,*,Auto,Auto") };
            var hNum = Dim("#"); hNum.HorizontalAlignment = HorizontalAlignment.Center; hNum.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(hNum, 1);
            var hName = Dim(Loc.T("ColName")); hName.VerticalAlignment = VerticalAlignment.Center; hName.Margin = new Thickness(4, 0, 0, 0); Grid.SetColumn(hName, 2);
            HeadSize = Dim(Loc.T("ColSize")); HeadSize.VerticalAlignment = VerticalAlignment.Center; HeadSize.Margin = new Thickness(0, 0, 10, 0); Grid.SetColumn(HeadSize, 3);
            HeadStatus = Dim(Loc.T("ColStatus")); HeadStatus.VerticalAlignment = VerticalAlignment.Center; HeadStatus.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(HeadStatus, 4);
            ColHeader.Children.AddRange(new Control[] { hNum, hName, HeadSize, HeadStatus });
            var headBd = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Height = 32, Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(6, 6, 0, 0), Child = ColHeader };
            Res(headBd, Border.BorderBrushProperty, "BorderBrush"); Res(headBd, Border.BackgroundProperty, "Surface2Brush");
            grid.Children.Add(headBd);

            FilesList = new ListBox { SelectionMode = SelectionMode.Multiple, ItemContainerTheme = FileRowTheme(),
                ItemTemplate = new FuncDataTemplate<QueueFileRow>((_, _) => new FileRowView(_lay), true) };
            ScrollViewer.SetHorizontalScrollBarVisibility(FilesList, ScrollBarVisibility.Disabled);
            Grid.SetRow(FilesList, 1);
            FilesList.SelectionChanged += (_, _) => UpdateFileButtons();
            FilesList.DoubleTapped += Files_DoubleClick;
            FilesList.AddHandler(KeyDownEvent, Files_KeyDown, RoutingStrategies.Tunnel);
            FilesList.AddHandler(PointerPressedEvent, Files_PointerPressed, RoutingStrategies.Tunnel, true);
            FilesList.AddHandler(PointerMovedEvent, Files_PointerMoved, RoutingStrategies.Tunnel, true);
            FilesList.AddHandler(PointerReleasedEvent, Files_PointerReleased, RoutingStrategies.Tunnel, true);
            FilesList.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(false), RoutingStrategies.Bubble, true);
            grid.Children.Add(FilesList);

            DropLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            Grid.SetRow(DropLayer, 1);
            DropLine = new Border { Height = 30, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), IsVisible = false };
            Res(DropLine, Border.BorderBrushProperty, "AccentBrush"); Res(DropLine, Border.BackgroundProperty, "AccentFaintBrush");
            DropLayer.Children.Add(DropLine);
            grid.Children.Add(DropLayer);

            EmptyText = new TextBlock { Classes = { "Dim" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), IsVisible = false, IsHitTestVisible = false };
            Grid.SetRow(EmptyText, 1);
            grid.Children.Add(EmptyText);
            dock.Children.Add(grid);
            _lay.Changed += ApplyHeaderLayout;
            ApplyHeaderLayout();
            return new Panel { Children = { dock } };
        }

        void ApplyHeaderLayout()
        {
            HeadSize.Width = _lay.SizeW; HeadSize.IsVisible = _lay.SizeVis;
            HeadStatus.Width = _lay.StatusW;
        }

        Panel BuildSchedule()
        {
            var sp = new StackPanel { Margin = new Thickness(20, 12, 20, 16) };

            // auto start
            AutoStartCheck = new CheckBox { Margin = new Thickness(0, 0, 0, 10), Content = new TextBlock { Text = Loc.T("AutoStart"), FontWeight = FontWeight.SemiBold } };
            AutoStartCheck.Click += (_, _) => Sched_Changed();
            StartBox = TimeBox();
            RepeatBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            RepeatBox.SelectionChanged += (_, _) => Repeat_Changed();
            DaysPanel = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            NextRunText = new TextBlock { Classes = { "Dim" }, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            RunClosedCheck = new CheckBox { Classes = { "Tick" }, VerticalAlignment = VerticalAlignment.Center };
            RunClosedCheck.Click += (_, _) => Sched_Changed();
            var rcl = new TextBlock { Text = Loc.T("RunWhenClosed"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand), TextWrapping = TextWrapping.Wrap };
            rcl.PointerReleased += (_, _) => RunClosedLabel_Click();
            var startInner = new StackPanel
            {
                Children =
                {
                    TwoCols(new StackPanel { Children = { QWindow.L("StartTimeLbl"), StartBox } }, new StackPanel { Children = { QWindow.L("RepeatLbl"), RepeatBox } }),
                    DaysPanel, NextRunText,
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), Children = { RunClosedCheck, rcl } }
                }
            };
            AutoStartCheck.IsCheckedChanged += (_, _) => startInner.IsEnabled = AutoStartCheck.IsChecked == true; startInner.IsEnabled = false;
            sp.Children.Add(new Border { Classes = { "Card" }, Padding = new Thickness(16, 12), Child = new StackPanel { Children = { AutoStartCheck, startInner } } });

            // auto stop
            AutoStopCheck = new CheckBox { Margin = new Thickness(0, 0, 0, 10), Content = new TextBlock { Text = Loc.T("AutoStop"), FontWeight = FontWeight.SemiBold } };
            AutoStopCheck.Click += (_, _) => Sched_Changed();
            StopBox = TimeBox();
            AfterBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AfterBox.SelectionChanged += (_, _) => After_Changed();
            var stopCol = new StackPanel { Children = { QWindow.L("StopTimeLbl"), StopBox } };
            AutoStopCheck.IsCheckedChanged += (_, _) => stopCol.IsEnabled = AutoStopCheck.IsChecked == true; stopCol.IsEnabled = false;
            AfterHint = new TextBlock { Classes = { "Dim" }, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Text = Loc.T("AfterHint") };
            sp.Children.Add(new Border { Classes = { "Card" }, Padding = new Thickness(16, 12), Margin = new Thickness(0, 12, 0, 0),
                Child = new StackPanel { Children = { AutoStopCheck, TwoCols(stopCol, new StackPanel { Children = { QWindow.L("AfterQueueDone"), AfterBox } }), AfterHint } } });

            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sp };
            return new Panel { Children = { sv } };
        }

        static Grid TwoCols(Control a, Control b)
        {
            var g = new FillGrid { MaxWidth = 540, HorizontalAlignment = HorizontalAlignment.Left };
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 150 });
            g.ColumnDefinitions.Add(new ColumnDefinition(14, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 170 });
            Grid.SetColumn(b, 2);
            g.Children.Add(a); g.Children.Add(b);
            return g;
        }

        /// <summary>A lone Persian digit measures 0 wide through the Inter → Vazirmatn fallback in Avalonia; give it Vazirmatn directly.</summary>
        static TextBlock OptText(QueueOption o)
        {
            var t = new TextBlock { Text = o?.Label, TextTrimming = TextTrimming.None, FlowDirection = FlowDirection.LeftToRight };
            if (Loc.IsFa) { t.FontFamily = Ui.VazirFont; t.TextAlignment = TextAlignment.Right; }
            return t;
        }

        /// <summary>WPF resolves star columns against the (MaxWidth-capped) constraint even when left-aligned; do the same.</summary>
        sealed class FillGrid : Grid
        {
            protected override Size MeasureOverride(Size a)
            {
                var s = base.MeasureOverride(a);
                return double.IsInfinity(a.Width) ? s : s.WithWidth(Math.Max(s.Width, a.Width));
            }
        }

        TextBox TimeBox()
        {
            var t = new TextBox { FlowDirection = FlowDirection.LeftToRight, MaxLength = 5, PlaceholderText = "HH:MM" };
            t.LostFocus += (_, _) => CommitTimes();
            t.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitTimes(); e.Handled = true; } };
            return t;
        }

        // ================================================================ layout
        void FitLayout()
        {
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            SideCol.Width = new GridLength(w < 760 ? 172 : w < 900 ? 200 : 230);
            _lay.StatusW = w < 760 ? 150 : 210;
            _lay.SizeVis = w >= 700;
            QName.MaxWidth = Math.Max(160, w - SideCol.Width.Value - 260);
        }

        // ================================================================ queue list
        void SyncQueueRows()
        {
            foreach (var r in _queues.Where(r => !M.Queues.Contains(r.Queue)).ToList()) _queues.Remove(r);
            for (int i = 0; i < M.Queues.Count; i++)
            {
                var q = M.Queues[i];
                var row = _queues.FirstOrDefault(r => r.Queue == q);
                if (row == null) _queues.Insert(Math.Min(i, _queues.Count), new QueueRow(q));
                else if (_queues.IndexOf(row) != i) _queues.Move(_queues.IndexOf(row), Math.Min(i, _queues.Count - 1));
            }
            if (_q != null && !M.Queues.Contains(_q)) Select(M.Queues.FirstOrDefault());
        }

        void Select(DownloadQueue q)
        {
            if (q == null) return;
            var row = _queues.FirstOrDefault(r => r.Queue == q);
            if (row != null && QueueList.SelectedItem != row) QueueList.SelectedItem = row;
            else if (row != null && _q != q) ApplyQueue(q);
            if (row != null) QueueList.ScrollIntoView(row);
        }

        void ApplyQueue(DownloadQueue q)
        {
            CommitTimes(silent: true);
            _q = q;
            _filesSig = null;
            LoadSchedule();
            RefreshAll();
            Ui.FadeIn(FilesList, 160);
        }

        enum QState { Running, Scheduled, Stopped }
        static QState StateOf(DownloadQueue q) => q.Running ? QState.Running : (q.ScheduleEnabled && q.NextStart(DateTime.Now) != null ? QState.Scheduled : QState.Stopped);

        static (long done, long total, double pct) Bytes(List<DownloadItem> items)
        {
            long done = 0, total = 0;
            foreach (var i in items)
            {
                if (i.TotalSize > 0) { total += i.TotalSize; done += i.Status == DownloadStatus.Completed ? i.TotalSize : Math.Min(i.Downloaded, i.TotalSize); }
            }
            double pct;
            if (total > 0) pct = done * 100.0 / total;
            else pct = items.Count == 0 ? 0 : items.Count(i => i.Status == DownloadStatus.Completed) * 100.0 / items.Count;
            return (done, total, Math.Clamp(pct, 0, 100));
        }

        void RefreshAll()
        {
            foreach (var r in _queues)
            {
                var q = r.Queue;
                var items = M.QueueItems(q.Id);
                int pending = items.Count(i => i.Status != DownloadStatus.Completed);
                var st = StateOf(q);
                r.Name = q.Name;
                r.Dot = st == QState.Running ? GreenB : st == QState.Scheduled ? AmberB : GreyB;
                string pend = Loc.F("q_Pending", Loc.Num(pending));
                r.Sub = items.Count == 0 && st != QState.Scheduled ? Loc.T("q_Empty")
                    : st == QState.Running ? Loc.T("q_Running") + " · " + pend
                    : st == QState.Scheduled ? Loc.F("q_SchedAt", Loc.Digits(q.StartTime.ToString(@"hh\:mm"))) + " · " + pend
                    : Loc.T("q_Stopped") + " · " + pend;
                r.Progress = Bytes(items).pct;
            }
            RefreshHeader();
            RefreshFiles();
        }

        void RefreshHeader()
        {
            if (_q == null) return;
            var items = M.QueueItems(_q.Id);
            int total = items.Count, done = items.Count(i => i.Status == DownloadStatus.Completed), active = items.Count(i => i.IsActive);
            int pending = total - done - active;
            QName.Text = _q.Name;
            var st = StateOf(_q);
            var col = st == QState.Running ? GreenB : st == QState.Scheduled ? AmberB : GreyB;
            Pill.Background = Tint(col, 0x22);
            PillDot.Fill = col;
            PillText.Foreground = col;
            PillText.Text = Loc.T(st == QState.Running ? "q_Running" : st == QState.Scheduled ? "q_Scheduled" : "q_Stopped");
            SumFiles.Text = Loc.F("q_Files", Loc.Num(total));
            SumDone.Text = Loc.F("q_Completed", Loc.Num(done));
            SumActive.Text = Loc.F("q_Downloading", Loc.Num(active));
            SumPending.Text = Loc.F("q_Pending", Loc.Num(Math.Max(0, pending)));
            var (bd, bt, pct) = Bytes(items);
            var parts = new List<string>();
            // bytes stay left-to-right inside Persian text
            if (bt > 0) parts.Add("\u2066" + Util.FormatSize(bd) + " / " + Util.FormatSize(bt) + "\u2069");
            parts.Add(Loc.Digits($"{pct:0}%"));
            long speed = items.Where(i => i.IsActive).Sum(i => i.Speed);
            long left = items.Where(i => i.Status != DownloadStatus.Completed && i.TotalSize > 0).Sum(i => Math.Max(0, i.TotalSize - i.Downloaded));
            if (_q.Running && speed > 0 && left > 0) parts.Add(Loc.F("q_About", ShortTime(TimeSpan.FromSeconds(left / (double)speed))));
            SumRight.Text = string.Join(" · ", parts);
            Ui.SetSmoothValue(QBar, pct);
            StartBtn.IsEnabled = !_q.Running && items.Any(i => i.Status != DownloadStatus.Completed);
            StopBtn.IsEnabled = _q.Running || items.Any(i => i.IsActive || i.Status == DownloadStatus.Queued);
            DeleteBtn.IsEnabled = _q.Id != "main";
            if (!ParallelBox.IsDropDownOpen)
            {
                _loading = true;
                ParallelBox.SelectedIndex = Math.Clamp(_q.MaxParallel, 1, 10) - 1;
                _loading = false;
            }
        }

        static string ShortTime(TimeSpan t)
        {
            if (t.TotalDays >= 99) return "∞";
            string s;
            if (t.TotalHours >= 1) s = Loc.F("t_h", (int)t.TotalHours) + (t.Minutes > 0 ? (Loc.IsFa ? " و " : " ") + Loc.F("t_m", t.Minutes) : "");
            else if (t.TotalMinutes >= 1) s = Loc.F("t_m", (int)Math.Ceiling(t.TotalMinutes));
            else s = Loc.F("t_s", Math.Max(1, (int)t.TotalSeconds));
            return Loc.Digits(s);
        }

        // ================================================================ files
        void RefreshFiles()
        {
            if (_q == null) return;
            var items = M.QueueItems(_q.Id);
            var sig = _q.Id + "|" + string.Join(",", items.Select(i => i.Id));
            if (sig != _filesSig)
            {
                _filesSig = sig;
                var selIds = FilesList.SelectedItems?.OfType<QueueFileRow>().Select(r => r.Item.Id).ToHashSet() ?? new HashSet<string>();
                var old = _files.ToDictionary(r => r.Item.Id);
                var keep = new List<QueueFileRow>();
                for (int k = 0; k < items.Count; k++)
                {
                    if (old.TryGetValue(items[k].Id, out var r)) { r.Index = k + 1; keep.Add(r); old.Remove(items[k].Id); }
                    else keep.Add(new QueueFileRow(items[k], k + 1));
                }
                foreach (var gone in old.Values) gone.Detach();
                // rebuild in place: keeps the list's scroll position
                for (int k = 0; k < keep.Count; k++)
                {
                    int at = _files.IndexOf(keep[k]);
                    if (at < 0) _files.Insert(k, keep[k]);
                    else if (at != k) _files.Move(at, k);
                }
                while (_files.Count > keep.Count) _files.RemoveAt(_files.Count - 1);
                if (FilesList.SelectedItems != null)
                    foreach (var r in _files.Where(r => selIds.Contains(r.Item.Id) && !FilesList.SelectedItems.Contains(r)).ToList()) FilesList.SelectedItems.Add(r);
            }
            EmptyText.Text = Loc.T("q_Empty");
            EmptyText.IsVisible = _files.Count == 0;
            UpdateFileButtons();
        }

        void UpdateFileButtons()
        {
            var sel = FilesList.SelectedItem as QueueFileRow;
            RemoveBtn.IsEnabled = FilesList.SelectedItems?.Count > 0;
            UpBtn.IsEnabled = sel != null && _files.IndexOf(sel) > 0;
            DownBtn.IsEnabled = sel != null && _files.IndexOf(sel) < _files.Count - 1;
        }

        void Start_Click() { if (_q != null) { M.StartQueue(_q); RefreshAll(); } }
        void Stop_Click() { if (_q != null) { M.StopQueue(_q); RefreshAll(); } }

        void Parallel_Changed()
        {
            if (_loading || _q == null || ParallelBox.SelectedItem is not QueueOption o) return;
            _q.MaxParallel = int.Parse(o.Key, CultureInfo.InvariantCulture);
            M.NotifyQueues();
        }

        async void AddDownload_Click()
        {
            if (_q == null) return;
            var q = _q;
            var picker = new PickDownloadsWindow(q);
            await picker.ShowAndWait(this);
            if (picker.Result && picker.Picked.Count > 0)
            {
                M.AddToQueue(picker.Picked, q);
                RefreshAll();
            }
            else if (picker.WantsNew)
            {
                AddUrlWindow.Open(new DownloadItem { Url = "", QueueId = q.Id });
            }
        }

        void RemoveFromQueue_Click()
        {
            var sel = FilesList.SelectedItems?.OfType<QueueFileRow>().Select(r => r.Item).ToList();
            if (sel == null || sel.Count == 0) return;
            M.RemoveFromQueue(sel);
            RefreshAll();
        }

        void Move(int dir)
        {
            if (FilesList.SelectedItem is not QueueFileRow r) return;
            int idx = _files.IndexOf(r), target = idx + dir;
            if (target < 0 || target >= _files.Count) return;
            M.MoveInQueue(r.Item, target);
            RefreshFiles();
            FilesList.SelectedItems?.Clear();
            FilesList.SelectedItem = r;
            FilesList.ScrollIntoView(r);
        }

        void Files_KeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0 || (e.KeyModifiers & KeyModifiers.Meta) != 0;
            if (e.Key == Key.Delete) { RemoveFromQueue_Click(); e.Handled = true; }
            else if (ctrl && e.Key == Key.Up) { Move(-1); e.Handled = true; }
            else if (ctrl && e.Key == Key.Down) { Move(1); e.Handled = true; }
        }

        void Files_DoubleClick(object sender, TappedEventArgs e)
        {
            if ((e.Source as StyledElement)?.DataContext is not QueueFileRow r) return;
            var i = r.Item;
            if (i.Status == DownloadStatus.Completed && System.IO.File.Exists(i.FullPath)) Util.OpenShell(i.FullPath);
            else ProgressWindow.ShowFor(i);
        }

        // ================================================================ drag & drop reorder (in-window, like WPF's DoDragDrop inside the list)
        Point _downAt;
        QueueFileRow _downRow, _dragRow;
        IPointer _dragPointer;
        int _dropIndex = -1;
        bool _dragActive;

        void Files_PointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed) { _downRow = null; return; }
            var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
            _downRow = item?.DataContext as QueueFileRow;
            _downAt = e.GetPosition(FilesList);
        }

        void Files_PointerMoved(object sender, PointerEventArgs e)
        {
            var p = e.GetPosition(FilesList);
            if (_dragActive) { DragOver(p.Y); e.Handled = true; return; }
            if (_downRow == null || !e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed) return;
            if (Math.Abs(p.Y - _downAt.Y) < 4 && Math.Abs(p.X - _downAt.X) < 4) return;
            var row = _downRow; _downRow = null;
            FilesList.SelectedItems?.Clear();
            FilesList.SelectedItem = row;
            _dragRow = row;
            _dragActive = true;
            row.Dragging = true;
            _dragPointer = e.Pointer;
            e.Pointer.Capture(FilesList);
            ShowGhost(row);
            DragOver(p.Y);
            e.Handled = true;
        }

        void Files_PointerReleased(object sender, PointerReleasedEventArgs e)
        {
            _downRow = null;
            if (_dragActive) { EndDrag(true); e.Handled = true; }
        }

        void EndDrag(bool drop)
        {
            if (!_dragActive) return;
            _dragActive = false;
            var row = _dragRow; _dragRow = null;
            int to = _dropIndex;
            var ptr = _dragPointer; _dragPointer = null;
            HideDrop();
            if (Ghost != null) { DropLayer.Children.Remove(Ghost); Ghost = null; }
            if (row == null) return;
            row.Dragging = false;
            if (ptr?.Captured == FilesList) ptr.Capture(null);
            if (!drop) return;
            int from = _files.IndexOf(row);
            if (from < 0 || to < 0) return;
            if (to > from) to--;
            if (to == from) return;
            M.MoveInQueue(row.Item, to);
            RefreshFiles();
            FilesList.SelectedItem = row;
        }

        void ShowGhost(QueueFileRow row)
        {
            var view = new FileRowView(_lay) { DataContext = row, Ghost = true, VerticalAlignment = VerticalAlignment.Center };
            Ghost = new Border
            {
                Child = view, Height = 34, Width = Math.Max(100, FilesList.Bounds.Width - 24), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6),
                BoxShadow = BoxShadows.Parse("0 4 16 0 #40000000"), IsHitTestVisible = false
            };
            Res(Ghost, Border.BackgroundProperty, "SurfaceBrush"); Res(Ghost, Border.BorderBrushProperty, "AccentBrush");
            Canvas.SetLeft(Ghost, 8);
            Canvas.SetTop(Ghost, _downAt.Y - 17);
            DropLayer.Children.Add(Ghost);
        }

        void DragOver(double y)
        {
            if (Ghost != null) Canvas.SetTop(Ghost, Math.Clamp(y - 17, -10, Math.Max(0, FilesList.Bounds.Height - 24)));
            AutoScroll(y);
            // find the gap the pointer is over
            int index = _files.Count; double lineY = -1, lastBottom = 0;
            for (int k = 0; k < _files.Count; k++)
            {
                if (FilesList.ContainerFromIndex(k) is not Control c || !c.IsVisible) continue;
                var pt = c.TranslatePoint(new Point(0, 0), FilesList);
                if (pt == null) continue;
                var top = pt.Value.Y;
                lastBottom = top + c.Bounds.Height;
                if (y < top + c.Bounds.Height / 2) { index = k; lineY = top; break; }
            }
            if (lineY < 0) lineY = lastBottom;
            _dropIndex = index;
            int from = _dragRow == null ? -1 : _files.IndexOf(_dragRow);
            bool noMove = from >= 0 && (index == from || index == from + 1);
            if (noMove) { DropLine.IsVisible = false; return; }
            var inLayer = FilesList.TranslatePoint(new Point(0, lineY), DropLayer)?.Y ?? lineY;
            DropLine.Width = Math.Max(0, DropLayer.Bounds.Width - 4);
            DropLine.Height = 6;
            Canvas.SetLeft(DropLine, 2);
            Canvas.SetTop(DropLine, Math.Max(0, inLayer - 3));
            DropLine.IsVisible = true;
        }

        void AutoScroll(double y)
        {
            var sv = FilesList.Scroll as ScrollViewer ?? FilesList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (sv == null) return;
            if (y < 24) sv.Offset = new Vector(sv.Offset.X, Math.Max(0, sv.Offset.Y - 8));
            else if (y > FilesList.Bounds.Height - 24) sv.Offset = new Vector(sv.Offset.X, sv.Offset.Y + 8);
        }

        void HideDrop() { DropLine.IsVisible = false; _dropIndex = -1; }

        // ================================================================ queue buttons
        async void NewQueue_Click()
        {
            var name = await Dialog.Prompt(Loc.T("NewQueue"), Loc.T("QueueName"), M.UniqueQueueName(), owner: this);
            if (string.IsNullOrWhiteSpace(name)) return;
            var q = M.NewQueue(name);
            SyncQueueRows();
            Select(q);
            SelectTab(false);
        }

        async void Rename_Click()
        {
            if (_q == null) return;
            var q = _q;
            var name = await Dialog.Prompt(Loc.T("RenameQueue"), Loc.T("QueueName"), q.Name, owner: this);
            if (string.IsNullOrWhiteSpace(name)) return;
            q.Name = name.Trim();
            _tasksDirty = true;   // the task's description carries the name
            M.NotifyQueues();
        }

        async void Delete_Click()
        {
            if (_q == null) return;
            if (_q.Id == "main") { await Dialog.Info(Loc.T("CantDeleteMain"), owner: this); return; }
            var q = _q;
            if (!await Dialog.Confirm(Loc.F("DeleteQueueConfirm", q.Name), owner: this)) return;
            int idx = M.Queues.IndexOf(q);
            M.DeleteQueue(q);
            SyncQueueRows();
            if (M.Queues.Count > 0) Select(M.Queues[Math.Clamp(idx - 1, 0, M.Queues.Count - 1)]);
        }

        // ================================================================ schedule
        void LoadSchedule()
        {
            if (_q == null) return;
            _loading = true;
            AutoStartCheck.IsChecked = _q.ScheduleEnabled;
            StartBox.Text = _q.StartTime.ToString(@"hh\:mm");
            RepeatBox.SelectedItem = ((IEnumerable<QueueOption>)RepeatBox.ItemsSource).First(o => o.Key == _q.Repeat.ToString());
            foreach (var kv in _days) kv.Value.IsChecked = _q.Days.Contains(kv.Key);
            DaysPanel.IsVisible = _q.Repeat == QueueRepeat.Days;
            RunClosedCheck.IsChecked = _q.RunWhenClosed;
            AutoStopCheck.IsChecked = _q.StopEnabled;
            StopBox.Text = _q.StopTime.ToString(@"hh\:mm");
            AfterBox.SelectedItem = ((IEnumerable<QueueOption>)AfterBox.ItemsSource).FirstOrDefault(o => o.Key == _q.AfterDone.ToString())
                ?? ((IEnumerable<QueueOption>)AfterBox.ItemsSource).First();
            _loading = false;
            UpdateNextRun();
        }

        void UpdateNextRun()
        {
            if (_q == null) return;
            var next = _q.NextStart(DateTime.Now);
            NextRunText.Text = next is DateTime t
                ? Loc.F("NextRun", Loc.Digits(t.ToString(t.Date == DateTime.Today ? "HH:mm" : "yyyy/MM/dd  HH:mm", CultureInfo.InvariantCulture)))
                : Loc.T("NoNextRun");
            NextRunText.IsVisible = _q.ScheduleEnabled;
        }

        /// <summary>"Once" fires at the next time the clock reads the start time.</summary>
        void FixOnceDate()
        {
            if (_q.Repeat != QueueRepeat.Once) return;
            var now = DateTime.Now;
            _q.OnceDate = now.Date + _q.StartTime > now ? now.Date : now.Date.AddDays(1);
        }

        void SchedChanged()
        {
            _q.LastStartFired = DateTime.MinValue; _q.LastStopFired = DateTime.MinValue;
            _tasksDirty = true;
            M.NotifyQueues();
            UpdateNextRun();
        }

        void Sched_Changed()
        {
            if (_loading || _q == null) return;
            _q.ScheduleEnabled = AutoStartCheck.IsChecked == true;
            _q.RunWhenClosed = RunClosedCheck.IsChecked == true;
            _q.StopEnabled = AutoStopCheck.IsChecked == true;
            CommitTimes(silent: true);
            FixOnceDate();
            SchedChanged();
        }

        void RunClosedLabel_Click()
        {
            if (!RunClosedCheck.IsEffectivelyEnabled) return;
            RunClosedCheck.IsChecked = RunClosedCheck.IsChecked != true;
            Sched_Changed();
        }

        void Repeat_Changed()
        {
            if (_loading || _q == null || RepeatBox.SelectedItem is not QueueOption o) return;
            _q.Repeat = Enum.Parse<QueueRepeat>(o.Key);
            DaysPanel.IsVisible = _q.Repeat == QueueRepeat.Days;
            if (_q.Repeat == QueueRepeat.Days && _q.Days.Count == 0)
            {
                _q.Days = Enum.GetValues<DayOfWeek>().ToList();
                foreach (var kv in _days) kv.Value.IsChecked = true;
            }
            FixOnceDate();
            SchedChanged();
        }

        void Day_Click()
        {
            if (_loading || _q == null) return;
            _q.Days = _days.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            SchedChanged();
        }

        void After_Changed()
        {
            if (_loading || _q == null || AfterBox.SelectedItem is not QueueOption o) return;
            _q.AfterDone = Enum.Parse<PostAction>(o.Key);
            M.NotifyQueues();
        }

        /// <summary>Accepts Persian / Arabic digits and "2", "230", "2.30" as well as HH:MM.</summary>
        public static bool TryTime(string text, out TimeSpan t)
        {
            t = default;
            text = (text ?? "").Trim();
            text = new string(text.Select(c => c >= '\u06F0' && c <= '\u06F9' ? (char)('0' + (c - '\u06F0')) : c >= '\u0660' && c <= '\u0669' ? (char)('0' + (c - '\u0660')) : c == '.' || c == '٫' ? ':' : c).ToArray());
            if (!text.Contains(':') && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                if (n >= 0 && n <= 23) { t = new TimeSpan(n, 0, 0); return true; }
                if (n >= 100 && n <= 2359 && n % 100 < 60) { t = new TimeSpan(n / 100, n % 100, 0); return true; }
                return false;
            }
            return TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm", @"h\:m" }, CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1);
        }

        /// <summary>Reads both time boxes; an invalid entry goes back to the saved time.</summary>
        void CommitTimes(bool silent = false)
        {
            if (_q == null || _loading || StartBox == null) return;
            bool changed = false, bad = false;
            if (TryTime(StartBox.Text, out var st)) { if (st != _q.StartTime) { _q.StartTime = st; changed = true; } }
            else bad = true;
            if (TryTime(StopBox.Text, out var sp)) { if (sp != _q.StopTime) { _q.StopTime = sp; changed = true; } }
            else bad = true;
            _loading = true;
            StartBox.Text = _q.StartTime.ToString(@"hh\:mm");
            StopBox.Text = _q.StopTime.ToString(@"hh\:mm");
            _loading = false;
            if (bad && !silent && IsVisible) _ = Dialog.Info(Loc.T("InvalidTime"), owner: this);
            if (changed) { FixOnceDate(); SchedChanged(); }
        }

        // ================================================================ row views (WPF DataTemplates)
        /// <summary>Queue entry: dot + name, subtitle, 5px progress track.</summary>
        sealed class QueueRowView : StackPanel
        {
            readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold };
            readonly TextBlock _sub = new() { Classes = { "Dim" }, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) };
            readonly ProgressBar _bar = new() { Height = 3, Margin = new Thickness(1, 0), Maximum = 100, Background = Brushes.Transparent };
            QueueRow _row;

            public QueueRowView()
            {
                var line = new DockPanel();
                DockPanel.SetDock(_dot, Dock.Left);
                line.Children.Add(_dot); line.Children.Add(_name);
                Children.Add(line);
                Children.Add(_sub);
                var bg = new Border { CornerRadius = new CornerRadius(2.5), BorderThickness = new Thickness(1) };
                bg.Bind(Border.BackgroundProperty, bg.GetResourceObservable("Surface2Brush"));
                bg.Bind(Border.BorderBrushProperty, bg.GetResourceObservable("BorderBrush"));
                _bar.Bind(ProgressBar.ForegroundProperty, _bar.GetResourceObservable("AccentBrush"));
                Children.Add(new Grid { Height = 5, Margin = new Thickness(0, 7, 0, 0), Children = { bg, _bar } });
            }

            protected override void OnDataContextChanged(EventArgs e)
            {
                base.OnDataContextChanged(e);
                if (_row != null) _row.PropertyChanged -= OnRow;
                _row = DataContext as QueueRow;
                if (_row != null) { _row.PropertyChanged += OnRow; Sync(true); }
            }

            void OnRow(object s, PropertyChangedEventArgs e) => Sync(false);

            void Sync(bool snap)
            {
                if (_row == null) return;
                _name.Text = _row.Name; _sub.Text = _row.Sub; _dot.Fill = _row.Dot;
                if (snap) { Tween.Stop(_bar, "smooth"); _bar.Value = _row.Progress; }
                Ui.SetSmoothValue(_bar, _row.Progress);
            }
        }

        /// <summary>File row: grip, #, icon + name, size, status (bar + speed while active).</summary>
        sealed class FileRowView : Grid
        {
            readonly QueueLayout _lay;
            readonly IconView _grip = new() { Kind = "grip", Width = 16, Height = 16, Cursor = new Cursor(StandardCursorType.SizeAll) };
            readonly TextBlock _index = new() { Classes = { "Dim" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            readonly IconView _icon = new() { Tile = true, Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) };
            readonly TextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock _size = new() { Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 10, 0) };
            readonly Grid _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            readonly StackPanel _act = new() { Orientation = Orientation.Horizontal, IsVisible = false };
            readonly ProgressBar _bar = new() { Width = 70, Height = 5, Maximum = 100, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock _actText = new() { FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
            readonly TextBlock _st = new() { VerticalAlignment = VerticalAlignment.Center };
            QueueFileRow _row;
            public bool Ghost { get; set; }

            public FileRowView(QueueLayout lay)
            {
                _lay = lay;
                ColumnDefinitions = new ColumnDefinitions("30,34,*,Auto,Auto");
                _grip.Bind(IconView.BrushProperty, _grip.GetResourceObservable("TextDimBrush"));
                _icon.Bind(IconView.BrushProperty, _icon.GetResourceObservable("InkBrush"));
                ToolTip.SetTip(_grip, Loc.T("DragHint"));
                Children.Add(_grip);
                SetColumn(_index, 1); Children.Add(_index);
                var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0), Children = { _icon, _name } };
                SetColumn(name, 2); Children.Add(name);
                SetColumn(_size, 3); Children.Add(_size);
                _act.Children.Add(_bar); _act.Children.Add(_actText);
                _status.Children.Add(_act); _status.Children.Add(_st);
                SetColumn(_status, 4); Children.Add(_status);
                Background = Brushes.Transparent;
            }

            protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnAttachedToVisualTree(e);
                _lay.Changed += ApplyLayout;
                ApplyLayout();
            }

            protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnDetachedFromVisualTree(e);
                _lay.Changed -= ApplyLayout;
            }

            void ApplyLayout()
            {
                _size.Width = _lay.SizeW; _size.IsVisible = _lay.SizeVis;
                _status.Width = _lay.StatusW;
            }

            protected override void OnDataContextChanged(EventArgs e)
            {
                base.OnDataContextChanged(e);
                if (_row != null) _row.PropertyChanged -= OnRow;
                _row = DataContext as QueueFileRow;
                if (_row != null) { _row.PropertyChanged += OnRow; Sync(true); }
            }

            void OnRow(object s, PropertyChangedEventArgs e) => Sync(false);

            void Sync(bool snap)
            {
                if (_row == null) return;
                var i = _row.Item;
                _index.Text = _row.IndexText;
                _icon.Kind = i.IconKind;
                _name.Text = i.FileName;
                ToolTip.SetTip(_name, i.FileName);
                _size.Text = i.SizeText;
                var kind = _row.StatusKind;
                _act.IsVisible = kind == "active";
                _st.IsVisible = kind != "active";
                _st.Text = _row.StatusText;
                ToolTip.SetTip(_st, i.StatusText);
                _actText.Text = _row.ActiveText;
                string fg = kind switch { "done" => "SuccessBrush", "error" => "ErrorBrush", "paused" => "TextDimBrush", _ => null };
                if (fg != null) _st.Bind(TextBlock.ForegroundProperty, _st.GetResourceObservable(fg));
                else _st.ClearValue(TextBlock.ForegroundProperty);
                if (snap) { Tween.Stop(_bar, "smooth"); _bar.Value = i.Progress; }
                Ui.SetSmoothValue(_bar, i.Progress);
                // WPF FileRow: DataTrigger Dragging → Opacity 0.35 on the row (never on the drag ghost)
                var host = this.FindAncestorOfType<ListBoxItem>();
                if (host != null && !Ghost) host.Opacity = _row.Dragging ? 0.35 : 1;
            }
        }
    }

    /// <summary>Lists unfinished downloads that are not in the queue yet; "New address…" opens Add URL with the queue preselected.</summary>
    public class PickDownloadsWindow : QWindow
    {
        public List<DownloadItem> Picked { get; } = new();
        public bool WantsNew { get; private set; }
        /// <summary>WPF DialogResult == true.</summary>
        public bool Result { get; private set; }

        class Row : ObservableObject
        {
            private bool _sel;
            public DownloadItem Item { get; init; }
            public string QueueName { get; init; }
            public bool Selected { get => _sel; set => Set(ref _sel, value); }
        }

        public PickDownloadsWindow(DownloadQueue q)
        {
            Title = Loc.F("PickDownloads", q.Name);
            Width = 620; Height = 480; MinWidth = 460; MinHeight = 320;
            var m = DownloadManager.Instance;
            var rows = m.Items.Where(i => i.QueueId != q.Id && i.Status != DownloadStatus.Completed)
                .OrderByDescending(i => i.Added)
                .Select(i => new Row { Item = i, QueueName = m.Queues.FirstOrDefault(x => x.Id == i.QueueId)?.Name ?? Loc.T("NoQueue") }).ToList();

            var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
            var head = new TextBlock { Text = Loc.T("PickDownloadsHint"), Classes = { "Dim" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
            var newBtn = new Button { Content = Loc.T("NewAddress"), MinWidth = 110 };
            newBtn.Click += (_, _) => { WantsNew = true; Result = false; Close(); };
            DockPanel.SetDock(newBtn, Dock.Left); buttons.Children.Add(newBtn);
            var add = new Button { Content = Loc.T("Add"), Classes = { "PrimaryBtn" }, MinWidth = 100, IsDefault = true, IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
            var cancel = new Button { Content = Loc.T("Cancel"), MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            cancel.Click += (_, _) => Close();
            DockPanel.SetDock(add, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(add); buttons.Children.Add(cancel);

            var card = new Border { Classes = { "Card" }, Padding = new Thickness(4) };
            if (rows.Count == 0)
                card.Child = new TextBlock { Text = Loc.T("NoCandidates"), Classes = { "Dim" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) };
            else
            {
                var list = new ListBox { ItemsSource = rows, Classes = { "NavList" }, SelectionMode = SelectionMode.Multiple };
                list.ItemTemplate = new FuncDataTemplate<Row>((r, _) =>
                {
                    var g = new Grid { ColumnDefinitions = new ColumnDefinitions("30,28,*,Auto,Auto"), Background = Brushes.Transparent };
                    if (r == null) return g;
                    var cb = new CheckBox { Classes = { "Tick" }, VerticalAlignment = VerticalAlignment.Center, IsChecked = r.Selected };
                    cb.IsCheckedChanged += (_, _) => r.Selected = cb.IsChecked == true;
                    r.PropertyChanged += (_, _) => { if (cb.IsChecked != r.Selected) cb.IsChecked = r.Selected; };
                    g.Children.Add(cb);
                    var ic = new IconView { Kind = r.Item.IconKind, Tile = true, Width = 20, Height = 20 };
                    ic.Bind(IconView.BrushProperty, ic.GetResourceObservable("InkBrush"));
                    Grid.SetColumn(ic, 1); g.Children.Add(ic);
                    var name = new TextBlock { Text = r.Item.FileName, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(name, 2); g.Children.Add(name);
                    var qn = new TextBlock { Text = r.QueueName, Classes = { "Dim" }, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(qn, 3); g.Children.Add(qn);
                    var sz = new TextBlock { Text = r.Item.SizeText, Classes = { "Dim" }, FlowDirection = FlowDirection.LeftToRight, Width = 76, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(sz, 4); g.Children.Add(sz);
                    return g;
                }, false);
                // double-clicking a row ticks it; Space ticks the selection
                list.DoubleTapped += (_, e) => { if ((e.Source as StyledElement)?.DataContext is Row r) r.Selected = !r.Selected; };
                list.AddHandler(KeyDownEvent, (_, e) =>
                {
                    if (e.Key != Key.Space) return;
                    var sel = list.SelectedItems?.OfType<Row>().ToList() ?? new List<Row>();
                    bool to = sel.Any(r => !r.Selected);
                    foreach (var r in sel) r.Selected = to;
                    e.Handled = true;
                }, RoutingStrategies.Tunnel);
                foreach (var r in rows) r.PropertyChanged += (_, _) => add.IsEnabled = rows.Any(x => x.Selected);
                card.Child = list;
            }
            root.Children.Add(card);
            add.Click += (_, _) => { Picked.AddRange(rows.Where(r => r.Selected).Select(r => r.Item)); Result = true; Close(); };
            Content = root;
        }
    }
}
