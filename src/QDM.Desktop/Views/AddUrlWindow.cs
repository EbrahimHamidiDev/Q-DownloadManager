using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QDM.Core;
using QDM.Desktop.Infra;

namespace QDM.Desktop.Views
{
    /// <summary>
    /// New download / Properties window (port of WPF AddUrlWindow.xaml): side column with type icon, size, resumable mark,
    /// reload + options; link / save-to / file name / description fields that reflow between wide and narrow layouts.
    /// Magnet / torrent links go to TorrentWindow, video pages to VideoWindow.
    /// </summary>
    public class AddUrlWindow : QWindow
    {
        readonly DownloadItem _item;
        readonly bool _edit;
        CancellationTokenSource _probeCts;
        readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
        bool _userNamed, _userFolder, _loading;
        static DownloadManager M => DownloadManager.Instance;

        // ---- parts
        readonly Grid _body = new() { Margin = new Thickness(16, 12, 16, 10), ColumnDefinitions = new ColumnDefinitions("104,14,*") };
        readonly StackPanel _side = new();
        readonly Panel _spinner = new() { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, RenderTransformOrigin = RelativePoint.Center };
        readonly RotateTransform _spinRot = new();
        readonly StackPanel _infoRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        readonly TextBlock _infoSize = new() { FontSize = 11.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, MaxWidth = 70, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly IconView _typeIcon = new() { Tile = true, Kind = "cat_general", Width = 28, Height = 28, Margin = new Thickness(8, 0, 0, 0) };
        readonly TextBlock _resumeMark = new() { Margin = new Thickness(8, 0), FontSize = 14, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = RelativePoint.Center };
        readonly Button _reloadBtn = new() { Width = 30, Height = 30, Padding = new Thickness(0) };
        readonly Button _optsBtn = new() { Width = 30, Height = 30, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0) };
        readonly Grid _fields = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto") };
        readonly TextBlock _lUrl = L("Link"), _lFolder = L("SaveTo"), _lName = L("FileName"), _lDesc = L("Description");
        readonly TextBox _urlBox = new() { FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 0, 6) };
        readonly Grid _folderRow = new() { Margin = new Thickness(0, 0, 0, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        readonly TextBox _folderBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox _nameBox = new() { Margin = new Thickness(0, 0, 0, 6) };
        readonly TextBox _descBox = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MaxHeight = 48 };
        // footer
        readonly Button _startBtn = new() { Classes = { "PrimaryBtn" }, MinWidth = 130, IsDefault = true, Margin = new Thickness(0, 2) };
        readonly Button _laterBtn = new() { Margin = new Thickness(8, 2), MinWidth = 100 };
        readonly Button _cancelBtn = new() { IsCancel = true, MinWidth = 86, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2) };
        // options panel (shown in its own dialog)
        readonly StackPanel _opts = new() { Margin = new Thickness(20, 16, 20, 8) };
        readonly ComboBox _catBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox _queueBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox _connBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly CheckBox _authCheck = new();
        readonly TextBox _userBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox _passBox = new() { Classes = { "Password" }, FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox _refBox = new() { FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 0, 10) };
        readonly TextBox _limitBox = new() { Text = "0", FlowDirection = FlowDirection.LeftToRight };
        readonly TextBox _hashBox = new() { FlowDirection = FlowDirection.LeftToRight };
        readonly StackPanel _fileTools = new() { IsVisible = false, Margin = new Thickness(0, 14, 0, 0) };
        readonly Button _hashBtn = new();
        readonly TextBlock _hashVerdict = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        readonly TextBlock _hashResult = new() { FontFamily = new FontFamily("Consolas, DejaVu Sans Mono, Menlo, monospace"), FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight };
        readonly Button _scanBtn = new();
        readonly TextBlock _scanResult = new() { Classes = { "Dim" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        readonly List<string> _catKeys = new();
        static readonly int[] ConnChoices = { 0, 1, 2, 4, 6, 8, 12, 16, 24, 32 };

        static TextBlock L(string key) => new() { Text = Loc.T(key), Classes = { "Label" } };
        static void BindRes(Control c, AvaloniaProperty p, string key) => c.Bind(p, c.GetResourceObservable(key));
        IBrush B(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : ThemeManager.Brush(key);

        public static bool IsVideoPage(string url) => VideoText.IsVideoSite(url);

        public static void Open(string url) => Open(new DownloadItem { Url = url ?? "" });

        public static void Open(DownloadItem prefill)
        {
            if (prefill == null) return;
            if (!string.IsNullOrEmpty(prefill.Url) && TorrentWindow.IsTorrentAddress(prefill.Url, prefill.FileName)) { TorrentWindow.Open(prefill.Url, prefill); return; }
            if (!string.IsNullOrEmpty(prefill.Url) && IsVideoPage(prefill.Url)) { VideoWindow.Open(prefill.Url, null, prefill); return; }
            var w = new AddUrlWindow(prefill, false) { ShowInTaskbar = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        /// <summary>Properties of an existing download (modal over the main window).</summary>
        public static void OpenProperties(DownloadItem item)
        {
            if (item == null) return;
            var w = new AddUrlWindow(item, true) { WindowStartupLocation = WindowStartupLocation.CenterOwner };
            _ = w.ShowAndWait(App.MainWin);
        }

        AddUrlWindow(DownloadItem item, bool edit)
        {
            _item = item; _edit = edit;
            Title = Loc.T("NewDownload");
            Width = 620; SizeToContent = SizeToContent.Height; MinWidth = 460; MinHeight = 220; CanResize = true;
            Build();

            _loading = true;
            _catKeys.Add("General"); _catBox.Items.Add(Loc.T("General"));
            foreach (var c in CoreHost.Settings.Categories) { _catKeys.Add(c.Name); _catBox.Items.Add(Loc.T(c.Name == "Video" ? "Videos" : c.Name)); }
            foreach (var q in M.Queues) _queueBox.Items.Add(q.Name);
            foreach (var n in ConnChoices) _connBox.Items.Add(n == 0 ? Loc.T("ConnDefault") : n.ToString(System.Globalization.CultureInfo.InvariantCulture));

            _urlBox.Text = item.Url;
            _nameBox.Text = item.FileName ?? "";
            _userNamed = !string.IsNullOrEmpty(item.FileName);
            var cat = string.IsNullOrEmpty(item.FileName) ? "General" : (edit ? item.Category : M.CategoryFor(item.FileName));
            _catBox.SelectedIndex = Math.Max(0, _catKeys.IndexOf(cat));
            _folderBox.Text = edit ? item.SaveFolder : (item.SaveFolder ?? M.FolderFor(cat));
            _userFolder = edit;
            var qi = M.Queues.ToList().FindIndex(q => q.Id == item.QueueId);
            _queueBox.SelectedIndex = qi >= 0 ? qi : 0;
            int want = edit ? item.Connections : 0;
            _connBox.SelectedIndex = Math.Max(0, Array.IndexOf(ConnChoices, want));
            _refBox.Text = item.Referer ?? "";
            _userBox.Text = item.Username ?? ""; _passBox.Text = item.Password ?? "";
            _authCheck.IsChecked = !string.IsNullOrEmpty(item.Username);
            _limitBox.Text = (item.SpeedLimit / 1024).ToString();
            _hashBox.Text = item.ExpectedHash ?? "";
            _descBox.Text = item.Description ?? "";
            if (item.TotalSize > 0) _infoSize.Text = Util.FormatSize(item.TotalSize);
            UpdateIcon();
            _loading = false;

            if (edit)
            {
                Title = Loc.T("Properties");
                ((TextBlock)_startBtn.Content).Text = Loc.T("Save");
                _laterBtn.IsVisible = false;
                _nameBox.IsEnabled = item.Status != DownloadStatus.Completed && !M.IsRunning(item);
                _folderBox.IsEnabled = _nameBox.IsEnabled;
                _fileTools.IsVisible = File.Exists(item.FullPath);
                _scanResult.Text = item.ScanResult ?? "";
            }
            _debounce.Tick += (_, _) => { _debounce.Stop(); _ = ProbeAsync(); };
            _nameBox.TextChanged += (_, _) => { if (!_loading) { _userNamed = true; UpdateIcon(); } };
            _folderBox.TextChanged += (_, _) => { if (!_loading) _userFolder = true; };
            _urlBox.TextChanged += (_, _) => UrlChanged();
            _catBox.SelectionChanged += (_, _) =>
            {
                if (_loading || _userFolder || _edit || _catBox.SelectedIndex < 0) return;
                _loading = true; _folderBox.Text = M.FolderFor(_catKeys[_catBox.SelectedIndex]); _loading = false;
            };
            Opened += (_, _) =>
            {
                if (string.IsNullOrEmpty(_urlBox.Text)) _urlBox.Focus();
                else if (!edit) { _ = ProbeAsync(); _startBtn.Focus(); }
                Reflow();
            };
            Closed += (_, _) => { _probeCts?.Cancel(); _debounce.Stop(); Tween.Stop(_spinner, "spin"); };
            _body.SizeChanged += (_, _) => Reflow();
            _fields.SizeChanged += (_, e) => { if (e.WidthChanged) Reflow(); };
        }

        void Build()
        {
            // ---- side column: spinner / size + type icon, resumable mark on a divider, reload + options
            var ring = new Ellipse { StrokeThickness = 3 }; BindRes(ring, Shape.StrokeProperty, "BorderBrush");
            var arc = new Avalonia.Controls.Shapes.Path { StrokeThickness = 3, StrokeLineCap = PenLineCap.Round, Data = Geometry.Parse("M 12,1.5 A 10.5,10.5 0 0 1 22.5,12") };
            BindRes(arc, Shape.StrokeProperty, "AccentBrush");
            _spinner.Children.Add(ring); _spinner.Children.Add(arc); _spinner.RenderTransform = _spinRot;
            BindRes(_infoSize, TextBlock.ForegroundProperty, "TextDimBrush");
            BindRes(_typeIcon, IconView.BrushProperty, "InkBrush");
            _infoRow.Children.Add(_infoSize); _infoRow.Children.Add(_typeIcon);
            var top = new Panel { Height = 28, Children = { _spinner, _infoRow } };
            var div = new Grid { Height = 22, Margin = new Thickness(0, 6, 0, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
            var d1 = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center }; BindRes(d1, Border.BackgroundProperty, "BorderBrush");
            var d2 = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center }; BindRes(d2, Border.BackgroundProperty, "BorderBrush");
            Grid.SetColumn(_resumeMark, 1); Grid.SetColumn(d2, 2);
            div.Children.Add(d1); div.Children.Add(_resumeMark); div.Children.Add(d2);
            _reloadBtn.Content = new Glyph { Code = "\uE72C", Size = 13 };
            _optsBtn.Content = new Glyph { Code = "\uE713", Size = 13 };
            ToolTip.SetTip(_reloadBtn, Loc.T("Reload")); ToolTip.SetTip(_optsBtn, Loc.T("DownloadOptions"));
            _reloadBtn.Click += (_, _) => _ = ProbeAsync();
            _optsBtn.Click += async (_, _) => await ShowOptions();
            _side.Children.Add(top); _side.Children.Add(div);
            _side.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _reloadBtn, _optsBtn } });

            // ---- fields
            var browse = new Button { Content = Loc.T("Browse"), Margin = new Thickness(8, 0, 0, 0) };
            browse.Click += async (_, _) => await Browse();
            Grid.SetColumn(browse, 1);
            _folderRow.Children.Add(_folderBox); _folderRow.Children.Add(browse);
            _descBox.PlaceholderText = Loc.T("Optional");
            ScrollViewer.SetVerticalScrollBarVisibility(_descBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            foreach (var c in new Control[] { _lUrl, _urlBox, _lFolder, _folderRow, _lName, _nameBox, _lDesc, _descBox }) _fields.Children.Add(c);
            Grid.SetColumn(_fields, 2);
            _body.Children.Add(_side); _body.Children.Add(_fields);

            // ---- footer
            _startBtn.Content = new TextBlock { Text = Loc.T("StartNow") };
            _laterBtn.Content = Loc.T("DownloadLater");
            _cancelBtn.Content = Loc.T("Cancel");
            _startBtn.Click += async (_, _) => await StartClick();
            _laterBtn.Click += async (_, _) => await LaterClick();
            _cancelBtn.Click += (_, _) => Close();
            var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 9) };
            BindRes(footer, Border.BorderBrushProperty, "BorderBrush");
            footer.Child = new Grid
            {
                Children =
                {
                    new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 96, 0), Children = { _startBtn, _laterBtn } },
                    _cancelBtn
                }
            };
            DockPanel.SetDock(footer, Dock.Bottom);

            // ---- options panel
            static Control Col(string key, Control box) => new StackPanel { Children = { L(key), box } };
            var g1 = new Grid { Margin = new Thickness(0, 0, 0, 10), ColumnDefinitions = new ColumnDefinitions("*,12,*,12,140") };
            var cq = Col("Queue", _queueBox); var cc = Col("Connections", _connBox);
            Grid.SetColumn(cq, 2); Grid.SetColumn(cc, 4);
            g1.Children.Add(Col("Category", _catBox)); g1.Children.Add(cq); g1.Children.Add(cc);
            _authCheck.Content = Loc.T("UseAuth");
            var g2 = new Grid { Margin = new Thickness(0, 6, 0, 10), ColumnDefinitions = new ColumnDefinitions("*,12,*") };
            var cp = Col("Password", _passBox); Grid.SetColumn(cp, 2);
            g2.Children.Add(Col("Username", _userBox)); g2.Children.Add(cp);
            g2.IsEnabled = false;
            _authCheck.IsCheckedChanged += (_, _) => g2.IsEnabled = _authCheck.IsChecked == true;
            var g3 = new Grid { ColumnDefinitions = new ColumnDefinitions("160,12,*") };
            var limLabel = L("SpeedLimitThis"); limLabel.TextWrapping = TextWrapping.Wrap;
            var ch = Col("Checksum", _hashBox); Grid.SetColumn(ch, 2);
            g3.Children.Add(new StackPanel { Children = { limLabel, _limitBox } }); g3.Children.Add(ch);
            _hashBtn.Content = Loc.T("VerifyHash"); _scanBtn.Content = Loc.T("ScanNow");
            BindRes(_hashResult, TextBlock.ForegroundProperty, "TextDimBrush");
            _hashBtn.Click += async (_, _) => await HashClick();
            _scanBtn.Click += async (_, _) => await ScanClick();
            var sep = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 12) }; BindRes(sep, Border.BackgroundProperty, "BorderBrush");
            _fileTools.Children.Add(sep);
            _fileTools.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _hashBtn, _hashVerdict } });
            _fileTools.Children.Add(_hashResult);
            _fileTools.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { _scanBtn, _scanResult } });
            _opts.Children.Add(g1); _opts.Children.Add(_authCheck); _opts.Children.Add(g2);
            _opts.Children.Add(L("Referer")); _opts.Children.Add(_refBox);
            _opts.Children.Add(g3); _opts.Children.Add(_fileTools);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _body };
            Content = new DockPanel { LastChildFill = true, Children = { footer, scroll } };
        }

        /// <summary>Plain ✓ / ✕ on the divider; the tooltip says what it means.</summary>
        void SetResume(bool ok, string tip)
        {
            _resumeMark.Text = ok ? "✓" : "✕";
            _resumeMark.Foreground = B(ok ? "SuccessBrush" : "ErrorBrush");
            ToolTip.SetTip(_resumeMark, tip);
            Motion.Pop(_resumeMark, 1.25, 280);
        }

        /// <summary>Category, queue, connections and the advanced fields open in their own small dialog.</summary>
        async Task ShowOptions()
        {
            var w = new QWindow { Title = Loc.T("DownloadOptions"), Width = 540, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var root = new StackPanel();
            root.Children.Add(_opts);
            var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12) };
            BindRes(bar, Border.BorderBrushProperty, "BorderBrush");
            var ok = new Button { Content = Loc.IsFa ? "تأیید" : "OK", Classes = { "PrimaryBtn" }, MinWidth = 100, IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left };
            ok.Click += (_, _) => w.Close();
            bar.Child = ok; root.Children.Add(bar);
            w.Content = root;
            await w.ShowAndWait(this);
            root.Children.Remove(_opts);
        }

        /// <summary>Responsive layout: wide = side column next to the fields; narrow = side column on top.
        /// Fields: on a roomy window each label sits beside its box; otherwise labels go on top.</summary>
        bool? _narrow; bool _inline = true; bool _reflowing;
        void Reflow()
        {
            if (_reflowing) return;
            _reflowing = true;
            try
            {
                bool narrow = _body.Bounds.Width > 0 && _body.Bounds.Width < 560;
                if (narrow != _narrow)
                {
                    _narrow = narrow;
                    if (narrow)
                    {
                        _body.ColumnDefinitions[0].Width = new GridLength(0);
                        _body.ColumnDefinitions[1].Width = new GridLength(0);
                        _body.RowDefinitions.Clear();
                        _body.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                        _body.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
                        Grid.SetRow(_side, 0); Grid.SetColumnSpan(_side, 3);
                        Grid.SetRow(_fields, 1); Grid.SetColumn(_fields, 0); Grid.SetColumnSpan(_fields, 3);
                        _side.Margin = new Thickness(0, 0, 0, 12);
                        _side.HorizontalAlignment = HorizontalAlignment.Stretch;
                    }
                    else
                    {
                        _body.ColumnDefinitions[0].Width = new GridLength(104);
                        _body.ColumnDefinitions[1].Width = new GridLength(14);
                        _body.RowDefinitions.Clear();
                        Grid.SetRow(_side, 0); Grid.SetColumnSpan(_side, 1);
                        Grid.SetRow(_fields, 0); Grid.SetColumn(_fields, 2); Grid.SetColumnSpan(_fields, 1);
                    }
                }
                double fw = _fields.Bounds.Width;
                bool inline = fw <= 0 ? !narrow : fw >= 430;
                bool changed = inline != _inline; _inline = inline;
                if (!narrow) _side.Margin = new Thickness(0, inline ? 0 : 22, 0, 0);
                var labels = new Control[] { _lUrl, _lFolder, _lName, _lDesc };
                var boxes = new Control[] { _urlBox, _folderRow, _nameBox, _descBox };
                for (int k = 0; k < 4; k++)
                {
                    var l = labels[k]; var b = boxes[k];
                    if (inline)
                    {
                        Grid.SetRow(l, k); Grid.SetColumn(l, 0); Grid.SetColumnSpan(l, 1);
                        Grid.SetRow(b, k); Grid.SetColumn(b, 1); Grid.SetColumnSpan(b, 1);
                        l.Margin = new Thickness(0, 5, 12, 6); l.VerticalAlignment = VerticalAlignment.Top;
                    }
                    else
                    {
                        Grid.SetRow(l, k * 2); Grid.SetColumn(l, 0); Grid.SetColumnSpan(l, 2);
                        Grid.SetRow(b, k * 2 + 1); Grid.SetColumn(b, 0); Grid.SetColumnSpan(b, 2);
                        l.Margin = new Thickness(2, 0, 2, 3);
                    }
                }
                _infoSize.MaxWidth = narrow ? 220 : 70;
                if (changed) Dispatcher.UIThread.Post(Reflow, DispatcherPriority.Render);
            }
            finally { _reflowing = false; }
        }

        void UpdateIcon()
        {
            var cat = M.CategoryFor(_nameBox.Text ?? "");
            _typeIcon.Kind = new DownloadItem { Category = cat, FileName = _nameBox.Text }.IconKind;
        }

        void UrlChanged()
        {
            if (_loading || _edit) return;
            var u = (_urlBox.Text ?? "").Trim();
            // a magnet link goes to the torrent window, a video page (YouTube, Aparat, ...) to the video window
            if (u.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                _debounce.Stop(); _probeCts?.Cancel();
                Dispatcher.UIThread.Post(() => { TorrentWindow.Open(u, null); Close(); });
                return;
            }
            if (Util.IsUrl(u) && IsVideoPage(u))
            {
                _debounce.Stop(); _probeCts?.Cancel();
                Dispatcher.UIThread.Post(() => { VideoWindow.Open(u, null, _item); Close(); });
                return;
            }
            _debounce.Stop(); _debounce.Start();
            UpdateIcon();
        }

        /// <summary>Spinner while checking; size + type icon fade in once the link answers.</summary>
        void ShowSpinner(bool on)
        {
            if (on)
            {
                _spinner.IsVisible = true; _infoRow.Opacity = 0;
                Tween.Run(_spinner, "spin", 0, 360, TimeSpan.FromMilliseconds(800), v => _spinRot.Angle = v, Ease.Linear, null, repeat: true);
            }
            else
            {
                Tween.Stop(_spinner, "spin");
                _spinner.IsVisible = false;
                if (Motion.On) Motion.Fade(_infoRow, 0, 1, 220); else _infoRow.Opacity = 1;
            }
        }

        async Task ProbeAsync()
        {
            var url = (_urlBox.Text ?? "").Trim();
            if (!Util.IsUrl(url)) return;
            _probeCts?.Cancel();
            _probeCts = new CancellationTokenSource();
            var ct = _probeCts.Token;
            ShowSpinner(true);
            _resumeMark.Text = "";
            var tmp = new DownloadItem { Url = url, Referer = _refBox.Text, Cookies = _item.Cookies, UserAgent = _item.UserAgent, Username = _authCheck.IsChecked == true ? _userBox.Text : null, Password = _passBox.Text };
            ProbeResult r;
            try { r = await Task.Run(() => Net.ProbeAsync(tmp, CoreHost.Settings, ct)); }
            catch (Exception ex) { if (ct.IsCancellationRequested) return; r = new ProbeResult { Error = ex.Message }; }
            if (ct.IsCancellationRequested) return;
            ShowSpinner(false);
            if (r.Error != null) { _infoSize.Text = "—"; ToolTip.SetTip(_infoSize, r.Error); SetResume(false, r.Error); return; }
            ToolTip.SetTip(_infoSize, null);
            _infoSize.Text = r.Size > 0 ? Util.FormatSize(r.Size) : "?";
            SetResume(r.Resumable, r.Resumable ? Loc.T("ResumeYes") : Loc.T("ResumeNo"));
            _item.TotalSize = r.Size;
            if (!_userNamed && !string.IsNullOrEmpty(r.FileName))
            {
                _loading = true;
                _nameBox.Text = r.FileName;
                var cat = M.CategoryFor(r.FileName);
                _catBox.SelectedIndex = Math.Max(0, _catKeys.IndexOf(cat));
                if (!_userFolder) _folderBox.Text = M.FolderFor(cat);
                _loading = false;
                UpdateIcon();
            }
        }

        async Task Browse()
        {
            IStorageFolder start = null;
            try { if (Directory.Exists(_folderBox.Text)) start = await StorageProvider.TryGetFolderFromPathAsync(_folderBox.Text); } catch { }
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Loc.T("SaveTo"), SuggestedStartLocation = start });
            if (r.Count > 0 && r[0].TryGetLocalPath() is string p) { _folderBox.Text = p; _userFolder = true; }
        }

        async Task<bool> Collect()
        {
            var url = (_urlBox.Text ?? "").Trim();
            if (!Util.IsUrl(url)) { await Dialog.Info(Loc.T("InvalidUrl"), null, this); return false; }
            if (!_edit)
            {
                var dup = M.Items.FirstOrDefault(i => string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase));
                if (dup != null)
                {
                    var choice = await Dialog.ChooseIn(this, Loc.T("DuplicateUrl"), Loc.T("ShowExisting"), Loc.T("AddAgain"), Loc.T("Cancel"));
                    if (choice == 0) { Close(); RevealInMain(dup); return false; }
                    if (choice != 1) return false;
                }
            }
            _item.Url = url;
            var name = Util.SanitizeFileName(string.IsNullOrWhiteSpace(_nameBox.Text) ? Util.FileNameFromUrl(url) : _nameBox.Text.Trim());
            var folder = (_folderBox.Text ?? "").Trim();
            if (folder.Length == 0) folder = CoreHost.Settings.DefaultFolder;
            _item.Overwrite = false;
            if (!_edit && File.Exists(System.IO.Path.Combine(folder, name)) && CoreHost.Settings.DuplicateAction == "ask")
                _item.Overwrite = await Dialog.Confirm(Loc.T("FileExists"), null, this);   // yes = replace, no = keep both (renamed)
            _item.FileName = name;
            _item.SaveFolder = folder;
            _item.Category = _catBox.SelectedIndex >= 0 ? _catKeys[_catBox.SelectedIndex] : "General";
            _item.QueueId = _queueBox.SelectedIndex >= 0 && _queueBox.SelectedIndex < M.Queues.Count ? M.Queues[_queueBox.SelectedIndex].Id : "main";
            _item.Connections = _connBox.SelectedIndex >= 0 ? ConnChoices[_connBox.SelectedIndex] : 0;
            _item.Referer = (_refBox.Text ?? "").Trim();
            _item.Username = _authCheck.IsChecked == true ? _userBox.Text : null;
            _item.Password = _authCheck.IsChecked == true ? _passBox.Text : null;
            _item.SpeedLimit = long.TryParse(_limitBox.Text, out var kb) ? Math.Max(0, kb) * 1024 : 0;
            _item.ExpectedHash = (_hashBox.Text ?? "").Trim();
            _item.Description = _descBox.Text;
            try { Directory.CreateDirectory(_item.SaveFolder); } catch (Exception ex) { await Dialog.Info(ex.Message, null, this); return false; }
            return true;
        }

        /// <summary>Selects the existing download in the main window (MainWindow.Reveal(DownloadItem) when the ported main window has it).</summary>
        static void RevealInMain(DownloadItem dup)
        {
            var mw = App.MainWin;
            if (mw == null) return;
            if (!mw.IsVisible) mw.Show();
            if (mw.WindowState == WindowState.Minimized) mw.WindowState = WindowState.Normal;
            mw.Activate();
            try { mw.GetType().GetMethod("Reveal", new[] { typeof(DownloadItem) })?.Invoke(mw, new object[] { dup }); } catch { }
        }

        async Task StartClick()
        {
            if (!await Collect()) return;
            if (_edit) { M.MarkDirty(); Close(); return; }
            M.Add(_item, true);
            Close();
        }

        async Task LaterClick()
        {
            if (!await Collect()) return;
            _item.Status = DownloadStatus.Paused;
            M.Add(_item, false);
            Close();
        }

        async Task HashClick()
        {
            if (!File.Exists(_item.FullPath)) return;
            _hashBtn.IsEnabled = false; _hashResult.Text = Loc.T("Computing");
            try
            {
                var (m5, s1, s2) = await Task.Run(() => DownloadManager.ComputeHashes(_item.FullPath));
                _hashResult.Text = $"MD5     {m5}\nSHA-1   {s1}\nSHA-256 {s2}";
                var want = (_hashBox.Text ?? "").Trim().ToLowerInvariant();
                if (want.Length > 0)
                {
                    bool ok = want == m5 || want == s1 || want == s2;
                    _hashVerdict.Text = ok ? Loc.T("HashMatch") : Loc.T("HashMismatch");
                    _hashVerdict.Foreground = B(ok ? "SuccessBrush" : "ErrorBrush");
                }
            }
            catch (Exception ex) { _hashResult.Text = ex.Message; }
            finally { _hashBtn.IsEnabled = true; }
        }

        async Task ScanClick()
        {
            if (!File.Exists(_item.FullPath)) return;
            _scanBtn.IsEnabled = false; _scanResult.Text = Loc.T("st_Scanning");
            try
            {
                var (clean, msg) = await AntivirusScanner.ScanAsync(_item.FullPath);
                _item.ScanResult = msg; _item.RefreshTexts(); M.MarkDirty();
                _scanResult.Text = msg;
                _scanResult.Foreground = B(clean ? "SuccessBrush" : "ErrorBrush");
            }
            catch (Exception ex) { _scanResult.Text = ex.Message; }
            finally { _scanBtn.IsEnabled = true; }
        }
    }
}
