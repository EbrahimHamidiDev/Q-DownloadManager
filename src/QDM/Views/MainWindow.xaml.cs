using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QDM.Core;

namespace QDM.Views
{
    /// <summary>One row of the categories tree.</summary>
    public class NavEntry : ObservableObject
    {
        public string Key { get; set; }            // s:all, s:unfinished, s:finished, c:Video, h:queues, q:{id}
        public string LocKey { get; set; }
        public int Level { get; set; }
        public NavEntry Parent { get; set; }
        public List<NavEntry> Children { get; } = new();
        private string _ik = "cat_general"; public string IconKind { get => _ik; set => Set(ref _ik, value); }
        public Thickness Indent => new(Level * 18, 0, 0, 0);
        private bool _expanded = true; public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value)) Raise(nameof(Arrow)); } }
        public string Arrow => Children.Count == 0 ? null : (Expanded ? "chev_down" : "chev_right");
        private string _label; public string Label { get => _label; set => Set(ref _label, value); }
        private int _count; public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(CountVisibility)); } }
        public Visibility CountVisibility => Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public void Touch() => Raise(nameof(Arrow));
    }

    public partial class MainWindow : Window, MainWindowMarker
    {
        private readonly ICollectionView _view;
        private string _filter = "s:all";
        private string _search = "";
        private readonly List<NavEntry> _roots = new();
        private readonly ObservableCollection<NavEntry> _visible = new();
        private NavEntry _queuesRoot;
        private bool _navLock;
        private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly DispatcherTimer _countTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly List<FrameworkElement> _toolItems = new();
        private readonly List<Button> _hiddenTools = new();

        DownloadManager M => App.Manager;

        public MainWindow()
        {
            InitializeComponent();
            Width = Math.Max(MinWidth, App.Settings.WindowWidth); Height = Math.Max(MinHeight, App.Settings.WindowHeight);
            _view = CollectionViewSource.GetDefaultView(M.Items);
            _view.Filter = o => Matches((DownloadItem)o);
            _view.SortDescriptions.Add(new SortDescription(nameof(DownloadItem.Added), ListSortDirection.Descending));
            if (_view is ICollectionViewLiveShaping ls && ls.CanChangeLiveFiltering)
            {
                ls.LiveFilteringProperties.Add(nameof(DownloadItem.Status));
                ls.IsLiveFiltering = true;
            }
            Grid.ItemsSource = _view;
            foreach (UIElement c in ToolPanel.Children) if (c is FrameworkElement fe) _toolItems.Add(fe);

            BuildNav();
            Localize();
            ApplyLayoutSettings();
            Loc.LanguageChanged += Localize;
            M.StatsUpdated += UpdateStats;
            M.Items.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null) foreach (var n in e.NewItems) Motion.MarkFresh(n);   // 11. new rows slide in
                ScheduleCounts();
            };
            Grid.LoadingRow += (_, e) => Motion.OnRowLoading(e.Row);
            Grid.Sorting += (_, _) => Dispatcher.BeginInvoke(() => Ui.FadeIn(Grid, 200), DispatcherPriority.Background);   // 13
            Motion.VisibilityChanged += UpdateBridgeDot;
            M.Queues.CollectionChanged += (_, _) => RebuildQueues();
            M.QueuesChanged += () => DownloadManager.Ui(ScheduleCounts);
            M.AfterAllChanged += BuildAfterMenu;
            LimiterToggle.IsChecked = App.Settings.SpeedLimitEnabled;
            IsVisibleChanged += (_, _) => UpdateUiVisible();

            _searchTimer.Tick += (_, _) =>
            {
                _searchTimer.Stop();
                Motion.SearchTerm = _search;          // 60. highlight the match in file names
                _view.Refresh();
                Ui.FadeIn(Grid, 180);                 // 59, 61
                SearchBusy(false);
                UpdateEmpty();
                UpdateSearchCount();
            };
            _countTimer.Tick += (_, _) => { _countTimer.Stop(); UpdateCounts(); };

            SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
            StateChanged += (_, _) =>
            {
                UpdateUiVisible();
                Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
                MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            };
            SizeChanged += (_, _) => FitColumns();
            Drop += (s, e) => { DropHint(false); if (!FileDrag.Active) OnDrop(s, e); };
            DragOver += (_, e) => { e.Effects = FileDrag.Active ? DragDropEffects.None : DragDropEffects.Copy; e.Handled = true; };
            DragEnter += (_, _) => { if (!FileDrag.Active) DropHint(true); };
            Grid.PreviewMouseLeftButtonDown += Grid_DragDown;
            Grid.PreviewMouseMove += Grid_DragMove;
            Grid.PreviewMouseLeftButtonUp += Grid_DragUp;
            DragLeave += (_, e) => { var p = e.GetPosition(this); if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropHint(false); };
            PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                if (e.Key == Key.N) { AddUrl_Click(null, null); e.Handled = true; }
                if (e.Key == Key.T) { AddTorrent_Click(null, null); e.Handled = true; }
                else if (e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.V && !(Keyboard.FocusedElement is TextBox))
                {
                    var t = SafeClipboard();
                    if (Util.IsUrl(t)) { AddUrlWindow.Open(t); e.Handled = true; }
                }
            };
            UpdateCounts();
            UpdateSelectionButtons();
        }

        // ---------------------------------------------------------------- layout
        public void ApplyLayoutSettings()
        {
            bool show = App.Settings.ShowCategories;
            CatCol.Width = show ? new GridLength(Math.Clamp(App.Settings.CategoriesWidth, 150, 360)) : new GridLength(0);
            CatCol.MinWidth = show ? 150 : 0;
            CatPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Splitter.Visibility = CatPanel.Visibility;
            if (show) Ui.Entrance(CatPanel, 0, 160);   // 70. side panel
            MiCats.IsChecked = show;
            _narrowCats = false; Dispatcher.BeginInvoke(new Action(FitColumns), System.Windows.Threading.DispatcherPriority.Loaded);
            Grid.RowHeight = 28;
            ApplyToolbarLabels();
        }

        void ApplyToolbarLabels()
        {
            bool labels = App.Settings.ToolbarLabels;
            MiToolbarText.IsChecked = labels;
            foreach (var b in _toolItems.OfType<Button>().Append(MoreBtn))
            {
                b.Width = labels ? 78 : 44;
                if (b.Template?.FindName("PART_none", b) == null) { }
            }
            Localize();
            FitToolbar();
        }

        void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            App.Settings.CategoriesWidth = (int)CatCol.ActualWidth;
            M.MarkDirty();
        }

        void ToggleCats_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.ShowCategories = !App.Settings.ShowCategories;
            M.MarkDirty();
            if (!App.Settings.ShowCategories && Motion.On) { Motion.Fade(CatPanel, 1, 0, 140, ApplyLayoutSettings); return; }   // 70. fade, then fold away
            ApplyLayoutSettings();
        }

        void ToggleLabels_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.ToolbarLabels = !App.Settings.ToolbarLabels;
            ApplyToolbarLabels(); M.MarkDirty();
        }

        /// <summary>Hide the right-most toolbar buttons that do not fit and offer them in a "More" menu.</summary>
        void FitToolbar()
        {
            if (!IsLoaded) return;
            double avail = ToolPanel.Parent is FrameworkElement host ? host.ActualWidth : ActualWidth;
            if (avail <= 0) return;
            double btnW = App.Settings.ToolbarLabels ? 78 : 44;
            double need = _toolItems.Sum(f => f is Button ? btnW : 11);
            _hiddenTools.Clear();
            if (need <= avail)
            {
                foreach (var f in _toolItems) f.Visibility = Visibility.Visible;
                MoreBtn.Visibility = Visibility.Collapsed;
                return;
            }
            double used = btnW; // room for "More"
            bool overflow = false;
            foreach (var f in _toolItems)
            {
                double w = f is Button ? btnW : 11;
                if (!overflow && used + w <= avail) { f.Visibility = Visibility.Visible; used += w; }
                else
                {
                    overflow = true;
                    f.Visibility = Visibility.Collapsed;
                    if (f is Button b) _hiddenTools.Add(b);
                }
            }
            // never end the visible row with a separator
            var lastVisible = _toolItems.LastOrDefault(f => f.Visibility == Visibility.Visible);
            if (lastVisible is Border) lastVisible.Visibility = Visibility.Collapsed;
            MoreBtn.Visibility = _hiddenTools.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e) => FitToolbar();

        void More_Click(object sender, RoutedEventArgs e)
        {
            var cm = new ContextMenu { PlacementTarget = MoreBtn, Placement = PlacementMode.Bottom };
            foreach (var b in _hiddenTools)
            {
                var mi = new MenuItem { Header = b.Content ?? b.ToolTip, IsEnabled = b.IsEnabled };
                var target = b;
                mi.Click += (_, _) => target.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, target));
                cm.Items.Add(mi);
            }
            cm.IsOpen = true;
        }

        /// <summary>On narrow windows drop the less important columns so names stay readable.</summary>
        bool _narrowCats;
        void FitColumns()
        {
            double w = Grid.ActualWidth;
            if (w <= 0) return;
            ColDesc.Visibility = w > 900 ? Visibility.Visible : Visibility.Collapsed;
            ColLast.Visibility = w > 760 ? Visibility.Visible : Visibility.Collapsed;
            ColEta.Visibility = w > 600 ? Visibility.Visible : Visibility.Collapsed;
            ColSpeed.Visibility = w > 470 ? Visibility.Visible : Visibility.Collapsed;
            ColSize.Visibility = w > 400 ? Visibility.Visible : Visibility.Collapsed;
            // search box shrinks with the window, categories fold away on small windows
            SearchHost.Width = ActualWidth < 700 ? 140 : ActualWidth < 900 ? 180 : 230;
            bool narrow = ActualWidth < 760;
            if (narrow != _narrowCats && App.Settings.ShowCategories)
            {
                _narrowCats = narrow;
                CatCol.Width = narrow ? new GridLength(0) : new GridLength(Math.Clamp(App.Settings.CategoriesWidth, 150, 360));
                CatCol.MinWidth = narrow ? 0 : 150;
                CatPanel.Visibility = Splitter.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // ---------------------------------------------------------------- categories tree
        void BuildNav()
        {
            var all = new NavEntry { Key = "s:all", LocKey = "All", IconKind = "cat_all" };
            foreach (var c in App.Settings.Categories)
                all.Children.Add(new NavEntry { Key = "c:" + c.Name, LocKey = c.Name == "Video" ? "Videos" : c.Name, Level = 1, Parent = all, IconKind = FileKinds.ForCategory(c.Name) });
            var unfinished = new NavEntry { Key = "s:unfinished", LocKey = "Unfinished", IconKind = "cat_unfinished" };
            var finished = new NavEntry { Key = "s:finished", LocKey = "Finished", IconKind = "cat_done" };
            _queuesRoot = new NavEntry { Key = "h:queues", LocKey = "Queues", IconKind = "cat_queue" };
            _roots.AddRange(new[] { all, unfinished, finished, _queuesRoot });
            NavList.ItemsSource = _visible;
            RebuildQueues();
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
            var selKey = (NavList.SelectedItem as NavEntry)?.Key ?? _filter;
            _visible.Clear();
            foreach (var r in _roots)
            {
                _visible.Add(r);
                if (r.Expanded) foreach (var c in r.Children) _visible.Add(c);
            }
            NavList.SelectedItem = _visible.FirstOrDefault(n => n.Key == selKey) ?? _visible.FirstOrDefault(n => n.Key == "s:all");
            _navLock = false;
        }

        void Arrow_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is NavEntry n && n.Children.Count > 0)
            {
                n.Expanded = !n.Expanded;
                RefreshVisible();
                if (n.Expanded)   // 81. child branches slide in one after another
                    Dispatcher.BeginInvoke(() =>
                    {
                        int k = 0;
                        foreach (var c in n.Children)
                            if (NavList.ItemContainerGenerator.ContainerFromItem(c) is UIElement el) Ui.Entrance(el, 6, 160 + 30 * k++);
                    }, DispatcherPriority.Loaded);
                e.Handled = true;
            }
        }

        void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_navLock || NavList.SelectedItem is not NavEntry n) return;
            _filter = n.Key;
            _view.Refresh();
            Ui.FadeIn(Grid, 180);
            UpdateEmpty();
            UpdateSelectionButtons();
        }

        IEnumerable<NavEntry> AllNav() => _roots.Concat(_roots.SelectMany(r => r.Children));

        bool Matches(DownloadItem i)
        {
            if (!string.IsNullOrEmpty(_search) &&
                !(i.FileName?.Contains(_search, StringComparison.OrdinalIgnoreCase) == true || i.Url?.Contains(_search, StringComparison.OrdinalIgnoreCase) == true))
                return false;
            var parts = _filter.Split(':', 2);
            return parts[0] switch
            {
                "s" => parts[1] switch
                {
                    "unfinished" => i.Status != DownloadStatus.Completed,
                    "finished" => i.Status == DownloadStatus.Completed,
                    _ => true
                },
                "c" => string.Equals(i.Category, parts[1], StringComparison.OrdinalIgnoreCase),
                "h" => !string.IsNullOrEmpty(i.QueueId) && i.Status != DownloadStatus.Completed,
                "q" => i.QueueId == parts[1] && i.Status != DownloadStatus.Completed,
                _ => true
            };
        }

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

        void UpdateEmpty()
        {
            bool empty = _view.IsEmpty;
            Ui.Show(EmptyState, empty, 200);
            EmptyTitle.Text = string.IsNullOrEmpty(_search) ? Loc.T("EmptyList") : Loc.T("NoMatch");
            EmptySub.Text = string.IsNullOrEmpty(_search) ? Loc.T("Welcome") : "";
        }

        /// <summary>Bring the window up and select an existing download (used by duplicate detection).</summary>
        public void Reveal(DownloadItem item)
        {
            App.ShowMain();
            _search = ""; SearchBox.Text = "";
            NavList.SelectedItem = _visible.FirstOrDefault(n => n.Key == "s:all");
            _view.Refresh();
            Grid.SelectedItem = item;
            Grid.ScrollIntoView(item);
            Grid.Focus();
        }

        // ---------------------------------------------------------------- texts
        void Localize()
        {
            foreach (var n in AllNav()) if (n.LocKey != null) n.Label = Loc.T(n.LocKey);
            CatHeader.Text = Loc.T("CategoriesTitle");
            ColName.Header = Loc.T("ColName"); ColSize.Header = Loc.T("ColSize"); ColStatus.Header = Loc.T("ColStatus");
            ColEta.Header = Loc.T("ColEta"); ColSpeed.Header = Loc.T("ColTransfer"); ColLast.Header = Loc.T("ColLastTry"); ColDesc.Header = Loc.T("Description");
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
            // approved clean-up: these live in the Properties window / double-click now
            CmScan.Visibility = CmHash.Visibility = CmProgress.Visibility = Visibility.Collapsed;

            bool labels = App.Settings.ToolbarLabels;
            void T(Button b, string key) { b.Content = labels ? Loc.T(key) : null; b.ToolTip = Loc.T(key); }
            T(TbAdd, "AddUrl"); T(TbTorrent, "Torrent"); T(TbResume, "Resume"); T(TbStop, "Stop"); T(TbStopAll, "StopAll"); T(TbDelete, "Delete");
            T(TbDelDone, "DeleteCompleted"); T(TbOptions, "Options"); T(TbScheduler, "Scheduler"); T(TbStartQ, "StartQueue");
            T(TbStopQ, "StopQueue"); T(TbNewQ, "NewQueue"); T(TbGrabber, "Grabber"); T(TbVideo, "Video"); T(MoreBtn, "More");
            TitleText.Text = Loc.T("AppName");
            SearchBox.Tag = Loc.T("Search");
            LimiterToggle.ToolTip = Loc.T("SpeedPopup");
            BuildAfterMenu();
            foreach (var i in M.Items) i.RefreshTexts();
            UpdateStats();
            UpdateEmpty();
        }

        void BuildAfterMenu()
        {
            MiAfter.Items.Clear();
            foreach (PostAction p in Enum.GetValues(typeof(PostAction)))
            {
                var mi = new MenuItem { Header = Loc.T("pa_" + p), IsChecked = M.AfterAllDone == p, Tag = M.AfterAllDone == p ? "\uE73E" : "" };
                var pp = p;
                mi.Click += (_, _) => M.AfterAllDone = pp;
                MiAfter.Items.Add(mi);
            }
        }

        void UpdateStats()
        {
            long sp = M.TotalSpeed;
            Motion.SetTweenText(SpeedBig, Util.FormatSize(sp) + "/s");   // 27. speed glides
            var limit = App.Settings.SpeedLimitEnabled ? Loc.F("Limited", Util.FormatSize(App.Settings.GlobalSpeedLimit * 1024) + "/s") : Loc.T("Unlimited");
            Motion.SetTweenText(SpeedSub, Loc.F("ActiveCount", M.ActiveCount) + "  ·  " + limit);   // 80
            bool on = App.Bridge.Running;
            StatusLeft.Text = !App.Settings.BrowserIntegration ? Loc.T("BridgeDisabled") : on ? Loc.T("BridgeOn") : Loc.T("BridgeOff");
            BridgeDot.Fill = (Brush)FindResource(!App.Settings.BrowserIntegration ? "TextDimBrush" : on ? "SuccessBrush" : "ErrorBrush");
            if (_bridgeOn != on) { _bridgeOn = on; UpdateBridgeDot(); }
            var right = Loc.F("TotalSpeed", Util.FormatSize(sp) + "/s");
            if (App.Settings.QuotaEnabled) right = Loc.F("QuotaUsed", Util.FormatSize(App.Settings.QuotaUsedBytes) + " / " + Util.FormatSize(App.Settings.QuotaMB * 1024 * 1024)) + "   ·   " + right;
            StatusRight.Text = right;
            ScheduleCounts();
        }

        void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            _search = SearchBox.Text.Trim();
            SearchBusy(M.Items.Count > 1500);             // 62. big lists: show we're working
            _searchTimer.Stop(); _searchTimer.Start();   // debounce: filter once typing pauses
        }

        // ---------------------------------------------------------------- selection helpers
        List<DownloadItem> Sel => Grid.SelectedItems.Cast<DownloadItem>().ToList();
        DownloadItem One => Grid.SelectedItem as DownloadItem;

        void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

        void UpdateSelectionButtons()
        {
            var sel = Sel;
            TbResume.IsEnabled = sel.Any(i => i.Status != DownloadStatus.Completed && !M.IsRunning(i));
            TbStop.IsEnabled = sel.Any(i => M.IsRunning(i) || i.Status == DownloadStatus.Queued);
            TbDelete.IsEnabled = sel.Count > 0;
        }

        static string SafeClipboard()
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; } catch { return ""; }
        }

        void AddTorrent_Click(object sender, RoutedEventArgs e) => TorrentWindow.Open(null);

        void AddUrl_Click(object sender, RoutedEventArgs e)
        {
            var t = SafeClipboard();
            AddUrlWindow.Open(Util.IsUrl(t) ? t : "");
        }
        void Resume_Click(object s, RoutedEventArgs e) { foreach (var i in Sel) M.Start(i); UpdateSelectionButtons(); }
        void Pause_Click(object s, RoutedEventArgs e) { foreach (var i in Sel) M.Pause(i); UpdateSelectionButtons(); }
        void StopAll_Click(object s, RoutedEventArgs e) { M.PauseAll(); UpdateSelectionButtons(); }
        void Delete_Click(object s, RoutedEventArgs e)
        {
            var sel = Sel; if (sel.Count == 0) return;
            if (Dialog.Confirm(Loc.F("ConfirmDelete", sel.Count))) Motion.RemoveRows(Grid, sel, () => M.Remove(sel, false));
        }
        void DeleteFile_Click(object s, RoutedEventArgs e)
        {
            var sel = Sel; if (sel.Count == 0) return;
            if (Dialog.Confirm(Loc.F("ConfirmDeleteFile", sel.Count))) Motion.RemoveRows(Grid, sel, () => M.Remove(sel, true));
        }
        void DeleteCompleted_Click(object s, RoutedEventArgs e)
        {
            var done = M.Items.Where(i => i.Status == DownloadStatus.Completed).ToList();
            if (done.Count > 0 && Dialog.Confirm(Loc.F("ConfirmDelete", done.Count))) Motion.RemoveRows(Grid, done, () => M.Remove(done, false));
        }
        void Scheduler_Click(object s, RoutedEventArgs e) => QueueWindow.Open(CurrentQueue(), schedule: true);
        void QueueManager_Click(object s, RoutedEventArgs e) => QueueWindow.Open(CurrentQueue());
        void NewQueue_Click(object s, RoutedEventArgs e)
        {
            var q = M.NewQueue(null);
            RebuildQueues();
            QueueWindow.Open(q);
        }
        void StartQueue_Click(object s, RoutedEventArgs e) { var q = CurrentQueue(); if (q != null) M.StartQueue(q); RebuildQueues(); }
        void StopQueue_Click(object s, RoutedEventArgs e) { var q = CurrentQueue(); if (q != null) M.StopQueue(q); RebuildQueues(); }
        DownloadQueue CurrentQueue() => M.Queues.FirstOrDefault(q => _filter == "q:" + q.Id) ?? M.Queues.FirstOrDefault();
        void Video_Click(object s, RoutedEventArgs e) => VideoWindow.Open("", null);
        void Grabber_Click(object s, RoutedEventArgs e) => new GrabberWindow().Show();
        void Batch_Click(object s, RoutedEventArgs e) => new BatchWindow { Owner = this }.ShowDialog();
        void Settings_Click(object s, RoutedEventArgs e)
        {
            new SettingsWindow { Owner = this }.ShowDialog();
            LimiterToggle.IsChecked = App.Settings.SpeedLimitEnabled;
            UpdateStats();
        }

        void Open_Click(object s, RoutedEventArgs e) { if (One != null && File.Exists(One.FullPath)) Util.OpenShell(One.FullPath); }
        void OpenFolder_Click(object s, RoutedEventArgs e) { if (One != null) Util.ShowInFolder(File.Exists(One.FullPath) ? One.FullPath : Path.Combine(One.SaveFolder ?? "", ".")); }
        void Redownload_Click(object s, RoutedEventArgs e) { foreach (var i in Sel) M.Redownload(i); }
        void ShowProgress_Click(object s, RoutedEventArgs e) { if (One != null) ProgressWindow.ShowFor(One); }
        void CopyUrl_Click(object s, RoutedEventArgs e)
        {
            if (Sel.Count == 0) return;
            App.ClipMonitor.Suppress = true;
            try { Clipboard.SetText(string.Join(Environment.NewLine, Sel.Select(i => i.Url))); Flash(Loc.T("LinkCopied")); } catch { }
        }
        void Properties_Click(object s, RoutedEventArgs e) { if (One != null) AddUrlWindow.OpenProperties(One); }
        void RefreshAddress_Click(object s, RoutedEventArgs e)
        {
            var i = One; if (i == null) return;
            var nu = Dialog.Prompt(Loc.T("RefreshAddress"), Loc.T("NewUrlPrompt"), i.Url);
            if (string.IsNullOrWhiteSpace(nu) || !Util.IsUrl(nu.Trim())) return;
            bool was = M.IsRunning(i); M.Pause(i); i.Url = nu.Trim(); M.MarkDirty();
            Flash(Loc.T("LinkUpdated"), spin: was);
            if (was) Dispatcher.BeginInvoke(() => M.Start(i), DispatcherPriority.Background);
        }
        void Scan_Click(object s, RoutedEventArgs e) { if (One != null) AddUrlWindow.OpenProperties(One); }
        void Hash_Click(object s, RoutedEventArgs e) { if (One != null) AddUrlWindow.OpenProperties(One); }

        void RowMenu_Opened(object sender, RoutedEventArgs e)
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
                mi.Click += (_, _) => { foreach (var i in Sel) i.QueueId = qq.Id; M.MarkDirty(); UpdateCounts(); _view.Refresh(); };
                MoveQueueMenu.Items.Add(mi);
            }
        }

        void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is DownloadItem i)
            {
                if (i.Status == DownloadStatus.Completed && File.Exists(i.FullPath)) Util.OpenShell(i.FullPath);
                else ProgressWindow.ShowFor(i);
            }
        }

        void Grid_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete) { if (Keyboard.Modifiers == ModifierKeys.Shift) DeleteFile_Click(null, null); else Delete_Click(null, null); e.Handled = true; }
            else if (e.Key == Key.Enter) { var i = One; if (i != null) { if (i.Status == DownloadStatus.Completed) Open_Click(null, null); else ProgressWindow.ShowFor(i); } e.Handled = true; }
            else if (e.Key == Key.Space) { foreach (var i in Sel) { if (M.IsRunning(i)) M.Pause(i); else if (i.Status != DownloadStatus.Completed) M.Start(i); } UpdateSelectionButtons(); e.Handled = true; }
        }

        void Limiter_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.SpeedLimitEnabled = LimiterToggle.IsChecked == true;
            if (App.Settings.SpeedLimitEnabled && App.Settings.GlobalSpeedLimit <= 0) App.Settings.GlobalSpeedLimit = 512;
            M.ApplyLimits(); M.MarkDirty(); UpdateStats();
            App.RefreshTray();
        }
        void MenuLimiter_Click(object s, RoutedEventArgs e) { LimiterToggle.IsChecked = !(LimiterToggle.IsChecked == true); Limiter_Click(null, null); }

        void UpdateUiVisible()
        {
            DownloadManager.UiVisible = IsVisible && WindowState != WindowState.Minimized;
            Motion.AppVisible = DownloadManager.UiVisible;   // 85, 86. decorative loops pause when minimised / in tray
        }

        // ---------------------------------------------------------------- small motion helpers
        bool? _bridgeOn;
        void UpdateBridgeDot() => Motion.Breathe(BridgeDot, _bridgeOn == true && App.Settings.BrowserIntegration, 0.35);   // 82

        void SearchBusy(bool on)
        {
            SearchSpin.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            SearchIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            Motion.Spin(SearchSpin, on);
        }

        void UpdateSearchCount()
        {
            bool show = !string.IsNullOrEmpty(_search);
            if (show) Motion.SetTweenText(SearchCount, _view.Cast<object>().Count().ToString(System.Globalization.CultureInfo.InvariantCulture));   // 65
            Motion.Fade(SearchCount, SearchCount.Opacity, show ? 1 : 0, 180);
        }

        void DropHint(bool on)
        {
            if (on == (DropZone.Visibility == Visibility.Visible)) return;
            DropText.Text = Loc.T("DropHere");
            Ui.Show(DropZone, on, 160);   // 77
            if (on && Motion.Decorative)   // 78. marching dashes
            {
                var a = new System.Windows.Media.Animation.DoubleAnimation(0, -18, new Duration(TimeSpan.FromSeconds(0.8))) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
                DropDash.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, a);
            }
            else DropDash.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
        }

        DispatcherTimer _flashTimer;
        /// <summary>40, 49, 76. A small chip rises from the bottom of the list, then fades.</summary>
        public void Flash(string text, bool spin = false)
        {
            FlashText.Text = text;
            FlashIcon.Text = spin ? "\uE72C" : "\uE73E";
            FlashIcon.Foreground = (Brush)FindResource(spin ? "AccentBrush" : "SuccessBrush");
            Motion.Spin(FlashIcon, spin);
            FlashChip.Visibility = Visibility.Visible;
            Motion.Fade(FlashChip, 0, 1, 180);
            if (Motion.On) FlashY.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(12, 0, Motion.D(240)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            _flashTimer?.Stop();
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(spin ? 2.2 : 1.6) };
            _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); Motion.Fade(FlashChip, 1, 0, 260, () => { FlashChip.Visibility = Visibility.Collapsed; Motion.Spin(FlashIcon, false); }); };
            _flashTimer.Start();
        }

        void ResumeAll_Click(object s, RoutedEventArgs e) => M.ResumeAll();
        void Exit_Click(object s, RoutedEventArgs e) => App.ExitApp();
        void ShowLog_Click(object sender, RoutedEventArgs e) => LogWindow.Open();

        async void CheckUpdates_Click(object s, RoutedEventArgs e)
        {
            try { var u = await Updater.CheckAsync(); if (u == null) Dialog.Info(Loc.T("UpToDate")); else if (Dialog.Confirm(Loc.F("UpdateAvailable", u.version))) Updater.Install(u); }
            catch (Exception ex) { Dialog.Info(Loc.F("UpdateFail", ex.Message)); }
        }
        void About_Click(object s, RoutedEventArgs e) => Dialog.Info(Loc.T("AboutText") + "\n\n" + Loc.T("Developer") + "\n" + Loc.F("CurrentVersion", Updater.Current.ToString(3)), Loc.T("AppName"));

        void Export_Click(object s, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "QDM list (*.json)|*.json|Text links (*.txt)|*.txt", FileName = "qdm-downloads.json" };
            if (d.ShowDialog() != true) return;
            var items = M.Items.ToList();
            try
            {
                if (d.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) File.WriteAllLines(d.FileName, items.Select(i => i.Url));
                else File.WriteAllText(d.FileName, JsonSerializer.Serialize(items, Util.Json));
                Dialog.Info(Loc.F("ExportDone", items.Count));
            }
            catch (Exception ex) { Dialog.Info(ex.Message); }
        }

        void Import_Click(object s, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "QDM list / links|*.json;*.txt|All files|*.*" };
            if (d.ShowDialog() != true) return;
            int n = 0;
            try
            {
                if (d.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var list = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(d.FileName), Util.Json) ?? new();
                    var ids = new HashSet<string>(M.Items.Select(x => x.Id));
                    foreach (var i in list.Where(i => i != null && !ids.Contains(i.Id)))
                    { if (i.IsActive || i.Status == DownloadStatus.Queued) i.Status = DownloadStatus.Paused; M.Items.Add(i); n++; }
                    M.MarkDirty();
                }
                else { new BatchWindow(Util.ExtractUrls(File.ReadAllText(d.FileName)).Distinct()) { Owner = this }.ShowDialog(); return; }
            }
            catch (Exception ex) { Dialog.Info(ex.Message); return; }
            Dialog.Info(Loc.F("ImportDone", n));
        }

        // ------------------------------------------------------------ drag finished files out to Explorer / desktop / apps
        Point? _dragFrom;
        DownloadItem _keepSelectionFor;   // pressed on a row that is already part of a multi-selection
        void Grid_DragDown(object sender, MouseButtonEventArgs e)
        {
            _dragFrom = null; _keepSelectionFor = null;
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            if (row?.Item is not DownloadItem it || it.Status != DownloadStatus.Completed) return;
            _dragFrom = e.GetPosition(Grid);
            // WPF drops the rest of the selection on mouse-down; keep it so all selected files can be dragged together.
            if (row.IsSelected && Grid.SelectedItems.Count > 1) { _keepSelectionFor = it; e.Handled = true; row.Focus(); }
        }
        void Grid_DragUp(object sender, MouseButtonEventArgs e)
        {
            // a plain click (no drag) on a multi-selection selects just that row, like Explorer
            if (_keepSelectionFor != null) { Grid.SelectedItems.Clear(); Grid.SelectedItem = _keepSelectionFor; }
            _keepSelectionFor = null; _dragFrom = null;
        }
        void Grid_DragMove(object sender, MouseEventArgs e)
        {
            if (_dragFrom == null || e.LeftButton != MouseButtonState.Pressed) { _dragFrom = null; _keepSelectionFor = null; return; }
            if (!FileDrag.Moved(_dragFrom.Value, e.GetPosition(Grid))) return;
            _dragFrom = null; _keepSelectionFor = null;
            var under = FindParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as DownloadItem;
            var items = Sel.Where(i => i.Status == DownloadStatus.Completed).ToList();
            if (under != null && !items.Contains(under)) items = new List<DownloadItem> { under };
            if (items.Count == 0) return;
            if (FileDrag.Start(Grid, items.Select(i => i.FullPath))) e.Handled = true;
            else App.Notify(Loc.T("FileMissing"), string.Join("\n", items.Select(i => i.FileName).Take(3)), true);
        }
        static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            string text = null;
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] tf && tf.Any(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)))
                { foreach (var f in tf.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))) TorrentWindow.Open(f); return; }
                if (e.Data.GetDataPresent(DataFormats.UnicodeText)) text = e.Data.GetData(DataFormats.UnicodeText) as string;
                else if (e.Data.GetDataPresent("UniformResourceLocatorW")) { using var ms = e.Data.GetData("UniformResourceLocatorW") as MemoryStream; text = ms == null ? null : System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0'); }
                else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && files[0].EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) text = File.ReadAllText(files[0]);
            }
            catch { }
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) { TorrentWindow.Open(text.Trim()); return; }
            var urls = Util.ExtractUrls(text).Distinct().ToList();
            if (urls.Count == 1) AddUrlWindow.Open(urls[0]);
            else if (urls.Count > 1) new BatchWindow(urls) { Owner = this }.ShowDialog();
        }

        // ---------------------------------------------------------------- window chrome
        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object s, RoutedEventArgs e) => Close();

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            FitToolbar(); FitColumns();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (WindowState == WindowState.Normal) { App.Settings.WindowWidth = Width; App.Settings.WindowHeight = Height; }
            M.Save();
            if (App.Settings.MinimizeToTray && !App.Exiting) { e.Cancel = true; Hide(); return; }
            base.OnClosing(e);
            if (!App.Exiting) App.ExitApp();
        }
    }
}
