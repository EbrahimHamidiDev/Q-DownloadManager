using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using QDM.Core;

namespace QDM.Views
{
    public partial class BatchWindow : QWindow
    {
        private readonly ObservableCollection<GrabbedFile> _rows = new();

        public BatchWindow() : this(null) { }

        public BatchWindow(IEnumerable<string> urls)
        {
            InitializeComponent();
            ColN.Header = Loc.T("FileName"); ColU.Header = Loc.T("Url");
            Preview.ItemsSource = _rows;
            FolderBox.Text = App.Settings.DefaultFolder;
            QueueBox.ItemsSource = App.Manager.Queues; QueueBox.SelectedIndex = 0;
            if (urls != null) LinksBox.Text = string.Join(Environment.NewLine, urls);
            UpdateCount();
        }

        void Set(IEnumerable<string> urls)
        {
            _rows.Clear();
            foreach (var u in urls.Where(Util.IsUrl).Distinct())
                _rows.Add(new GrabbedFile { Url = u, Name = Util.FileNameFromUrl(u) });
            UpdateCount();
        }

        void UpdateCount() => CountText.Text = Loc.F("LinksFound", _rows.Count);

        void Preview_Click(object sender, RoutedEventArgs e)
        {
            int.TryParse(FromBox.Text, out var f); int.TryParse(ToBox.Text, out var t); int.TryParse(WidthBox.Text, out var w);
            Set(Grabber.ExpandPattern(PatternBox.Text.Trim(), f, t, w, LettersCheck.IsChecked == true));
        }

        void List_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Set(Util.ExtractUrls(LinksBox.Text));

        void Clip_Click(object sender, RoutedEventArgs e) { if (Clipboard.ContainsText()) LinksBox.Text = Clipboard.GetText(); }

        void File_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Text / HTML|*.txt;*.htm;*.html;*.csv|All files|*.*" };
            if (d.ShowDialog() == true) LinksBox.Text = File.ReadAllText(d.FileName);
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderBox.Text = d.SelectedPath;
        }

        void AddAll(bool start)
        {
            var q = (QueueBox.SelectedItem as DownloadQueue) ?? App.Manager.Queues.First();
            var sel = _rows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) return;
            // queue order follows the list order (items are added last-first so the list view shows them top-down)
            int basePos = App.Manager.NextQueuePos(q.Id);
            for (int k = sel.Count - 1; k >= 0; k--)
            {
                var r = sel[k];
                var item = new DownloadItem { Url = r.Url, FileName = r.Name, QueueId = q.Id, QueuePos = basePos + k, Status = start ? DownloadStatus.Queued : DownloadStatus.Paused };
                if (AutoCat.IsChecked != true) item.SaveFolder = FolderBox.Text.Trim();
                App.Manager.Add(item, false);
            }
            if (start) App.Manager.StartQueue(q);
            Close();
        }

        void Queue_Click(object sender, RoutedEventArgs e) => AddAll(false);
        void Start_Click(object sender, RoutedEventArgs e) => AddAll(true);
    }
}
