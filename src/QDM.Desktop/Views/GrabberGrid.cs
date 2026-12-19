using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>One column of a <see cref="GrabberGrid"/> (WPF DataGridColumn): fixed pixel width or star share,
    /// header text, cell factory and the value it sorts by (null = not sortable).</summary>
    public class GridCol
    {
        public string Header;
        public double Width;               // pixels (when Star == 0)
        public double Star;                // star share (WPF "2*")
        public double MinWidth = 20;
        public Func<GrabbedFile, Control> Cell;
        public Func<GrabbedFile, IComparable> SortKey;
        internal double Actual;
        internal Border HeaderBorder; internal TextBlock HeaderText; internal Glyph SortGlyph;
    }

    /// <summary>
    /// The WPF DataGrid as used by the grabber and batch windows: SidebarBrush column headers (Padding 8,6, borders 0,0,1,1,
    /// hover, 9px accent sort arrow E70E / E70D), click to sort (ascending, then descending), drag the header edge to resize,
    /// rows of a fixed height with hover fade and AccentSoft selection (QRowItem), cells padded 8,0.
    /// Rows are a filtered + sorted copy of the source collection, kept in step as the source grows.
    /// </summary>
    public class GrabberGrid : DockPanel
    {
        public readonly List<GridCol> Columns = new();
        public readonly ListBox List = new() { Classes = { "Grid" }, SelectionMode = SelectionMode.Multiple };
        readonly ObservableCollection<GrabbedFile> _view = new();
        readonly Grid _header = new();
        readonly Border _filler;
        readonly HashSet<RowPanel> _rows = new();
        ObservableCollection<GrabbedFile> _source;
        Func<GrabbedFile, bool> _filter;
        GridCol _sortCol; bool _desc;
        public double RowHeight { get; set; } = 36;

        /// <summary>The rows currently shown (after filter and sort), in display order.</summary>
        public IReadOnlyList<GrabbedFile> Visible => _view;

        public GrabberGrid()
        {
            DockPanel.SetDock(_header, Dock.Top);
            Children.Add(_header);
            Children.Add(List);
            List.ItemsSource = _view;
            List.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<GrabbedFile>((f, _) => f == null ? new Panel() : BuildRow(f), false);
            List.ContainerPrepared += (_, e) => { if (e.Container is ListBoxItem li) { li.MinHeight = RowHeight; li.Height = RowHeight; } };
            SizeChanged += (_, _) => Relayout();
            List.SizeChanged += (_, _) => Relayout();
            // the rows share the viewport with the slim vertical scrollbar: re-fit the columns when it comes or goes
            List.Loaded += (_, _) =>
            {
                var sv = List.FindDescendantOfType<ScrollViewer>();
                if (sv != null) sv.PropertyChanged += (_, e) => { if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty) Relayout(); };
                Relayout();
            };
            // header filler over the scrollbar (WPF DataGrid's filler column header)
            _header.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            _filler = new Border { Classes = { "ColHeader" }, BorderThickness = new Thickness(0, 0, 0, 1), Cursor = Cursor.Default };
            _filler.Bind(Border.BackgroundProperty, _filler.GetResourceObservable("SidebarBrush"));   // no hover on the filler
            _header.Children.Add(_filler);
        }

        public void AddColumn(GridCol c)
        {
            Columns.Add(c);
            var text = new TextBlock { Text = c.Header };
            var arrow = new Glyph { Size = 9, Margin = new Thickness(6, 0, 0, 0), IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            arrow.Bind(Glyph.ForegroundProperty, arrow.GetResourceObservable("AccentBrush"));
            var bd = new Border { Classes = { "ColHeader" }, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, arrow } } };
            c.HeaderBorder = bd; c.HeaderText = text; c.SortGlyph = arrow;
            // right gripper (6px, invisible, SizeWE) like WPF's PART_RightHeaderGripper
            var grip = new Border { Width = 6, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, Cursor = new Cursor(StandardCursorType.SizeWestEast) };
            var cell = new Panel { Children = { bd, grip } };
            int idx = Columns.Count - 1;
            Grid.SetColumn(cell, idx);
            _header.ColumnDefinitions.Insert(idx, new ColumnDefinition(0, GridUnitType.Pixel));
            Grid.SetColumn(_filler, idx + 1);
            _header.Children.Add(cell);
            bd.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left && c.SortKey != null) SortBy(c); };
            double startX = 0, startW = 0; bool drag = false;
            grip.PointerPressed += (_, e) => { drag = true; startX = e.GetPosition(this).X; startW = c.Actual; e.Pointer.Capture(grip); e.Handled = true; };
            grip.PointerMoved += (_, e) =>
            {
                if (!drag) return;
                var dx = e.GetPosition(this).X - startX;
                if (FlowDirection == FlowDirection.RightToLeft) dx = -dx;
                var w = Math.Max(c.MinWidth, startW + dx);
                // resizing turns a star column into a fixed one (as WPF does) and keeps the others as they are
                foreach (var o in Columns) if (o.Star > 0 && o != c) { o.Width = o.Actual; o.Star = 0; }
                c.Star = 0; c.Width = w;
                Relayout();
            };
            grip.PointerReleased += (_, e) => { drag = false; e.Pointer.Capture(null); e.Handled = true; };
        }

        public void SetHeader(int i, string text) => Columns[i].HeaderText.Text = text;

        void Relayout()
        {
            double total = Math.Max(0, List.Bounds.Width > 0 ? List.Bounds.Width : Bounds.Width);
            // leave room for the slim vertical scrollbar when it shows (it sits beside the content)
            var sv = List.FindDescendantOfType<ScrollViewer>();
            if (sv != null && sv.Viewport.Width > 0 && sv.Extent.Height > sv.Viewport.Height + 0.5) total = Math.Min(total, sv.Viewport.Width);
            double fixedW = Columns.Where(c => c.Star <= 0).Sum(c => c.Width);
            double stars = Columns.Where(c => c.Star > 0).Sum(c => c.Star);
            double left = Math.Max(0, total - fixedW);
            foreach (var c in Columns) c.Actual = c.Star > 0 ? Math.Max(c.MinWidth, left * c.Star / stars) : c.Width;
            for (int i = 0; i < Columns.Count; i++) _header.ColumnDefinitions[i].Width = new GridLength(Columns[i].Actual);
            foreach (var r in _rows) r.InvalidateMeasure();
        }

        internal double[] Widths => Columns.Select(c => c.Actual).ToArray();

        Control BuildRow(GrabbedFile f)
        {
            var p = new RowPanel(this);
            foreach (var c in Columns) p.Children.Add(c.Cell(f));
            p.AttachedToVisualTree += (_, _) => _rows.Add(p);
            p.DetachedFromVisualTree += (_, _) => _rows.Remove(p);
            return p;
        }

        // ---------- source, filter, sort ----------
        public void SetSource(ObservableCollection<GrabbedFile> src)
        {
            if (_source != null) _source.CollectionChanged -= OnSource;
            _source = src; _source.CollectionChanged += OnSource;
            Rebuild();
        }

        public void SetFilter(Func<GrabbedFile, bool> f) { _filter = f; Rebuild(); }

        void OnSource(object s, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
            {
                foreach (GrabbedFile f in e.NewItems)
                {
                    if (_filter != null && !_filter(f)) continue;
                    if (_sortCol == null) _view.Add(f);
                    else { int i = 0; while (i < _view.Count && Compare(_view[i], f) <= 0) i++; _view.Insert(i, f); }
                }
            }
            else Rebuild();
        }

        int Compare(GrabbedFile a, GrabbedFile b)
        {
            var ka = _sortCol.SortKey(a); var kb = _sortCol.SortKey(b);
            int r = ka == null ? (kb == null ? 0 : -1) : kb == null ? 1 : ka.CompareTo(kb);
            return _desc ? -r : r;
        }

        public void Rebuild()
        {
            IEnumerable<GrabbedFile> rows = (IEnumerable<GrabbedFile>)_source ?? Array.Empty<GrabbedFile>();
            if (_filter != null) rows = rows.Where(_filter);
            if (_sortCol != null) { var l = rows.ToList(); var cmp = Comparer<GrabbedFile>.Create(Compare); rows = l.OrderBy(x => x, cmp); }
            var keep = List.SelectedItems?.Cast<GrabbedFile>().ToList() ?? new();
            _view.Clear();
            foreach (var r in rows) _view.Add(r);
            foreach (var k in keep) if (_view.Contains(k)) List.SelectedItems.Add(k);
        }

        void SortBy(GridCol c)
        {
            _desc = _sortCol == c && !_desc;
            _sortCol = c;
            foreach (var o in Columns) o.SortGlyph.IsVisible = o == c;
            c.SortGlyph.Code = _desc ? "\uE70D" : "\uE70E";
            Rebuild();
        }

        // ---------- cell helpers ----------
        /// <summary>WPF DataGridTextColumn cell: TextBlock with 8,0 padding (LTR when the value is a URL / file name).</summary>
        public static Control TextCell(Func<string> value, bool ltr = false, IObservable<object> brush = null)
        {
            var t = new TextBlock { Text = value(), Classes = { "Cell" } };
            if (ltr) { t.FlowDirection = FlowDirection.LeftToRight; t.TextAlignment = TextAlignment.Left; }
            return t;
        }

        /// <summary>Editable text cell (non read-only DataGridTextColumn): double-click to edit, Enter / focus loss commits, Esc cancels.</summary>
        public static Control EditCell(Func<string> get, Action<string> set)
        {
            var host = new Panel { Background = Brushes.Transparent };
            var t = new TextBlock { Text = get(), Classes = { "Cell" }, FlowDirection = FlowDirection.LeftToRight };
            host.Children.Add(t);
            host.DoubleTapped += (_, e) =>
            {
                if (host.Children.Count > 1) return;
                var box = new TextBox { Text = get(), FlowDirection = FlowDirection.LeftToRight, Padding = new Thickness(7, 2), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0) };
                bool done = false;
                void End(bool commit)
                {
                    if (done) return; done = true;
                    if (commit && box.Text != get()) set(box.Text);
                    t.Text = get(); t.IsVisible = true; host.Children.Remove(box);
                }
                box.KeyDown += (_, k) => { if (k.Key == Key.Enter) { End(true); k.Handled = true; } else if (k.Key == Key.Escape) { End(false); k.Handled = true; } };
                box.LostFocus += (_, _) => End(true);
                t.IsVisible = false; host.Children.Add(box);
                box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
                e.Handled = true;
            };
            return host;
        }

        /// <summary>WPF Tick check box bound two-way to GrabbedFile.Selected.</summary>
        public static Control CheckCell(GrabbedFile f)
        {
            var cb = new CheckBox { Classes = { "Tick" }, IsChecked = f.Selected, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bool sync = false;
            cb.IsCheckedChanged += (_, _) => { if (sync) return; f.Selected = cb.IsChecked == true; };
            void OnProp(object s, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName != nameof(GrabbedFile.Selected)) return;
                DownloadManager.Ui(() => { sync = true; cb.IsChecked = f.Selected; sync = false; });
            }
            cb.AttachedToVisualTree += (_, _) => { f.PropertyChanged -= OnProp; f.PropertyChanged += OnProp; sync = true; cb.IsChecked = f.Selected; sync = false; };
            cb.DetachedFromVisualTree += (_, _) => f.PropertyChanged -= OnProp;
            return cb;
        }

        /// <summary>Lays the cells of one row out on the grid's current column widths.</summary>
        sealed class RowPanel : Panel
        {
            readonly GrabberGrid _g;
            public RowPanel(GrabberGrid g) { _g = g; Background = Brushes.Transparent; }
            protected override Size MeasureOverride(Size avail)
            {
                var w = _g.Widths; double h = 0;
                for (int i = 0; i < Children.Count; i++) { Children[i].Measure(new Size(i < w.Length ? w[i] : 0, avail.Height)); h = Math.Max(h, Children[i].DesiredSize.Height); }
                return new Size(w.Sum(), h);
            }
            protected override Size ArrangeOverride(Size final)
            {
                var w = _g.Widths; double x = 0;
                for (int i = 0; i < Children.Count; i++) { var cw = i < w.Length ? w[i] : 0; Children[i].Arrange(new Rect(x, 0, cw, final.Height)); x += cw; }
                return final;
            }
        }
    }
}
