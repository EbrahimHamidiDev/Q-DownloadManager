using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;
using QDM.Desktop.ViewModels;

namespace QDM.Desktop.Views
{
    /// <summary>
    /// The main window: 1:1 port of src/QDM/Views/MainWindow.xaml(.cs). Custom 34px title bar with the search box, menu bar,
    /// IDM-style toolbar with a "More" overflow, categories tree + speed card, the download list (ListBox "Grid" with column
    /// headers standing in for the WPF DataGrid), empty state, drop zone, feedback chip and the status bar.
    /// </summary>
    public partial class MainWindow : QWindow
    {
        public MainViewModel Vm { get; }
        DownloadManager M => DownloadManager.Instance;
        static AppSettings S => CoreHost.Settings;

        readonly List<NavEntry> _roots = new();
        readonly System.Collections.ObjectModel.ObservableCollection<NavEntry> _visible = new();
        NavEntry _queuesRoot;
        bool _navLock;
        readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        readonly DispatcherTimer _countTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        readonly List<Control> _toolItems = new();
        readonly List<Button> _hiddenTools = new();

        // title bar search (WPF SearchHost)
        readonly Grid _searchHost = new() { Width = 230, Height = 26, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox _searchBox = new() { Padding = new Thickness(28, 3, 8, 3), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 0 };
        readonly IconView _searchIcon = new() { Kind = "search", Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(9, 0, 0, 0), IsHitTestVisible = false };
        readonly Glyph _searchSpin = new() { Code = "\uE72C", Size = 12, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), IsVisible = false, IsHitTestVisible = false };
        readonly TextBlock _searchCount = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0), Opacity = 0, IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight };
        string _search = "";

        public MainWindow() : this(new MainViewModel(DownloadManager.Instance)) { }

        public MainWindow(MainViewModel vm)
        {
            Vm = vm;
            Chrome = QChrome.Custom;
            IsMainWindow = true;
            InitializeComponent();
            DataContext = vm;
            Width = Math.Max(MinWidth, S.WindowWidth > 0 ? S.WindowWidth : 1000);
            Height = Math.Max(MinHeight, S.WindowHeight > 0 ? S.WindowHeight : 620);

            BuildTitleBar();
            BuildColumns();
            DlList.ItemsSource = Vm.View;
            DlList.ItemTemplate = new FuncDataTemplate<DownloadItem>((_, _) => new DlRow(this), true);
            DlList.ContainerPrepared += (_, e) => { if (e.Container is Control c) Motion.OnRowLoading(c, DlList.ItemFromContainer(c)); };
            foreach (var c in ToolPanel.Children) _toolItems.Add(c);

            BuildNav();
            WireCommands();
            Localize();
            ApplyLayoutSettings();
            Loc.LanguageChanged += () => Dispatcher.UIThread.Post(Localize);
            M.StatsUpdated += () => DownloadManager.Ui(UpdateStats);
            M.Items.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null) foreach (var n in e.NewItems) Motion.MarkFresh(n);   // 11. new rows slide in
                ScheduleCounts();
            };
            Vm.ViewChanged += () => { UpdateEmpty(); UpdateSortArrows(); };
            Motion.VisibilityChanged += () => Dispatcher.UIThread.Post(UpdateBridgeDot);
            M.Queues.CollectionChanged += (_, _) => DownloadManager.Ui(RebuildQueues);
            M.QueuesChanged += () => DownloadManager.Ui(ScheduleCounts);
            M.AfterAllChanged += () => DownloadManager.Ui(BuildAfterMenu);
            LimiterToggle.IsChecked = S.SpeedLimitEnabled;
            ThemeManager.ThemeChanged += () => Dispatcher.UIThread.Post(UpdateStats);

            _searchTimer.Tick += (_, _) =>
            {
                _searchTimer.Stop();
                Motion.SearchTerm = _search;          // 60. highlight the match in file names
                Vm.Search = _search;
                Vm.Refresh();
                Ui.FadeIn(DlList, 180);               // 59, 61
                SearchBusy(false);
                UpdateEmpty();
                UpdateSearchCount();
            };
            _countTimer.Tick += (_, _) => { _countTimer.Stop(); UpdateCounts(); };

            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty)
                {
                    UpdateUiVisible();
                    Root.Margin = WindowState == WindowState.Maximized && OperatingSystem.IsWindows() ? new Thickness(7) : new Thickness(0);
                }
                else if (e.Property == IsVisibleProperty) UpdateUiVisible();
                else if (e.Property == BoundsProperty) FitColumns();
            };
            ListArea.PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) FitColumns(); };
            ToolHost.PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) FitToolbar(); };
            Splitter.DragCompleted += (_, _) => { S.CategoriesWidth = (int)BodyGrid.ColumnDefinitions[0].ActualWidth; M.MarkDirty(); };

            // drop links / .txt / .torrent / magnet
            AddHandler(DragDrop.DropEvent, (s, e) => { DropHint(false); if (!FileDrag.Active) OnDrop(e); });
            AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = FileDrag.Active ? DragDropEffects.None : DragDropEffects.Copy; e.Handled = true; });
            AddHandler(DragDrop.DragEnterEvent, (_, _) => { if (!FileDrag.Active) DropHint(true); });
            AddHandler(DragDrop.DragLeaveEvent, (_, e) =>
            {
                var p = e.GetPosition(this);
                if (p.X <= 0 || p.Y <= 0 || p.X >= Bounds.Width || p.Y >= Bounds.Height) DropHint(false);
            });

            // drag finished files out (tunnel so multi-selection survives the press)
            DlList.AddHandler(PointerPressedEvent, List_DragDown, RoutingStrategies.Tunnel);
            DlList.AddHandler(PointerMovedEvent, List_DragMove, RoutingStrategies.Tunnel);
            DlList.AddHandler(PointerReleasedEvent, List_DragUp, RoutingStrategies.Tunnel);
            DlList.AddHandler(KeyDownEvent, List_KeyDown, RoutingStrategies.Tunnel);
            DlList.DoubleTapped += List_DoubleTapped;
            DlList.SelectionChanged += (_, _) => UpdateSelectionButtons();
            RowMenu.Opening += (_, _) => RowMenu_Opened();
            AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);

            Opened += (_, _) => { UpdateUiVisible(); Dispatcher.UIThread.Post(() => { FitToolbar(); FitColumns(); }, DispatcherPriority.Loaded); };
            UpdateCounts();
            UpdateSelectionButtons();
            UpdateStats();
            // developer screenshots (work/avalonia/shot-main.sh): QDM_MAIN_OPEN=menu opens the Downloads menu, =row selects rows + context menu
            var dev = Environment.GetEnvironmentVariable("QDM_MAIN_OPEN");
            if (!string.IsNullOrEmpty(dev)) Opened += (_, _) => DispatcherTimer.RunOnce(() =>
            {
                if (Vm.View.Count > 1) { DlList.SelectedItems.Add(Vm.View[0]); DlList.SelectedItems.Add(Vm.View[1]); }
                if (dev == "menu") MenuDownloads.Open();
                else if (dev == "row" && DlList.ContainerFromIndex(1) is Control c) RowMenu.Open(c);
                else if (dev == "after") { MenuDownloads.Open(); DispatcherTimer.RunOnce(() => MiAfter.Open(), TimeSpan.FromMilliseconds(400)); }
            }, TimeSpan.FromMilliseconds(900));
        }

        // ---------------------------------------------------------------- title bar (34px, 18px logo, 12.5 title, search box)
        void BuildTitleBar()
        {
            var tb = TitleBarHost;
            tb.BarHeight = 34;
            tb.LogoImage.Width = tb.LogoImage.Height = 18;
            tb.TitleText.FontSize = 12.5;
            tb.CloseAction = Close;
            _searchIcon.Bind(IconView.BrushProperty, this.GetResourceObservable("TextDimBrush"));
            _searchSpin.Bind(Glyph.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
            _searchCount.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextDimBrush"));
            _searchHost.Children.Add(_searchBox);
            _searchHost.Children.Add(_searchIcon);
            _searchHost.Children.Add(_searchSpin);
            _searchHost.Children.Add(_searchCount);
            tb.Extra.Children.Add(_searchHost);
            _searchBox.TextChanged += (_, _) =>
            {
                _search = (_searchBox.Text ?? "").Trim();
                SearchBusy(M.Items.Count > 1500);            // 62. big lists: show we're working
                _searchTimer.Stop(); _searchTimer.Start();   // debounce: filter once typing pauses
            };
        }

        // ---------------------------------------------------------------- columns (WPF DataGrid columns)
        internal sealed class Col
        {
            public string Key, LocKey, Sort; public double Width; public bool Star; public bool Visible = true;
            public Border Header; public Glyph Arrow; public TextBlock Text;
        }
        internal readonly Col[] Cols =
        {
            new() { Key = "name", LocKey = "ColName", Sort = "FileName", Width = 200, Star = true },
            new() { Key = "size", LocKey = "ColSize", Sort = "TotalSize", Width = 90 },
            new() { Key = "status", LocKey = "ColStatus", Sort = "Progress", Width = 160 },
            new() { Key = "eta", LocKey = "ColEta", Sort = "Eta", Width = 95 },
            new() { Key = "speed", LocKey = "ColTransfer", Sort = "Speed", Width = 105 },
            new() { Key = "last", LocKey = "ColLastTry", Sort = "LastTry", Width = 130 },
            new() { Key = "desc", LocKey = "Description", Sort = null, Width = 170 },
        };
        Border _headerFiller;
        /// <summary>Raised when columns are shown / hidden; every realized row re-applies the layout.</summary>
        internal event Action ColumnsChanged;

        void BuildColumns()
        {
            HeaderRow.ColumnDefinitions.Clear();
            for (int i = 0; i < Cols.Length; i++)
            {
                var c = Cols[i];
                HeaderRow.ColumnDefinitions.Add(new ColumnDefinition(c.Star ? new GridLength(1, GridUnitType.Star) : new GridLength(c.Width)) { MinWidth = c.Star ? c.Width : 0 });
                c.Text = new TextBlock();
                c.Arrow = new Glyph { Size = 9, Margin = new Thickness(6, 0, 0, 0), IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
                c.Arrow.Bind(Glyph.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(c.Text); sp.Children.Add(c.Arrow);
                c.Header = new Border { Classes = { "ColHeader" }, Child = sp };
                if (c.Sort == null) c.Header.Cursor = Cursor.Default;
                Grid.SetColumn(c.Header, i);
                HeaderRow.Children.Add(c.Header);
                var col = c;
                c.Header.PointerReleased += (_, e) =>
                {
                    if (col.Sort == null || e.InitialPressMouseButton != MouseButton.Left) return;
                    Vm.SetSort(col.Sort);
                    Dispatcher.UIThread.Post(() => Ui.FadeIn(DlList, 200), DispatcherPriority.Background);   // 13
                };
            }
            // the strip above the list's scroll bar (WPF DataGrid's filler header)
            HeaderRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _headerFiller = new Border { Classes = { "ColHeader" }, BorderThickness = new Thickness(0, 0, 0, 1), Width = 0, Cursor = Cursor.Default };
            Grid.SetColumn(_headerFiller, Cols.Length);
            HeaderRow.Children.Add(_headerFiller);
            DlList.LayoutUpdated += (_, _) => SyncHeaderToScrollBar();
        }

        void SyncHeaderToScrollBar()
        {
            double w = 0;
            if (DlList.Scroll is ScrollViewer sv && sv.Extent.Height > sv.Viewport.Height + 0.5) w = Math.Max(0, DlList.Bounds.Width - sv.Viewport.Width);
            if (Math.Abs(_headerFiller.Width - w) > 0.5) _headerFiller.Width = w;
        }

        void UpdateSortArrows()
        {
            foreach (var c in Cols)
            {
                bool on = c.Sort != null && c.Sort == Vm.SortKey;
                c.Arrow.IsVisible = on;
                if (on) c.Arrow.Code = Vm.SortAscending ? "\uE70E" : "\uE70D";
            }
        }

        void ApplyColumnVisibility()
        {
            for (int i = 0; i < Cols.Length; i++)
            {
                var c = Cols[i];
                var cd = HeaderRow.ColumnDefinitions[i];
                if (!c.Star) cd.Width = new GridLength(c.Visible ? c.Width : 0);
                c.Header.IsVisible = c.Visible;
            }
            ColumnsChanged?.Invoke();
        }

        // ---------------------------------------------------------------- layout
        public void ApplyLayoutSettings()
        {
            bool show = S.ShowCategories;
            var cat = BodyGrid.ColumnDefinitions[0];
            cat.Width = show ? new GridLength(Math.Clamp(S.CategoriesWidth, 150, 360)) : new GridLength(0);
            cat.MinWidth = show ? 150 : 0;
            cat.MaxWidth = 360;
            CatPanel.IsVisible = show;
            Splitter.IsVisible = show;
            if (show) Ui.Entrance(CatPanel, 0, 160);   // 70. side panel
            MiCats.IsChecked = show;
            _narrowCats = false;
            Dispatcher.UIThread.Post(FitColumns, DispatcherPriority.Loaded);
            ApplyToolbarLabels();
        }

        void ApplyToolbarLabels()
        {
            bool labels = S.ToolbarLabels;
            MiToolbarText.IsChecked = labels;
            foreach (var b in _toolItems.OfType<Button>().Append(MoreBtn)) b.Width = labels ? 78 : 44;
            Localize();
            FitToolbar();
        }

        void ToggleCats()
        {
            S.ShowCategories = !S.ShowCategories;
            M.MarkDirty();
            if (!S.ShowCategories && Motion.On) { Motion.Fade(CatPanel, 1, 0, 140, () => { CatPanel.Opacity = 1; ApplyLayoutSettings(); }); return; }   // 70. fade, then fold away
            ApplyLayoutSettings();
        }

        void ToggleLabels()
        {
            S.ToolbarLabels = !S.ToolbarLabels;
            ApplyToolbarLabels(); M.MarkDirty();
        }

        /// <summary>Hide the right-most toolbar buttons that do not fit and offer them in a "More" menu.</summary>
        void FitToolbar()
        {
            if (!IsVisible) return;
            double avail = ToolDock.Bounds.Width;
            if (avail <= 0) return;
            double btnW = S.ToolbarLabels ? 78 : 44;
            double need = _toolItems.Sum(f => f is Button ? btnW : 11);
            _hiddenTools.Clear();
            if (need <= avail)
            {
                foreach (var f in _toolItems) f.IsVisible = true;
                MoreBtn.IsVisible = false;
                return;
            }
            double used = btnW; // room for "More"
            bool overflow = false;
            foreach (var f in _toolItems)
            {
                double w = f is Button ? btnW : 11;
                if (!overflow && used + w <= avail) { f.IsVisible = true; used += w; }
                else
                {
                    overflow = true;
                    f.IsVisible = false;
                    if (f is Button b) _hiddenTools.Add(b);
                }
            }
            // never end the visible row with a separator
            var lastVisible = _toolItems.LastOrDefault(f => f.IsVisible);
            if (lastVisible is Border) lastVisible.IsVisible = false;
            MoreBtn.IsVisible = _hiddenTools.Count > 0;
        }

        void More_Click()
        {
            var cm = new ContextMenu { Placement = PlacementMode.Bottom };
            foreach (var b in _hiddenTools)
            {
                var mi = new MenuItem { Header = b.Content ?? ToolTip.GetTip(b), IsEnabled = b.IsEnabled };
                var target = b;
                mi.Click += (_, _) => target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, target));
                cm.Items.Add(mi);
            }
            cm.Open(MoreBtn);
        }

        /// <summary>On narrow windows drop the less important columns so names stay readable.</summary>
        bool _narrowCats;
        void FitColumns()
        {
            double w = DlList.Bounds.Width;
            if (w <= 0) w = ListArea.Bounds.Width;
            if (w > 0)
            {
                bool changed = false;
                void V(string key, bool v) { var c = Cols.First(x => x.Key == key); if (c.Visible != v) { c.Visible = v; changed = true; } }
                V("desc", w > 900); V("last", w > 760); V("eta", w > 600); V("speed", w > 470); V("size", w > 400);
                if (changed || HeaderRow.ColumnDefinitions.Count > 0 && Cols.Any(c => !c.Visible && c.Header.IsVisible)) ApplyColumnVisibility();
            }
            // search box shrinks with the window, categories fold away on small windows
            double ww = Bounds.Width;
            if (ww <= 0) return;
            _searchHost.Width = ww < 700 ? 140 : ww < 900 ? 180 : 230;
            bool narrow = ww < 760;
            if (narrow != _narrowCats && S.ShowCategories)
            {
                _narrowCats = narrow;
                var cat = BodyGrid.ColumnDefinitions[0];
                cat.Width = narrow ? new GridLength(0) : new GridLength(Math.Clamp(S.CategoriesWidth, 150, 360));
                cat.MinWidth = narrow ? 0 : 150;
                CatPanel.IsVisible = Splitter.IsVisible = !narrow;
            }
        }

        // ---------------------------------------------------------------- categories tree
        void BuildNav()
        {
            var all = new NavEntry { Key = "s:all", LocKey = "All", IconKind = "cat_all" };
            foreach (var c in S.Categories)
                all.Children.Add(new NavEntry { Key = "c:" + c.Name, LocKey = c.Name == "Video" ? "Videos" : c.Name, Level = 1, Parent = all, IconKind = FileKinds.ForCategory(c.Name) });
            var unfinished = new NavEntry { Key = "s:unfinished", LocKey = "Unfinished", IconKind = "cat_unfinished" };
            var finished = new NavEntry { Key = "s:finished", LocKey = "Finished", IconKind = "cat_done" };
            _queuesRoot = new NavEntry { Key = "h:queues", LocKey = "Queues", IconKind = "cat_queue" };
            _roots.AddRange(new[] { all, unfinished, finished, _queuesRoot });
            NavList.ItemTemplate = new FuncDataTemplate<NavEntry>((_, _) => NavRow(), true);
            NavList.ItemsSource = _visible;
            NavList.SelectionChanged += (_, _) => Nav_SelectionChanged();
            RebuildQueues();
        }

        /// <summary>WPF "NavTemplate": arrow 16 | tile icon 21 (+8) | label | count.</summary>
        Control NavRow()
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("16,Auto,*,Auto") };
            g.Bind(Layoutable.MarginProperty, new Avalonia.Data.Binding(nameof(NavEntry.Indent)));
            var arrow = new IconView { Width = 12, Height = 12, Cursor = new Cursor(StandardCursorType.Hand) };
            arrow.Bind(IconView.KindProperty, new Avalonia.Data.Binding(nameof(NavEntry.Arrow)));
            arrow.Bind(IconView.BrushProperty, this.GetResourceObservable("TextDimBrush"));
            arrow.PointerPressed += (s, e) =>
            {
                if (((Control)s).DataContext is NavEntry n && n.Children.Count > 0 && e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
                {
                    n.Expanded = !n.Expanded;
                    RefreshVisible();
                    if (n.Expanded)   // 81. child branches slide in one after another
                        Dispatcher.UIThread.Post(() =>
                        {
                            int k = 0;
                            foreach (var c in n.Children)
                                if (NavList.ContainerFromItem(c) is Control el) Ui.Entrance(el, 6, 160 + 30 * k++);
                        }, DispatcherPriority.Loaded);
                    e.Handled = true;
                }
            };
            var icon = new IconView { Tile = true, Width = 21, Height = 21, Margin = new Thickness(0, 0, 8, 0) };
            icon.Bind(IconView.KindProperty, new Avalonia.Data.Binding(nameof(NavEntry.IconKind)));
            icon.Bind(IconView.BrushProperty, this.GetResourceObservable("InkBrush"));
            Grid.SetColumn(icon, 1);
            var arrowHost = new Border { Background = Brushes.Transparent, Child = arrow, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(NavEntry.Label)));
            Grid.SetColumn(label, 2);
            var count = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            count.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(NavEntry.CountText)));
            count.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(NavEntry.CountVisible)));
            count.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextDimBrush"));
            Grid.SetColumn(count, 3);
            g.Children.Add(arrowHost); g.Children.Add(icon); g.Children.Add(label); g.Children.Add(count);
            return g;
        }

        void RebuildQueues()
        {
            _queuesRoot.Children.Clear();
            foreach (var q in M.Queues)
                _queuesRoot.Children.Add(new NavEntry { Key = "q:" + q.Id, Label = q.Name, Level = 1, Parent = _queuesRoot, IconKind = q.Running ? "cat_queue_run" : "cat_queue" });
            _queuesRoot.Touch();
            RefreshVisible();
            UpdateCounts();
        }

        void RefreshVisible()
        {
            _navLock = true;
            var selKey = (NavList.SelectedItem as NavEntry)?.Key ?? Vm.Filter;
            _visible.Clear();
            foreach (var r in _roots)
            {
                _visible.Add(r);
                if (r.Expanded) foreach (var c in r.Children) _visible.Add(c);
            }
            NavList.SelectedItem = _visible.FirstOrDefault(n => n.Key == selKey) ?? _visible.FirstOrDefault(n => n.Key == "s:all");
            _navLock = false;
        }

        void Nav_SelectionChanged()
        {
            if (_navLock || NavList.SelectedItem is not NavEntry n) return;
            Vm.Filter = n.Key;
            Vm.Refresh();
            Ui.FadeIn(DlList, 180);
            UpdateEmpty();
            UpdateSelectionButtons();
        }

        IEnumerable<NavEntry> AllNav() => _roots.Concat(_roots.SelectMany(r => r.Children));

        void ScheduleCounts() { _countTimer.Stop(); _countTimer.Start(); }

        void UpdateCounts()
        {
            int total = 0, unfinished = 0, finished = 0, queued = 0;
            var byCat = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byQueue = new Dictionary<string, int>();
            foreach (var i in M.Items)
            {
                total++;
                bool done = i.Status == DownloadStatus.Completed;
                if (done) finished++; else unfinished++;
                if (i.Category != null) byCat[i.Category] = byCat.GetValueOrDefault(i.Category) + 1;
                if (!done && !string.IsNullOrEmpty(i.QueueId)) { queued++; byQueue[i.QueueId] = byQueue.GetValueOrDefault(i.QueueId) + 1; }
            }
            foreach (var n in AllNav())
            {
                var p = n.Key.Split(':', 2);
                n.Count = p[0] switch
                {
                    "s" => p[1] == "unfinished" ? unfinished : p[1] == "finished" ? finished : total,
                    "c" => byCat.GetValueOrDefault(p[1]),
                    "h" => queued,
                    "q" => byQueue.GetValueOrDefault(p[1]),
                    _ => 0
                };
                if (p[0] == "q")
                {
                    var q = M.Queues.FirstOrDefault(x => x.Id == p[1]);
                    if (q != null) { n.Label = q.Name; n.IconKind = q.Running ? "cat_queue_run" : "cat_queue"; }
                }
            }
            UpdateEmpty();
        }

        bool? _emptyShown;
        void UpdateEmpty()
        {
            bool empty = Vm.View.Count == 0;
            if (_emptyShown != empty) { _emptyShown = empty; Ui.Show(EmptyState, empty, 200); }
            EmptyTitle.Text = string.IsNullOrEmpty(_search) ? Loc.T("EmptyList") : Loc.T("NoMatch");
            EmptySub.Text = string.IsNullOrEmpty(_search) ? Loc.T("Welcome") : "";
            EmptySub.IsVisible = EmptySub.Text.Length > 0;
        }

        /// <summary>Bring the window up and select an existing download (used by duplicate detection).</summary>
        public void Reveal(DownloadItem item)
        {
            App.ShowMain();
            _search = ""; _searchBox.Text = ""; Vm.Search = ""; Motion.SearchTerm = "";
            NavList.SelectedItem = _visible.FirstOrDefault(n => n.Key == "s:all");
            Vm.Filter = "s:all";
            Vm.Refresh();
            DlList.SelectedItem = item;
            DlList.ScrollIntoView(item);
            DlList.Focus();
        }

        // ---------------------------------------------------------------- texts
        public void Localize()
        {
            foreach (var n in AllNav()) if (n.LocKey != null) n.Label = Loc.T(n.LocKey);
            CatHeader.Text = Loc.T("CategoriesTitle");
            foreach (var c in Cols) if (c.Text != null) c.Text.Text = Loc.T(c.LocKey);
            MenuTasks.Header = Loc.T("Tasks"); MenuFile.Header = Loc.T("File"); MenuDownloads.Header = Loc.T("Downloads"); MenuView.Header = Loc.T("View"); MenuHelp.Header = Loc.T("Help");
            MiAdd.Header = Loc.T("AddUrl"); MiTorrent.Header = Loc.T("AddTorrent"); MiBatch.Header = Loc.T("Batch"); MiVideo.Header = Loc.T("Video"); MiGrabber.Header = Loc.T("Grabber");
            MiExport.Header = Loc.T("Export"); MiImport.Header = Loc.T("Import"); MiExit.Header = Loc.T("Exit");
            MiResumeAll.Header = Loc.T("ResumeAll"); MiStopAll.Header = Loc.T("StopAll"); MiDelDone.Header = Loc.T("DeleteCompleted");
            MiQueues.Header = Loc.T("QueueManager"); MiScheduler.Header = Loc.T("Scheduler"); MiLimiter.Header = Loc.T("SpeedPopup"); MiAfter.Header = Loc.T("AfterDone"); MiOptions.Header = Loc.T("Options");
            MiCats.Header = Loc.T("ShowCategoriesPanel"); MiToolbarText.Header = Loc.T("ToolbarLabels");
            MiLog.Header = Loc.T("ShowLog"); MiUpdate.Header = Loc.T("CheckNow"); MiAbout.Header = Loc.T("About");
            CmOpen.Header = Loc.T("Open"); CmFolder.Header = Loc.T("OpenFolder"); CmResume.Header = Loc.T("Resume"); CmPause.Header = Loc.T("Pause");
            CmRedownload.Header = Loc.T("Redownload"); CmRefresh.Header = Loc.T("RefreshAddress"); MoveQueueMenu.Header = Loc.T("MoveToQueue");
            CmCopy.Header = Loc.T("CopyUrl"); CmProps.Header = Loc.T("Properties"); CmDelete.Header = Loc.T("Delete"); CmDeleteFile.Header = Loc.T("DeleteWithFile");

            bool labels = S.ToolbarLabels;
            void T(Button b, string key) { b.Content = labels ? Loc.T(key) : null; ToolTip.SetTip(b, Loc.T(key)); }
            T(TbAdd, "AddUrl"); T(TbTorrent, "Torrent"); T(TbResume, "Resume"); T(TbStop, "Stop"); T(TbStopAll, "StopAll"); T(TbDelete, "Delete");
            T(TbDelDone, "DeleteCompleted"); T(TbOptions, "Options"); T(TbScheduler, "Scheduler"); T(TbStartQ, "StartQueue");
            T(TbStopQ, "StopQueue"); T(TbNewQ, "NewQueue"); T(TbGrabber, "Grabber"); T(TbVideo, "Video"); T(MoreBtn, "More");
            Title = Loc.T("AppName");
            TitleBarHost.Title = Loc.T("AppName");
            _searchBox.PlaceholderText = Loc.T("Search");
            ToolTip.SetTip(LimiterToggle, Loc.T("SpeedPopup"));
            BuildAfterMenu();
            foreach (var i in M.Items) i.RefreshTexts();
            UpdateStats();
            UpdateEmpty();
            ApplyFlow();
            Dispatcher.UIThread.Post(FitToolbar, DispatcherPriority.Loaded);
        }

        void BuildAfterMenu()
        {
            MiAfter.Items.Clear();
            foreach (PostAction p in Enum.GetValues(typeof(PostAction)))
            {
                var mi = new MenuItem { Header = Loc.T("pa_" + p), Tag = M.AfterAllDone == p ? "\uE73E" : "" };
                var pp = p;
                mi.Click += (_, _) => M.AfterAllDone = pp;
                MiAfter.Items.Add(mi);
            }
        }

        bool? _bridgeOn;
        /// <summary>Re-reads speed, limiter, bridge and quota (called by the tray and the settings window).</summary>
        public void RefreshStats() => UpdateStats();

        void UpdateStats()
        {
            if (M == null) return;
            long sp = M.TotalSpeed;
            Motion.SetTweenText(SpeedBig, Util.FormatSize(sp) + "/s");   // 27. speed glides
            var limit = S.SpeedLimitEnabled ? Loc.F("Limited", Util.FormatSize(S.GlobalSpeedLimit * 1024L) + "/s") : Loc.T("Unlimited");
            Motion.SetTweenText(SpeedSub, Loc.F("ActiveCount", M.ActiveCount) + "  ·  " + limit);   // 80
            bool on = App.Bridge.Running;
            StatusLeft.Text = !S.BrowserIntegration ? Loc.T("BridgeDisabled") : on ? Loc.T("BridgeOn") : Loc.T("BridgeOff");
            BridgeDot.Fill = ThemeManager.Brush(!S.BrowserIntegration ? "TextDimBrush" : on ? "SuccessBrush" : "ErrorBrush");
            if (_bridgeOn != on) { _bridgeOn = on; UpdateBridgeDot(); }
            var right = Loc.F("TotalSpeed", Util.FormatSize(sp) + "/s");
            if (S.QuotaEnabled) right = Loc.F("QuotaUsed", Util.FormatSize(S.QuotaUsedBytes) + " / " + Util.FormatSize(S.QuotaMB * 1024L * 1024)) + "   ·   " + right;
            StatusRight.Text = right;
            if (LimiterToggle.IsChecked != S.SpeedLimitEnabled) LimiterToggle.IsChecked = S.SpeedLimitEnabled;
            MiLimiter.IsChecked = S.SpeedLimitEnabled;
            ScheduleCounts();
        }

        // ---------------------------------------------------------------- selection helpers
        List<DownloadItem> Sel => DlList.SelectedItems?.Cast<DownloadItem>().ToList() ?? new List<DownloadItem>();
        DownloadItem One => DlList.SelectedItem as DownloadItem;

        void UpdateSelectionButtons()
        {
            var sel = Sel;
            TbResume.IsEnabled = sel.Any(i => i.Status != DownloadStatus.Completed && !M.IsRunning(i));
            TbStop.IsEnabled = sel.Any(i => M.IsRunning(i) || i.Status == DownloadStatus.Queued);
            TbDelete.IsEnabled = sel.Count > 0;
        }

        async Task<string> SafeClipboard()
        {
            try { return Clipboard == null ? "" : ((await Clipboard.TryGetTextAsync()) ?? "").Trim(); } catch { return ""; }
        }

        // ---------------------------------------------------------------- commands
        void WireCommands()
        {
            void On(MenuItem mi, Action a) => mi.Click += (_, e) => { e.Handled = true; a(); };
            void B(Button b, Action a) => b.Click += (_, _) => a();
            On(MiAdd, AddUrl); On(MiTorrent, AddTorrent); On(MiBatch, () => BatchWindow.Open()); On(MiVideo, Video); On(MiGrabber, () => GrabberWindow.Open((string)null));
            On(MiExport, Export); On(MiImport, Import); On(MiExit, App.ExitApp);
            On(MiResumeAll, () => M.ResumeAll()); On(MiStopAll, StopAll); On(MiDelDone, DeleteCompleted);
            On(MiQueues, () => QueueWindow.Open(CurrentQueue())); On(MiScheduler, () => QueueWindow.Open(CurrentQueue(), true));
            On(MiLimiter, () => { LimiterToggle.IsChecked = !(LimiterToggle.IsChecked == true); Limiter_Click(); });
            On(MiOptions, Settings);
            On(MiCats, ToggleCats); On(MiToolbarText, ToggleLabels);
            On(MiLog, LogWindow.Open); On(MiUpdate, CheckUpdates); On(MiAbout, About);
            On(CmOpen, Open); On(CmFolder, OpenFolder); On(CmResume, Resume); On(CmPause, Pause); On(CmRedownload, () => { foreach (var i in Sel) M.Redownload(i); });
            On(CmRefresh, RefreshAddress); On(CmCopy, CopyUrl); On(CmProps, () => { if (One != null) AddUrlWindow.OpenProperties(One); });
            On(CmDelete, () => Delete(false)); On(CmDeleteFile, () => Delete(true));

            B(TbAdd, AddUrl); B(TbTorrent, AddTorrent); B(TbResume, Resume); B(TbStop, Pause); B(TbStopAll, StopAll); B(TbDelete, () => Delete(false));
            B(TbDelDone, DeleteCompleted); B(TbOptions, Settings); B(TbScheduler, () => QueueWindow.Open(CurrentQueue(), true));
            B(TbStartQ, () => { var q = CurrentQueue(); if (q != null) M.StartQueue(q); RebuildQueues(); });
            B(TbStopQ, () => { var q = CurrentQueue(); if (q != null) M.StopQueue(q); RebuildQueues(); });
            B(TbNewQ, () => { var q = M.NewQueue(null); RebuildQueues(); QueueWindow.Open(q); });
            B(TbGrabber, () => GrabberWindow.Open((string)null)); B(TbVideo, Video); B(MoreBtn, More_Click);
            B(CatClose, ToggleCats);
            LimiterToggle.Click += (_, _) => Limiter_Click();
        }

        void AddTorrent() => TorrentWindow.Open(null);
        async void AddUrl()
        {
            var t = await SafeClipboard();
            AddUrlWindow.Open(Util.IsUrl(t) ? t : "");
        }
        void Video() => VideoWindow.Open("", null);
        void Resume() { foreach (var i in Sel) M.Start(i); UpdateSelectionButtons(); }
        void Pause() { foreach (var i in Sel) M.Pause(i); UpdateSelectionButtons(); }
        void StopAll() { M.PauseAll(); UpdateSelectionButtons(); }
        async void Delete(bool withFile)
        {
            var sel = Sel; if (sel.Count == 0) return;
            if (await Dialog.Confirm(Loc.F(withFile ? "ConfirmDeleteFile" : "ConfirmDelete", sel.Count), null, this))
                Motion.RemoveRows(DlList, sel, () => M.Remove(sel, withFile));
        }
        async void DeleteCompleted()
        {
            var done = M.Items.Where(i => i.Status == DownloadStatus.Completed).ToList();
            if (done.Count > 0 && await Dialog.Confirm(Loc.F("ConfirmDelete", done.Count), null, this)) Motion.RemoveRows(DlList, done, () => M.Remove(done, false));
        }
        DownloadQueue CurrentQueue() => M.Queues.FirstOrDefault(q => Vm.Filter == "q:" + q.Id) ?? M.Queues.FirstOrDefault();
        void Settings()
        {
            SettingsWindow.Open();
            LimiterToggle.IsChecked = S.SpeedLimitEnabled;
            UpdateStats();
        }

        void Open() { if (One != null && File.Exists(One.FullPath)) Util.OpenShell(One.FullPath); }
        void OpenFolder() { if (One != null) Util.ShowInFolder(File.Exists(One.FullPath) ? One.FullPath : Path.Combine(One.SaveFolder ?? "", ".")); }
        async void CopyUrl()
        {
            var sel = Sel;
            if (sel.Count == 0 || Clipboard == null) return;
            try { await Clipboard.SetTextAsync(string.Join(Environment.NewLine, sel.Select(i => i.Url))); Flash(Loc.T("LinkCopied")); } catch { }
        }
        async void RefreshAddress()
        {
            var i = One; if (i == null) return;
            var nu = await Dialog.Prompt(Loc.T("RefreshAddress"), Loc.T("NewUrlPrompt"), i.Url, false, this);
            if (string.IsNullOrWhiteSpace(nu) || !Util.IsUrl(nu.Trim())) return;
            bool was = M.IsRunning(i); M.Pause(i); i.Url = nu.Trim(); M.MarkDirty();
            Flash(Loc.T("LinkUpdated"), spin: was);
            if (was) Dispatcher.UIThread.Post(() => M.Start(i), DispatcherPriority.Background);
        }

        void RowMenu_Opened()
        {
            var one = One;
            bool done = one?.Status == DownloadStatus.Completed;
            CmOpen.IsEnabled = done && File.Exists(one.FullPath);
            CmResume.IsEnabled = Sel.Any(i => i.Status != DownloadStatus.Completed && !M.IsRunning(i));
            CmPause.IsEnabled = Sel.Any(i => M.IsRunning(i));
            MoveQueueMenu.Items.Clear();
            foreach (var q in M.Queues)
            {
                var mi = new MenuItem { Header = q.Name, Tag = "\uE8B0" };
                var qq = q;
                mi.Click += (_, _) => { foreach (var i in Sel) i.QueueId = qq.Id; M.MarkDirty(); UpdateCounts(); Vm.Refresh(); };
                MoveQueueMenu.Items.Add(mi);
            }
            MoveQueueMenu.IsEnabled = M.Queues.Count > 0;
        }

        void List_DoubleTapped(object sender, TappedEventArgs e)
        {
            if (e.Source is Control c && c.FindAncestorOfType<ListBoxItem>(true)?.DataContext is DownloadItem i)
            {
                if (i.Status == DownloadStatus.Completed && File.Exists(i.FullPath)) Util.OpenShell(i.FullPath);
                else ProgressWindow.ShowFor(i);
            }
        }

        void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete) { Delete(e.KeyModifiers == KeyModifiers.Shift); e.Handled = true; }
            else if (e.Key == Key.Enter) { var i = One; if (i != null) { if (i.Status == DownloadStatus.Completed) Open(); else ProgressWindow.ShowFor(i); } e.Handled = true; }
            else if (e.Key == Key.Space) { foreach (var i in Sel) { if (M.IsRunning(i)) M.Pause(i); else if (i.Status != DownloadStatus.Completed) M.Start(i); } UpdateSelectionButtons(); e.Handled = true; }
        }

        async void Window_KeyDown(object sender, KeyEventArgs e)
        {
            var ctrl = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.KeyModifiers != ctrl && e.KeyModifiers != KeyModifiers.Control) return;
            if (e.Key == Key.N) { e.Handled = true; AddUrl(); }
            else if (e.Key == Key.T) { e.Handled = true; AddTorrent(); }
            else if (e.Key == Key.F) { e.Handled = true; _searchBox.Focus(); _searchBox.SelectAll(); }
            else if (e.Key == Key.V && FocusManager?.GetFocusedElement() is not TextBox)
            {
                e.Handled = true;
                var t = await SafeClipboard();
                if (Util.IsUrl(t)) AddUrlWindow.Open(t);
            }
        }

        void Limiter_Click()
        {
            S.SpeedLimitEnabled = LimiterToggle.IsChecked == true;
            if (S.SpeedLimitEnabled && S.GlobalSpeedLimit <= 0) S.GlobalSpeedLimit = 512;
            M.ApplyLimits(); M.MarkDirty(); UpdateStats();
            App.RefreshTray();
        }

        void UpdateUiVisible()
        {
            DownloadManager.UiVisible = IsVisible && WindowState != WindowState.Minimized;
            Motion.AppVisible = DownloadManager.UiVisible;   // 85, 86. decorative loops pause when minimised / in tray
        }

        // ---------------------------------------------------------------- small motion helpers
        void UpdateBridgeDot() => Motion.Breathe(BridgeDot, _bridgeOn == true && S.BrowserIntegration, 0.35);   // 82

        void SearchBusy(bool on)
        {
            _searchSpin.IsVisible = on;
            _searchIcon.IsVisible = !on;
            Motion.Spin(_searchSpin, on);
        }

        void UpdateSearchCount()
        {
            bool show = !string.IsNullOrEmpty(_search);
            if (show) Motion.SetTweenText(_searchCount, Vm.View.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));   // 65
            Motion.Fade(_searchCount, _searchCount.Opacity, show ? 1 : 0, 180);
        }

        void DropHint(bool on)
        {
            if (on == DropZone.IsVisible) return;
            DropText.Text = Loc.T("DropHere");
            Ui.Show(DropZone, on, 160);   // 77
            if (on && Motion.Decorative)   // 78. marching dashes
                Tween.Run(DropDash, "dash", 0, -18, TimeSpan.FromSeconds(0.8), v => DropDash.StrokeDashOffset = v, Ease.Linear, null, true);
            else { Tween.Stop(DropDash, "dash"); DropDash.StrokeDashOffset = 0; }
        }

        DispatcherTimer _flashTimer;
        /// <summary>40, 49, 76. A small chip rises from the bottom of the list, then fades.</summary>
        public void Flash(string text, bool spin = false)
        {
            FlashText.Text = text;
            FlashIcon.Code = spin ? "\uE72C" : "\uE73E";
            FlashIcon.Bind(Glyph.ForegroundProperty, this.GetResourceObservable(spin ? "AccentBrush" : "SuccessBrush"));
            Motion.Spin(FlashIcon, spin);
            FlashChip.IsVisible = true;
            Motion.Fade(FlashChip, 0, 1, 180);
            if (Motion.On)
            {
                var tt = new TranslateTransform(0, 12);
                FlashChip.RenderTransform = tt;
                Tween.Run(FlashChip, "flashY", 12, 0, Motion.D(240), v => tt.Y = v, Ease.CubicOut);
            }
            _flashTimer?.Stop();
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(spin ? 2.2 : 1.6) };
            _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); Motion.Fade(FlashChip, 1, 0, 260, () => { FlashChip.IsVisible = false; Motion.Spin(FlashIcon, false); }); };
            _flashTimer.Start();
        }

        async void CheckUpdates()
        {
            try { var u = await Updater.CheckAsync(); if (u == null) await Dialog.Info(Loc.T("UpToDate"), null, this); else if (await Dialog.Confirm(Loc.F("UpdateAvailable", u.version), null, this)) Updater.Install(u); }
            catch (Exception ex) { await Dialog.Info(Loc.F("UpdateFail", ex.Message), null, this); }
        }
        async void About() => await Dialog.Info(Loc.T("AboutText") + "\n\n" + Loc.T("Developer") + "\n" + Loc.F("CurrentVersion", Updater.Current.ToString(3)), Loc.T("AppName"), this);

        async void Export()
        {
            var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = "qdm-downloads.json",
                FileTypeChoices = new[] { new FilePickerFileType("QDM list (*.json)") { Patterns = new[] { "*.json" } }, new FilePickerFileType("Text links (*.txt)") { Patterns = new[] { "*.txt" } } }
            });
            var path = f?.TryGetLocalPath();
            if (path == null) return;
            var items = M.Items.ToList();
            try
            {
                if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) File.WriteAllLines(path, items.Select(i => i.Url));
                else File.WriteAllText(path, JsonSerializer.Serialize(items, Util.Json));
                await Dialog.Info(Loc.F("ExportDone", items.Count), null, this);
            }
            catch (Exception ex) { await Dialog.Info(ex.Message, null, this); }
        }

        async void Import()
        {
            var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("QDM list / links") { Patterns = new[] { "*.json", "*.txt" } }, new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
            });
            var path = r?.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            int n = 0;
            try
            {
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var list = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(path), Util.Json) ?? new();
                    var ids = new HashSet<string>(M.Items.Select(x => x.Id));
                    foreach (var i in list.Where(i => i != null && !ids.Contains(i.Id)))
                    { if (i.IsActive || i.Status == DownloadStatus.Queued) i.Status = DownloadStatus.Paused; M.Items.Add(i); n++; }
                    M.MarkDirty();
                }
                else { BatchWindow.Open(Util.ExtractUrls(File.ReadAllText(path)).Distinct().ToList()); return; }
            }
            catch (Exception ex) { await Dialog.Info(ex.Message, null, this); return; }
            await Dialog.Info(Loc.F("ImportDone", n), null, this);
        }

        // ------------------------------------------------------------ drag finished files out to the file manager / desktop / apps
        Point? _dragFrom;
        PointerPressedEventArgs _dragPress;
        DownloadItem _keepSelectionFor;   // pressed on a row that is already part of a multi-selection

        void List_DragDown(object sender, PointerPressedEventArgs e)
        {
            _dragFrom = null; _keepSelectionFor = null; _dragPress = null;
            var pt = e.GetCurrentPoint(DlList);
            if (!pt.Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None || e.ClickCount > 1) return;
            var row = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(true);
            if (row?.DataContext is not DownloadItem it || it.Status != DownloadStatus.Completed) return;
            _dragFrom = pt.Position; _dragPress = e;
            // keep the rest of the selection on press so all selected files can be dragged together
            if (row.IsSelected && DlList.SelectedItems.Count > 1) { _keepSelectionFor = it; e.Handled = true; row.Focus(); }
        }

        void List_DragUp(object sender, PointerReleasedEventArgs e)
        {
            // a plain click (no drag) on a multi-selection selects just that row, like a file manager
            if (_keepSelectionFor != null) { DlList.SelectedItems.Clear(); DlList.SelectedItem = _keepSelectionFor; }
            _keepSelectionFor = null; _dragFrom = null; _dragPress = null;
        }

        async void List_DragMove(object sender, PointerEventArgs e)
        {
            if (_dragFrom == null || _dragPress == null) return;
            var pt = e.GetCurrentPoint(DlList);
            if (!pt.Properties.IsLeftButtonPressed) { _dragFrom = null; _keepSelectionFor = null; _dragPress = null; return; }
            if (!FileDrag.Moved(_dragFrom.Value, pt.Position)) return;
            var press = _dragPress;
            _dragFrom = null; _keepSelectionFor = null; _dragPress = null;
            var under = (press.Source as Control)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext as DownloadItem;
            var items = Sel.Where(i => i.Status == DownloadStatus.Completed).ToList();
            if (under != null && !items.Contains(under)) items = new List<DownloadItem> { under };
            if (items.Count == 0) return;
            e.Handled = true;
            if (!await FileDrag.Start(press, DlList, items.Select(i => i.FullPath)))
                CoreHost.Notify(Loc.T("FileMissing"), string.Join("\n", items.Select(i => i.FileName).Take(3)), true);
        }

        async void OnDrop(DragEventArgs e)
        {
            string text = null;
            try
            {
                var data = e.DataTransfer;
                var files = data.TryGetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray() ?? Array.Empty<string>();
                if (files.Any(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)))
                { foreach (var f in files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))) TorrentWindow.Open(f); return; }
                text = data.TryGetText();
                if (string.IsNullOrWhiteSpace(text) && files.Length > 0 && files[0].EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) text = await File.ReadAllTextAsync(files[0]);
            }
            catch { }
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) { TorrentWindow.Open(text.Trim()); return; }
            var urls = Util.ExtractUrls(text).Distinct().ToList();
            if (urls.Count == 1) AddUrlWindow.Open(urls[0]);
            else if (urls.Count > 1) BatchWindow.Open(urls);
        }

        // ---------------------------------------------------------------- closing: hide to tray, keep the size
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (WindowState == WindowState.Normal) { S.WindowWidth = Width; S.WindowHeight = Height; }
            M?.Save();
            if (S.MinimizeToTray && !App.Exiting && App.TrayAvailable) { e.Cancel = true; Hide(); UpdateUiVisible(); return; }
            base.OnClosing(e);
            if (!App.Exiting) App.ExitApp();
        }
    }

    /// <summary>
    /// One download row: the WPF DataGrid cells (name with tile icon and highlighted match, size, status bar + coloured text,
    /// ETA, speed in accent semibold, last try, description). Cells follow the item's PropertyChanged directly so the counting
    /// text (TweenText), the smooth bar (SmoothValue) and the status motion (Motion.State) behave as in WPF.
    /// </summary>
    internal sealed class DlRow : Grid
    {
        readonly MainWindow _w;
        readonly IconView _icon = new() { Tile = true, Width = 19, Height = 19, Margin = new Thickness(0, 0, 8, 0) };
        readonly TextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _size = new() { Classes = { "CellDim" }, VerticalAlignment = VerticalAlignment.Center };
        readonly Panel _status = new() { Margin = new Thickness(0, 4, 0, 4) };
        readonly ProgressBar _bar = new() { Maximum = 100, Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent };   // WPF leaves this bar in the list's direction (fills from the right in Persian)
        readonly TextBlock _st = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 4, 0) };
        readonly TextBlock _eta = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _speed = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _last = new() { Classes = { "CellDim" }, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _desc = new() { Classes = { "CellDim" }, VerticalAlignment = VerticalAlignment.Center };
        readonly Control[] _cells;
        DownloadItem _item;
        bool _recycled;

        public DlRow(MainWindow w)
        {
            _w = w;
            Height = 28;
            Background = Brushes.Transparent;
            _icon.Bind(IconView.BrushProperty, this.GetResourceObservable("InkBrush"));
            _bar.Bind(ProgressBar.ForegroundProperty, this.GetResourceObservable("AccentSoftBrush"));
            _speed.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
            var name = new DockPanel();   // icon, then the name trimmed with an ellipsis at the column edge
            DockPanel.SetDock(_icon, Dock.Left);
            name.Children.Add(_icon); name.Children.Add(_name);
            _status.Children.Add(_bar); _status.Children.Add(_st);
            _cells = new Control[] { name, _size, _status, _eta, _speed, _last, _desc };
            for (int i = 0; i < _cells.Length; i++)
            {
                var c = _w.Cols[i];
                ColumnDefinitions.Add(new ColumnDefinition(c.Star ? new GridLength(1, GridUnitType.Star) : new GridLength(c.Width)) { MinWidth = c.Star ? c.Width : 0 });
                var host = new Border { Padding = new Thickness(8, 0), Child = _cells[i], ClipToBounds = true };
                SetColumn(host, i);
                Children.Add(host);
            }
            ApplyColumns();
        }

        public void ApplyColumns()
        {
            for (int i = 0; i < _cells.Length; i++)
            {
                var c = _w.Cols[i];
                if (!c.Star) ColumnDefinitions[i].Width = new GridLength(c.Visible ? c.Width : 0);
                Children[i].IsVisible = c.Visible;
            }
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_item != null) _item.PropertyChanged -= OnProp;
            _recycled = _item != null;
            _item = DataContext as DownloadItem;
            if (_item == null) return;
            if (IsAttachedToVisualTree()) _item.PropertyChanged += OnProp;
            ToolTip.SetTip(_name, _item.Url);
            UpdateAll();
            ApplyColumns();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _w.ColumnsChanged -= ApplyColumns; _w.ColumnsChanged += ApplyColumns;
            ApplyColumns();
            if (_item != null) { _item.PropertyChanged -= OnProp; _item.PropertyChanged += OnProp; UpdateAll(); }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _w.ColumnsChanged -= ApplyColumns;
            if (_item != null) _item.PropertyChanged -= OnProp;
        }

        bool IsAttachedToVisualTree() => ((Visual)this).IsAttachedToVisualTree();

        void UpdateAll()
        {
            var i = _item;
            _icon.Kind = i.IconKind;
            Motion.SetHighlightText(_name, i.FileName);
            _size.Text = i.SizeText;
            _eta.Text = i.EtaText;
            _last.Text = i.LastTryText;
            _desc.Text = i.SubText;
            Tween.Stop(_speed, "tween"); _speed.Text = i.SpeedText;
            _st.Text = i.ListStatus;
            Ui.SetSmoothValue(_bar, i.Progress);
            _bar.Value = i.Progress;
            UpdateStatus(true);
            _recycled = false;
        }

        void UpdateStatus(bool recycled)
        {
            var s = _item.Status;
            bool done = s == DownloadStatus.Completed;
            _bar.IsVisible = !done;
            _st.Margin = done ? new Thickness(0) : new Thickness(5, 0, 4, 0);
            var key = done ? "SuccessBrush" : s == DownloadStatus.Error ? "ErrorBrush" : s == DownloadStatus.Retrying ? "WarningBrush" : "TextBrush";
            _st.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(key));
            Motion.SetState(_status, s, recycled);
        }

        void OnProp(object sender, PropertyChangedEventArgs e)
        {
            if (sender != _item) return;
            var i = _item;
            switch (e.PropertyName)
            {
                case nameof(DownloadItem.FileName): Motion.SetHighlightText(_name, i.FileName); break;
                case nameof(DownloadItem.Category): case nameof(DownloadItem.IconKind): _icon.Kind = i.IconKind; break;
                case nameof(DownloadItem.Url): ToolTip.SetTip(_name, i.Url); break;
                case nameof(DownloadItem.SizeText): _size.Text = i.SizeText; break;
                case nameof(DownloadItem.EtaText): _eta.Text = i.EtaText; break;
                case nameof(DownloadItem.SpeedText): Motion.SetTweenText(_speed, i.SpeedText); break;
                case nameof(DownloadItem.LastTryText): _last.Text = i.LastTryText; break;
                case nameof(DownloadItem.SubText): _desc.Text = i.SubText; break;
                case nameof(DownloadItem.ListStatus): Motion.SetTweenText(_st, i.ListStatus); break;
                case nameof(DownloadItem.Progress): Ui.SetSmoothValue(_bar, i.Progress); break;
                case nameof(DownloadItem.Status): UpdateStatus(false); Motion.SetTweenText(_st, i.ListStatus); break;
            }
        }
    }
}
