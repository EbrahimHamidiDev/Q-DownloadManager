using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QDM.Core;

namespace QDM.Views
{
    public class Option
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public override string ToString() => Label;
    }

    public partial class AddUrlWindow : QWindow
    {
        private DownloadItem _item;
        private readonly bool _edit;
        private CancellationTokenSource _probeCts;
        private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private bool _userNamed, _userFolder, _loading;
        DownloadManager M => App.Manager;


        public static bool IsVideoPage(string url)
        {
            return VideoText.IsVideoSite(url);
        }

        public static void Open(string url) => Open(new DownloadItem { Url = url ?? "" });

        public static void Open(DownloadItem prefill)
        {
            if (!string.IsNullOrEmpty(prefill.Url) && TorrentWindow.IsTorrentAddress(prefill.Url, prefill.FileName)) { TorrentWindow.Open(prefill.Url, prefill); return; }
            if (!string.IsNullOrEmpty(prefill.Url) && IsVideoPage(prefill.Url)) { VideoWindow.Open(prefill.Url, null, prefill); return; }
            var w = new AddUrlWindow(prefill, false);
            // own taskbar button so Minimize sends it to the taskbar instead of a stub above it
            w.Owner = null; w.ShowInTaskbar = true; w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false;
        }

        public static void OpenProperties(DownloadItem item) => new AddUrlWindow(item, true) { Owner = App.MainWin }.ShowDialog();

        AddUrlWindow(DownloadItem item, bool edit)
        {
            InitializeComponent();
            _item = item; _edit = edit;
            _loading = true;
            CatBox.ItemsSource = new[] { new Option { Key = "General", Label = Loc.T("General") } }
                .Concat(App.Settings.Categories.Select(c => new Option { Key = c.Name, Label = Loc.T(c.Name == "Video" ? "Videos" : c.Name) })).ToList();
            QueueBox.ItemsSource = M.Queues;
            ConnBox.ItemsSource = new[] { 0, 1, 2, 4, 6, 8, 12, 16, 24, 32 }.Select(n => new ConnOpt(n)).ToList();

            UrlBox.Text = item.Url;
            NameBox.Text = item.FileName ?? "";
            _userNamed = !string.IsNullOrEmpty(item.FileName);
            var cat = string.IsNullOrEmpty(item.FileName) ? "General" : (edit ? item.Category : M.CategoryFor(item.FileName));
            CatBox.SelectedItem = ((System.Collections.Generic.List<Option>)CatBox.ItemsSource).FirstOrDefault(o => o.Key == cat);
            FolderBox.Text = edit ? item.SaveFolder : (item.SaveFolder ?? M.FolderFor(cat));
            _userFolder = edit;
            QueueBox.SelectedItem = M.Queues.FirstOrDefault(q => q.Id == item.QueueId) ?? M.Queues.First();
            int want = edit ? item.Connections : 0;
            ConnBox.SelectedItem = ((System.Collections.Generic.List<ConnOpt>)ConnBox.ItemsSource).FirstOrDefault(o => o.N == want)
                ?? ((System.Collections.Generic.List<ConnOpt>)ConnBox.ItemsSource)[0];
            RefBox.Text = item.Referer ?? "";
            UserBox.Text = item.Username ?? ""; PassBox.Password = item.Password ?? "";
            AuthCheck.IsChecked = !string.IsNullOrEmpty(item.Username);
            LimitBox.Text = (item.SpeedLimit / 1024).ToString();
            HashBox.Text = item.ExpectedHash ?? "";
            DescBox.Text = item.Description ?? "";
            if (item.TotalSize > 0) InfoSize.Text = Util.FormatSize(item.TotalSize);
            UpdateIcon();
            _loading = false;

            if (edit)
            {
                Title = Loc.T("Properties");
                HeaderName.Text = item.FileName;
                StartText.Text = Loc.T("Save");
                LaterBtn.Visibility = Visibility.Collapsed;
                NameBox.IsEnabled = item.Status != DownloadStatus.Completed && !M.IsRunning(item);
                FolderBox.IsEnabled = NameBox.IsEnabled;
                bool hasFile = File.Exists(item.FullPath);
                FileTools.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
                ScanResultText.Text = string.IsNullOrEmpty(item.ScanResult) ? "" : item.ScanResult;
            }
            _debounce.Tick += (_, _) => { _debounce.Stop(); _ = ProbeAsync(); };
            NameBox.TextChanged += (_, _) => { if (!_loading) { _userNamed = true; UpdateIcon(); } };
            FolderBox.TextChanged += (_, _) => { if (!_loading) _userFolder = true; };
            Loaded += (_, _) =>
            {
                if (string.IsNullOrEmpty(UrlBox.Text)) UrlBox.Focus();
                else if (!edit) { _ = ProbeAsync(); StartBtn.Focus(); }
            };
            Closed += (_, _) => _probeCts?.Cancel();
            SizeChanged += (_, _) => Reflow();
            Loaded += (_, _) => Reflow();
        }

        /// <summary>Plain ✓ / ✕ on the divider; the tooltip says what it means.</summary>
        void SetResume(bool ok, string tip)
        {
            ResumeMark.Text = ok ? "✓" : "✕";
            ResumeMark.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "SuccessBrush" : "ErrorBrush");
            ResumeMark.ToolTip = tip;
            Motion.Pop(ResumeMark, 1.25, 280);
        }

        void Reload_Click(object sender, RoutedEventArgs e) { _ = ProbeAsync(); }

        /// <summary>Category, queue, connections and the advanced fields open in their own small dialog.</summary>
        void Opts_Click(object sender, RoutedEventArgs e)
        {
            OptsHost.Child = null;
            var w = new QWindow { Title = Loc.T("DownloadOptions"), Owner = this, Width = 540, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var root = new StackPanel();
            root.Children.Add(OptsPanel);
            var bar = new Border { BorderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12) };
            var ok = new Button { Content = Loc.IsFa ? "تأیید" : "OK", Style = (Style)FindResource("PrimaryBtn"), MinWidth = 100, IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left };
            ok.Click += (_, _) => w.Close();
            bar.Child = ok; root.Children.Add(bar);
            w.Content = root;
            w.ShowDialog();
            root.Children.Remove(OptsPanel);
            OptsHost.Child = OptsPanel;
        }

        /// <summary>Responsive layout: wide = side column next to the fields; narrow = side column moves on top
        /// as one horizontal strip. Description grows with the window height.</summary>
        bool _narrow, _inline;
        void Reflow()
        {
            bool narrow = BodyGrid.ActualWidth > 0 && BodyGrid.ActualWidth < 560;
            if (narrow != _narrow || !IsLoaded)
            {
                _narrow = narrow;
                if (narrow)
                {
                    SideCol.Width = new GridLength(0);
                    BodyGrid.ColumnDefinitions[1].Width = new GridLength(0);
                    Grid.SetColumn(FieldsPanel, 0); Grid.SetColumnSpan(FieldsPanel, 3);
                    BodyGrid.RowDefinitions.Clear();
                    BodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    BodyGrid.RowDefinitions.Add(new RowDefinition());
                    Grid.SetRow(SidePanel, 0); Grid.SetColumnSpan(SidePanel, 3);
                    Grid.SetRow(FieldsPanel, 1);
                    SidePanel.Margin = new Thickness(0, 0, 0, 12);
                    SidePanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                }
                else
                {
                    SideCol.Width = new GridLength(104);
                    BodyGrid.ColumnDefinitions[1].Width = new GridLength(14);
                    BodyGrid.RowDefinitions.Clear();
                    Grid.SetRow(SidePanel, 0); Grid.SetColumnSpan(SidePanel, 1);
                    Grid.SetRow(FieldsPanel, 0); Grid.SetColumn(FieldsPanel, 2); Grid.SetColumnSpan(FieldsPanel, 1);
                    SidePanel.Margin = new Thickness(0, 22, 0, 0);
                }
            }
            // columns: on a roomy window each label sits beside its box; otherwise labels go on top (rows)
            bool inline = FieldsPanel.ActualWidth >= 430;
            bool layoutChanged = inline != _inline; _inline = inline;
            if (!narrow) SidePanel.Margin = new Thickness(0, inline ? 0 : 22, 0, 0);
            var labels = new FrameworkElement[] { LUrl, LFolder, LName, LDesc };
            var boxes = new FrameworkElement[] { UrlBox, FolderRow, NameBox, DescBox };
            for (int k = 0; k < 4; k++)
            {
                var l = labels[k]; var b = boxes[k];
                if (inline)
                {
                    Grid.SetRow(l, k); Grid.SetColumn(l, 0); Grid.SetRow(b, k); Grid.SetColumn(b, 1);
                    l.Margin = new Thickness(0, 5, 12, 6); l.VerticalAlignment = VerticalAlignment.Top;
                }
                else
                {
                    Grid.SetRow(l, k * 2); Grid.SetColumn(l, 0); Grid.SetColumnSpan(l, 2);
                    Grid.SetRow(b, k * 2 + 1); Grid.SetColumn(b, 0); Grid.SetColumnSpan(b, 2);
                    l.Margin = new Thickness(2, 0, 2, 3);
                }
                if (inline) Grid.SetColumnSpan(l, 1); Grid.SetColumnSpan(b, inline ? 1 : 2);
            }
            LabelCol.Width = inline ? GridLength.Auto : new GridLength(0, GridUnitType.Auto);
            // description: one line, grows to at most two while typing (window follows via SizeToContent)
            if (layoutChanged) Dispatcher.BeginInvoke(new Action(Reflow), System.Windows.Threading.DispatcherPriority.Render);
            InfoSize.MaxWidth = narrow ? 220 : 70;
        }

        void UpdateIcon()
        {
            var cat = M.CategoryFor(NameBox.Text);
            TypeIcon.Kind = new DownloadItem { Category = cat, FileName = NameBox.Text }.IconKind;
            if (!_edit) HeaderName.Text = string.IsNullOrWhiteSpace(NameBox.Text) ? Loc.T("NewDownload") : NameBox.Text;
            VideoBtn.Visibility = Visibility.Collapsed;   // never offered here: video pages jump straight to the video window
        }

        void Url_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading || _edit) return;
            // a video page (YouTube, Aparat, ...) pasted here goes straight to the video download window
            var u = UrlBox.Text.Trim();
            if (u.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                _debounce.Stop(); _probeCts?.Cancel();
                Dispatcher.BeginInvoke(new Action(() => { TorrentWindow.Open(u, null); Close(); }));
                return;
            }
            if (Util.IsUrl(u) && IsVideoPage(u))
            {
                _debounce.Stop(); _probeCts?.Cancel();
                Dispatcher.BeginInvoke(new Action(() => { VideoWindow.Open(u, null, _item); Close(); }));
                return;
            }
            _debounce.Stop(); _debounce.Start();
            UpdateIcon();
        }

        /// <summary>Spinner while checking; size + type icon fade in once the link answers.</summary>
        void ShowSpinner(bool on)
        {
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            if (on)
            {
                Spinner.Visibility = Visibility.Visible; InfoRow.Visibility = Visibility.Hidden;
                SpinRot.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, anim);
            }
            else
            {
                SpinRot.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
                Spinner.Visibility = Visibility.Collapsed; InfoRow.Visibility = Visibility.Visible;
                InfoRow.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.On ? 220 : 0)));
            }
        }

        async Task ProbeAsync()
        {
            var url = UrlBox.Text.Trim();
            if (!Util.IsUrl(url)) return;
            _probeCts?.Cancel();
            _probeCts = new CancellationTokenSource();
            var ct = _probeCts.Token;
            ShowSpinner(true);
            ResumeMark.Text = "";
            var tmp = new DownloadItem { Url = url, Referer = RefBox.Text, Cookies = _item.Cookies, UserAgent = _item.UserAgent, Username = AuthCheck.IsChecked == true ? UserBox.Text : null, Password = PassBox.Password };
            var r = await Task.Run(() => Net.ProbeAsync(tmp, App.Settings, ct));
            if (ct.IsCancellationRequested) return;
            ShowSpinner(false);
            if (r.Error != null) { InfoSize.Text = "—"; InfoSize.ToolTip = r.Error; SetResume(false, r.Error); return; }
            InfoSize.ToolTip = null;
            InfoSize.Text = r.Size > 0 ? Util.FormatSize(r.Size) : "?";
            SetResume(r.Resumable, r.Resumable ? Loc.T("ResumeYes") : Loc.T("ResumeNo"));
            _item.TotalSize = r.Size;
            if (!_userNamed && !string.IsNullOrEmpty(r.FileName))
            {
                _loading = true;
                NameBox.Text = r.FileName;
                var cat = M.CategoryFor(r.FileName);
                CatBox.SelectedItem = ((System.Collections.Generic.List<Option>)CatBox.ItemsSource).FirstOrDefault(o => o.Key == cat);
                if (!_userFolder) FolderBox.Text = M.FolderFor(cat);
                _loading = false;
                UpdateIcon();
            }
        }

        void Cat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _userFolder || _edit) return;
            if (CatBox.SelectedItem is Option o) { _loading = true; FolderBox.Text = M.FolderFor(o.Key); _loading = false; }
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text, UseDescriptionForTitle = true, Description = Loc.T("SaveTo") };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { FolderBox.Text = d.SelectedPath; _userFolder = true; }
        }

        bool Collect()
        {
            var url = UrlBox.Text.Trim();
            if (!Util.IsUrl(url)) { Dialog.Info(Loc.T("InvalidUrl")); return false; }
            if (!_edit)
            {
                var dup = M.Items.FirstOrDefault(i => string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase));
                if (dup != null)
                {
                    var choice = Dialog.Choose(Loc.T("DuplicateUrl"), Loc.T("ShowExisting"), Loc.T("AddAgain"), Loc.T("Cancel"));
                    if (choice == 0) { Close(); App.MainWin?.Reveal(dup); return false; }
                    if (choice != 1) return false;
                }
            }
            _item.Url = url;
            var name = Util.SanitizeFileName(string.IsNullOrWhiteSpace(NameBox.Text) ? Util.FileNameFromUrl(url) : NameBox.Text.Trim());
            _item.Overwrite = false;
            if (!_edit && File.Exists(Path.Combine(FolderBox.Text.Trim(), name)) && App.Settings.DuplicateAction == "ask")
                _item.Overwrite = Dialog.Confirm(Loc.T("FileExists"));   // yes = replace, no = keep both (renamed)
            _item.FileName = name;
            _item.SaveFolder = FolderBox.Text.Trim();
            _item.Category = (CatBox.SelectedItem as Option)?.Key ?? "General";
            _item.QueueId = (QueueBox.SelectedItem as DownloadQueue)?.Id ?? "main";
            _item.Connections = ConnBox.SelectedItem is ConnOpt c ? c.N : 0;
            _item.Referer = RefBox.Text.Trim();
            _item.Username = AuthCheck.IsChecked == true ? UserBox.Text : null;
            _item.Password = AuthCheck.IsChecked == true ? PassBox.Password : null;
            _item.SpeedLimit = long.TryParse(LimitBox.Text, out var kb) ? Math.Max(0, kb) * 1024 : 0;
            _item.ExpectedHash = HashBox.Text.Trim();
            _item.Description = DescBox.Text;
            try { Directory.CreateDirectory(_item.SaveFolder); } catch (Exception ex) { Dialog.Info(ex.Message); return false; }
            return true;
        }

        void Start_Click(object sender, RoutedEventArgs e)
        {
            if (!Collect()) return;
            if (_edit) { M.MarkDirty(); Close(); return; }
            M.Add(_item, true);
            Close();
        }

        void Later_Click(object sender, RoutedEventArgs e)
        {
            if (!Collect()) return;
            _item.Status = DownloadStatus.Paused;
            M.Add(_item, false);
            Close();
        }

        async void Hash_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(_item.FullPath)) return;
            HashBtn.IsEnabled = false; HashResult.Text = Loc.T("Computing");
            try
            {
                var (m5, s1, s2) = await Task.Run(() => DownloadManager.ComputeHashes(_item.FullPath));
                HashResult.Text = $"MD5     {m5}\nSHA-1   {s1}\nSHA-256 {s2}";
                var want = HashBox.Text.Trim().ToLowerInvariant();
                if (want.Length > 0)
                {
                    bool ok = want == m5 || want == s1 || want == s2;
                    HashVerdict.Text = ok ? Loc.T("HashMatch") : Loc.T("HashMismatch");
                    HashVerdict.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "SuccessBrush" : "ErrorBrush");
                }
            }
            catch (Exception ex) { HashResult.Text = ex.Message; }
            finally { HashBtn.IsEnabled = true; }
        }

        async void Scan_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(_item.FullPath)) return;
            ScanBtn.IsEnabled = false; ScanResultText.Text = Loc.T("st_Scanning");
            try
            {
                var (clean, msg) = await AntivirusScanner.ScanAsync(_item.FullPath);
                _item.ScanResult = msg; _item.RefreshTexts(); M.MarkDirty();
                ScanResultText.Text = msg;
                ScanResultText.Foreground = (System.Windows.Media.Brush)FindResource(clean ? "SuccessBrush" : "ErrorBrush");
            }
            catch (Exception ex) { ScanResultText.Text = ex.Message; }
            finally { ScanBtn.IsEnabled = true; }
        }

        void Video_Click(object sender, RoutedEventArgs e)
        {
            VideoWindow.Open(UrlBox.Text.Trim(), null, _item);
            Close();
        }
    }

    /// <summary>Connections choice; 0 means "use the number set in Settings".</summary>
    public sealed record ConnOpt(int N)
    {
        public override string ToString() => N == 0 ? Loc.T("ConnDefault") : N.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
