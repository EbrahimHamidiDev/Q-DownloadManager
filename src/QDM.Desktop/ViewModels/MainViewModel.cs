using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using QDM.Core;

namespace QDM.Desktop.ViewModels
{
    /// <summary>One row of the categories tree (WPF QDM.Views.NavEntry).</summary>
    public class NavEntry : QDM.Core.ObservableObject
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
        private int _count; public int Count { get => _count; set { if (Set(ref _count, value)) { Raise(nameof(CountVisible)); Raise(nameof(CountText)); } } }
        public bool CountVisible => Count > 0;
        public string CountText => Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public void Touch() => Raise(nameof(Arrow));
    }

    /// <summary>
    /// The filtered / sorted view of the download list (stands in for WPF's ICollectionView over DownloadManager.Items):
    /// category / queue filter, search, column sort (default: newest first), live filtering on Status.
    /// </summary>
    public class MainViewModel
    {
        public DownloadManager M { get; }
        /// <summary>What the list shows.</summary>
        public ObservableCollection<DownloadItem> View { get; } = new();

        public string Filter { get; set; } = "s:all";
        public string Search { get; set; } = "";
        /// <summary>Sort column key (FileName, TotalSize, Progress, Eta, Speed, LastTry) or null for the default (Added, newest first).</summary>
        public string SortKey { get; private set; }
        public bool SortAscending { get; private set; } = true;

        public event Action ViewChanged;

        public MainViewModel(DownloadManager m)
        {
            M = m;
            foreach (var i in M.Items) Hook(i);
            M.Items.CollectionChanged += OnItemsChanged;
            Refresh();
        }

        void Hook(DownloadItem i) { i.PropertyChanged -= OnItemProp; i.PropertyChanged += OnItemProp; }

        void OnItemsChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) { foreach (var i in M.Items) Hook(i); Refresh(); return; }
            if (e.OldItems != null)
                foreach (DownloadItem i in e.OldItems) { i.PropertyChanged -= OnItemProp; View.Remove(i); }
            if (e.NewItems != null)
                foreach (DownloadItem i in e.NewItems) { Hook(i); if (Matches(i)) InsertSorted(i); }
            ViewChanged?.Invoke();
        }

        // live filtering: a download that finishes leaves "Unfinished" and joins "Finished"
        void OnItemProp(object s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(DownloadItem.Status) && e.PropertyName != nameof(DownloadItem.QueueId) && e.PropertyName != nameof(DownloadItem.Category)) return;
            var i = (DownloadItem)s;
            void Apply()
            {
                bool want = Matches(i), has = View.Contains(i);
                if (want == has) return;
                if (want) InsertSorted(i); else View.Remove(i);
                ViewChanged?.Invoke();
            }
            DownloadManager.Ui(Apply);
        }

        public void SetSort(string key)
        {
            if (SortKey == key) SortAscending = !SortAscending;
            else { SortKey = key; SortAscending = true; }
            Refresh();
        }

        IComparer<DownloadItem> Comparer => Comparer<DownloadItem>.Create((a, b) =>
        {
            int c = SortKey switch
            {
                "FileName" => string.Compare(a.FileName, b.FileName, StringComparison.CurrentCultureIgnoreCase),
                "TotalSize" => a.TotalSize.CompareTo(b.TotalSize),
                "Progress" => a.Progress.CompareTo(b.Progress),
                "Eta" => a.Eta.CompareTo(b.Eta),
                "Speed" => a.Speed.CompareTo(b.Speed),
                "LastTry" => a.LastTry.CompareTo(b.LastTry),
                _ => -a.Added.CompareTo(b.Added)
            };
            return SortKey == null || SortAscending ? c : -c;
        });

        void InsertSorted(DownloadItem i)
        {
            var cmp = Comparer;
            int k = 0;
            while (k < View.Count && cmp.Compare(View[k], i) <= 0) k++;
            View.Insert(k, i);
        }

        /// <summary>Re-applies filter, search and sort (WPF _view.Refresh()).</summary>
        public void Refresh()
        {
            var list = M.Items.Where(Matches).OrderBy(x => x, Comparer).ToList();
            if (list.SequenceEqual(View)) { ViewChanged?.Invoke(); return; }
            View.Clear();
            foreach (var i in list) View.Add(i);
            ViewChanged?.Invoke();
        }

        public bool Matches(DownloadItem i)
        {
            if (!string.IsNullOrEmpty(Search) &&
                !(i.FileName?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true || i.Url?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true))
                return false;
            var parts = Filter.Split(':', 2);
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
    }
}
