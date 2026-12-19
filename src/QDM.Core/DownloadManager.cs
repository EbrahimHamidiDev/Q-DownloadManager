using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    public class DownloadManager
    {
        public static DownloadManager Instance { get; private set; }
        public ObservableCollection<DownloadItem> Items { get; } = new();
        public ObservableCollection<DownloadQueue> Queues { get; } = new();
        public SpeedLimiter GlobalLimiter { get; } = new();
        public event Action<DownloadItem> ItemCompleted;
        public event Action<DownloadItem> ItemFailed;
        public event Action<DownloadItem> ItemStarted;
        public event Action StatsUpdated;
        public long TotalSpeed { get; private set; }
        private PostAction _afterAll = PostAction.None;
        /// <summary>One-shot action when the whole list finishes; set from the Downloads menu, the progress window or the tray.</summary>
        public PostAction AfterAllDone { get => _afterAll; set { _afterAll = value; AfterAllChanged?.Invoke(); } }
        public event Action AfterAllChanged;
        /// <summary>False while QDM sits in the tray: progress is still tracked but no UI notifications are raised (saves CPU).</summary>
        public static volatile bool UiVisible = true;

        private readonly Dictionary<string, CancellationTokenSource> _running = new();
        private readonly Dictionary<string, (long bytes, DateTime t, double ema)> _speed = new();
        private readonly IDisposable _timer;
        /// <summary>The UI says whether a detail view (download window, queue window) is open, so per-item progress is still raised while the main list is hidden.</summary>
        public static Func<bool> DetailViewsOpen { get; set; }
        private long _bytesThisTick;
        private bool _dirty;
        private DateTime _lastSave = DateTime.Now;
        private bool _hadActivity;
        private AppSettings S => CoreHost.Settings;

        public class StoreData { public List<DownloadItem> Items { get; set; } = new(); public List<DownloadQueue> Queues { get; set; } = new(); }

        public DownloadManager()
        {
            Instance = this;
            var st = Util.Load<StoreData>("downloads.json");
            foreach (var q in st.Queues) Queues.Add(q);
            if (!Queues.Any(q => q.Id == "main")) Queues.Insert(0, new DownloadQueue { Id = "main", Name = Loc.T("MainQueue"), MaxParallel = 1 });
            if (!Queues.Any(q => q.Id == "night")) Queues.Add(new DownloadQueue { Id = "night", Name = Loc.T("SyncQueue"), MaxParallel = 1, ScheduleEnabled = false, StartTime = new TimeSpan(2, 0, 0), StopEnabled = true, StopTime = new TimeSpan(8, 0, 0) });
            foreach (var i in st.Items)
            {
                if (i.IsActive || i.Status is DownloadStatus.Queued or DownloadStatus.Waiting) i.Status = DownloadStatus.Paused;
                if (i.QueueId == "none") i.QueueId = "";
                Items.Add(i);
            }
            // fix up queue order once: older files have no positions, so the oldest download goes first
            foreach (var q in Queues) Renumber(q.Id);
            // queues that were running when QDM closed carry on once the app is up
            var resume = Queues.Where(q => q.Running).ToList();
            foreach (var q in resume) q.Running = false;
            if (resume.Count > 0)
                CoreHost.Ui.Post(() =>
                {
                    foreach (var q in resume) if (Queues.Contains(q) && !q.Running) { StartQueue(q); Log.Info("Queue resumed after restart: " + q.Name); }
                }, UiPriority.Idle);
            Items.CollectionChanged += (_, _) => _dirty = true;
            ApplyLimits();
            _timer = CoreHost.Ui.StartTimer(TimeSpan.FromMilliseconds(500), () => Tick(null, EventArgs.Empty));
        }

        public void ApplyLimits() => GlobalLimiter.BytesPerSecond = S.SpeedLimitEnabled ? Math.Max(1, S.GlobalSpeedLimit) * 1024 : 0;

        public void AddBytes(long n) => Interlocked.Add(ref _bytesThisTick, n);

        public void MarkDirty() => _dirty = true;

        public void Save()
        {
            var st = new StoreData { Items = Items.ToList(), Queues = Queues.ToList() };
            // snapshot segments under no lock — they are plain data
            Util.Save("downloads.json", st);
            Util.Save("settings.json", S);
            _dirty = false; _lastSave = DateTime.Now;
        }

        // ------------------------------------------------------------------ add
        public string CategoryFor(string fileName)
        {
            var ext = Path.GetExtension(fileName ?? "").TrimStart('.').ToLowerInvariant();
            foreach (var c in S.Categories)
                if (Util.ExtensionMatches(ext, c.Extensions)) return c.Name;
            return "General";
        }

        public string FolderFor(string category)
        {
            var root = string.IsNullOrWhiteSpace(S.DefaultFolder) ? Util.DefaultDownloadFolder() : S.DefaultFolder;
            var c = S.Categories.FirstOrDefault(x => x.Name == category);
            if (c != null && !string.IsNullOrWhiteSpace(c.Folder)) return c.Folder;
            if (S.UseCategoryFolders && category != "General") return Path.Combine(root, Loc.T(category == "Video" ? "Videos" : category));
            return root;
        }

        public DownloadItem Add(DownloadItem item, bool start)
        {
            if (string.IsNullOrEmpty(item.FileName)) item.FileName = Util.FileNameFromUrl(item.Url);
            if (string.IsNullOrEmpty(item.Category) || item.Category == "General") item.Category = item.Kind == DownloadKind.Video ? "Video" : CategoryFor(item.FileName);
            if (string.IsNullOrEmpty(item.SaveFolder)) item.SaveFolder = FolderFor(item.Category);
            if (item.Url.StartsWith("ftp", StringComparison.OrdinalIgnoreCase)) item.Kind = DownloadKind.Ftp;
            if (S.DuplicateAction != "overwrite" && !item.Overwrite && item.Kind is not (DownloadKind.Video or DownloadKind.Torrent))
            {
                var p = Util.UniquePath(item.FullPath);
                // also avoid clashing with another item in the list
                while (Items.Any(x => x != item && string.Equals(x.FullPath, p, StringComparison.OrdinalIgnoreCase)))
                    p = Util.UniquePath(Path.Combine(Path.GetDirectoryName(p), Path.GetFileNameWithoutExtension(p) + "_" + Path.GetExtension(p)));
                item.FileName = Path.GetFileName(p);
            }
            if (!string.IsNullOrEmpty(item.QueueId) && item.QueuePos <= 0) item.QueuePos = NextQueuePos(item.QueueId);
            Ui(() => Items.Insert(0, item));
            _dirty = true;
            if (start) Start(item);
            return item;
        }

        // ------------------------------------------------------------------ control
        public void Start(DownloadItem item)
        {
            if (item == null || _running.ContainsKey(item.Id) || item.Status == DownloadStatus.Completed) return;
            var cts = new CancellationTokenSource();
            _running[item.Id] = cts;
            item.Error = null;
            item.LastTry = DateTime.Now;
            item.Status = DownloadStatus.Connecting;
            _hadActivity = true;
            ItemStarted?.Invoke(item);
            _ = RunAsync(item, cts);
        }

        public void Pause(DownloadItem item)
        {
            if (item == null) return;
            if (_running.TryGetValue(item.Id, out var cts)) cts.Cancel();
            else if (item.Status is DownloadStatus.Queued or DownloadStatus.Waiting or DownloadStatus.Error) item.Status = DownloadStatus.Paused;
        }

        public void PauseAll() { foreach (var i in Items.ToList()) Pause(i); foreach (var q in Queues) q.Running = false; }
        public void ResumeAll() { foreach (var i in Items.Where(i => i.Status is DownloadStatus.Paused or DownloadStatus.Error).ToList()) Start(i); }

        public void Remove(IEnumerable<DownloadItem> items, bool deleteFiles)
        {
            foreach (var i in items.ToList())
            {
                Pause(i);
                Items.Remove(i);
                Task.Run(async () =>
                {
                    await Task.Delay(800);
                    try { var part = HttpDownloader.PartPath(i); if (File.Exists(part)) File.Delete(part); } catch { }
                    if (deleteFiles) try { if (File.Exists(i.FullPath)) File.Delete(i.FullPath); } catch { }
                });
            }
            _dirty = true;
        }

        public void Redownload(DownloadItem i)
        {
            Pause(i);
            i.Segments.Clear(); i.Downloaded = 0; i.TotalSize = -1; i.CompletedAt = null; i.Status = DownloadStatus.Paused;
            try { if (File.Exists(HttpDownloader.PartPath(i))) File.Delete(HttpDownloader.PartPath(i)); } catch { }
            Start(i);
        }

        public void StartQueue(DownloadQueue q)
        {
            if (q == null) return;
            q.Running = true;
            foreach (var i in Items.Where(i => i.QueueId == q.Id && i.Status is DownloadStatus.Paused or DownloadStatus.Error && !_running.ContainsKey(i.Id)))
            { i.Status = DownloadStatus.Queued; i.RetryCount = 0; }
            _hadActivity = true;
            _dirty = true;
            QueuesChanged?.Invoke();
            Pump();
        }

        public void StopQueue(DownloadQueue q)
        {
            if (q == null) return;
            q.Running = false;
            foreach (var i in Items.Where(i => i.QueueId == q.Id).ToList()) Pause(i);
            _dirty = true;
            QueuesChanged?.Invoke();
        }

        // ------------------------------------------------------------------ queue editing
        /// <summary>Raised when queues are added, removed, renamed, reordered, started or stopped.</summary>
        public event Action QueuesChanged;
        public void NotifyQueues() { _dirty = true; QueuesChanged?.Invoke(); }

        /// <summary>The queue's files in download order.</summary>
        public List<DownloadItem> QueueItems(string queueId) =>
            Items.Where(i => i.QueueId == queueId).OrderBy(i => i.QueuePos <= 0 ? int.MaxValue : i.QueuePos).ThenBy(i => i.Added).ToList();

        public int NextQueuePos(string queueId) => Items.Where(i => i.QueueId == queueId).Select(i => i.QueuePos).DefaultIfEmpty(0).Max() + 1;

        void Renumber(string queueId)
        {
            int n = 1;
            foreach (var i in QueueItems(queueId)) i.QueuePos = n++;
        }

        public DownloadQueue NewQueue(string name)
        {
            var q = new DownloadQueue { Name = string.IsNullOrWhiteSpace(name) ? UniqueQueueName() : name.Trim() };
            Queues.Add(q);
            NotifyQueues();
            return q;
        }

        public string UniqueQueueName()
        {
            for (int n = Queues.Count + 1; ; n++)
            {
                var name = Loc.T("Queue") + " " + Loc.Num(n);
                if (!Queues.Any(q => string.Equals(q.Name, name, StringComparison.CurrentCultureIgnoreCase))) return name;
            }
        }

        /// <summary>Deletes a queue (never the main one); its files move to the main queue.</summary>
        public bool DeleteQueue(DownloadQueue q)
        {
            if (q == null || q.Id == "main") return false;
            if (q.Running) StopQueue(q);
            int pos = NextQueuePos("main");
            foreach (var i in QueueItems(q.Id)) { i.QueueId = "main"; i.QueuePos = pos++; }
            Queues.Remove(q);
            SystemTasks.RemoveNow(q.Id);
            NotifyQueues();
            return true;
        }

        /// <summary>Appends downloads to the end of a queue; a running queue picks them up right away.</summary>
        public void AddToQueue(IEnumerable<DownloadItem> items, DownloadQueue q)
        {
            if (q == null) return;
            int pos = NextQueuePos(q.Id);
            foreach (var i in items.ToList())
            {
                if (i.QueueId == q.Id) continue;
                i.QueueId = q.Id; i.QueuePos = pos++;
                if (q.Running && i.Status is DownloadStatus.Paused or DownloadStatus.Error && !_running.ContainsKey(i.Id)) { i.Status = DownloadStatus.Queued; i.RetryCount = 0; }
            }
            NotifyQueues();
            if (q.Running) Pump();
        }

        /// <summary>Takes downloads out of their queue. A file that is already downloading keeps going on its own.</summary>
        public void RemoveFromQueue(IEnumerable<DownloadItem> items)
        {
            var ids = new HashSet<string>();
            foreach (var i in items.ToList())
            {
                if (!string.IsNullOrEmpty(i.QueueId)) ids.Add(i.QueueId);
                i.QueueId = ""; i.QueuePos = 0;
                if (i.Status == DownloadStatus.Queued && !_running.ContainsKey(i.Id)) i.Status = DownloadStatus.Paused;
            }
            foreach (var id in ids) Renumber(id);
            NotifyQueues();
        }

        /// <summary>Moves a file to a new place (0-based) in its queue's order.</summary>
        public void MoveInQueue(DownloadItem item, int newIndex)
        {
            if (item == null || string.IsNullOrEmpty(item.QueueId)) return;
            var list = QueueItems(item.QueueId);
            int old = list.IndexOf(item);
            if (old < 0) return;
            list.RemoveAt(old);
            newIndex = Math.Clamp(newIndex, 0, list.Count);
            list.Insert(newIndex, item);
            for (int k = 0; k < list.Count; k++) list[k].QueuePos = k + 1;
            NotifyQueues();
        }

        public bool IsRunning(DownloadItem i) => _running.ContainsKey(i.Id);

        private async Task RunAsync(DownloadItem item, CancellationTokenSource cts)
        {
            IDownloader dl = item.Kind switch
            {
                DownloadKind.Video => new VideoDownloader(),
                DownloadKind.Torrent => new TorrentDownloader(),
                DownloadKind.Ftp => new FtpDownloader(GlobalLimiter),
                _ => new HttpDownloader(GlobalLimiter)
            };
            try
            {
                await Task.Run(() => dl.RunAsync(item, cts.Token));
                item.Downloaded = Math.Max(item.Downloaded, item.TotalSize);
                item.Speed = 0; item.Eta = TimeSpan.Zero;
                await PostProcessAsync(item);
                item.Status = DownloadStatus.Completed;
                item.CompletedAt = DateTime.Now;
                Ui(() => ItemCompleted?.Invoke(item));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                item.Status = DownloadStatus.Paused;
            }
            catch (DiskFullException ex)
            {
                item.Error = ex.Message; item.Status = DownloadStatus.Error;
                Log.Warn(ex.Message);
                Ui(() => ItemFailed?.Invoke(item));
            }
            catch (QuotaException ex)
            {
                item.Error = ex.Message;
                item.Status = DownloadStatus.Queued; // resumes after the quota window rolls over
            }
            catch (Exception ex)
            {
                item.Error = Errors.Describe(ex, item);
                item.Status = DownloadStatus.Error;
                item.RetryCount++;
                Ui(() => ItemFailed?.Invoke(item));
            }
            finally
            {
                _running.Remove(item.Id);
                item.Detail = null;
                item.Speed = 0; item.ActiveConnections = 0;
                foreach (var s in item.Segments) s.Active = false;
                item.NotifyProgress(); item.RefreshTexts();
                _dirty = true;
                Ui(Pump);
            }
        }

        private async Task PostProcessAsync(DownloadItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.ExpectedHash) && File.Exists(item.FullPath))
            {
                item.Status = DownloadStatus.Scanning;
                var ok = await Task.Run(() => VerifyHash(item.FullPath, item.ExpectedHash));
                item.ScanResult = ok ? Loc.T("HashMatch") : Loc.T("HashMismatch");
            }
            if (S.AntivirusEnabled && File.Exists(item.FullPath) && Util.ExtensionMatches(item.Extension, S.AntivirusExtensions))
            {
                item.Status = DownloadStatus.Scanning;
                var (clean, msg) = await AntivirusScanner.ScanAsync(item.FullPath);
                item.ScanResult = msg;
                if (!clean) Ui(() => CoreHost.Notify(Loc.T("AvThreat"), item.FileName + "\n" + msg, true));
            }
        }

        public static bool VerifyHash(string file, string expected)
        {
            expected = expected.Trim().Replace("-", "").Replace(" ", "").ToLowerInvariant();
            using var fs = File.OpenRead(file);
            HashAlgorithm h = expected.Length switch { 32 => MD5.Create(), 40 => SHA1.Create(), 128 => SHA512.Create(), _ => SHA256.Create() };
            using (h) return Convert.ToHexString(h.ComputeHash(fs)).ToLowerInvariant() == expected;
        }

        public static (string md5, string sha1, string sha256) ComputeHashes(string file)
        {
            using var fs = File.OpenRead(file);
            using var m = MD5.Create(); using var s1 = SHA1.Create(); using var s2 = SHA256.Create();
            var buf = new byte[1 << 20]; int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0) { m.TransformBlock(buf, 0, n, null, 0); s1.TransformBlock(buf, 0, n, null, 0); s2.TransformBlock(buf, 0, n, null, 0); }
            m.TransformFinalBlock(buf, 0, 0); s1.TransformFinalBlock(buf, 0, 0); s2.TransformFinalBlock(buf, 0, 0);
            return (Convert.ToHexString(m.Hash).ToLowerInvariant(), Convert.ToHexString(s1.Hash).ToLowerInvariant(), Convert.ToHexString(s2.Hash).ToLowerInvariant());
        }

        // ------------------------------------------------------------------ queue pump & ticker
        private void Pump()
        {
            if (QuotaManager.Exceeded) return;
            int active = _running.Count;
            foreach (var q in Queues.Where(q => q.Running).ToList())
            {
                var inQueue = QueueItems(q.Id);
                // failed files get a few more tries (30 s apart) before the queue moves past them for good
                foreach (var f in inQueue.Where(i => i.Status == DownloadStatus.Error && i.RetryCount <= q.RetryFailed && (DateTime.Now - i.LastTry).TotalSeconds > 30))
                    f.Status = DownloadStatus.Queued;
                int qActive = inQueue.Count(i => _running.ContainsKey(i.Id));
                // strictly in queue order: the next waiting file starts as soon as a slot frees up
                foreach (var next in inQueue.Where(i => i.Status == DownloadStatus.Queued && !_running.ContainsKey(i.Id)))
                {
                    if (qActive >= Math.Max(1, q.MaxParallel) || active >= Math.Max(1, S.MaxConcurrentDownloads)) break;
                    Start(next); qActive++; active++;
                }
                bool retryPending = inQueue.Any(i => i.Status == DownloadStatus.Error && i.RetryCount <= q.RetryFailed);
                if (qActive == 0 && !retryPending && !inQueue.Any(i => i.Status == DownloadStatus.Queued))
                {
                    q.Running = false;
                    _dirty = true;
                    QueuesChanged?.Invoke();
                    // the queue's own "when done" waits until nothing else is downloading or queued either
                    if (inQueue.Count > 0 && q.AfterDone != PostAction.None && AfterAllDone == PostAction.None) AfterAllDone = q.AfterDone;
                }
            }
            // loose items waiting for a slot (not owned by a running queue)
            foreach (var w in Items.Where(i => i.Status == DownloadStatus.Queued && !Queues.Any(q => q.Running && q.Id == i.QueueId)).Reverse().ToList())
            {
                if (active >= Math.Max(1, S.MaxConcurrentDownloads)) break;
                Start(w); active++;
            }
        }

        private int _tickCount;
        private void Tick(object sender, EventArgs e)
        {
            _tickCount++;
            var now = DateTime.Now;
            long total = 0;
            foreach (var i in Items)
            {
                if (!_running.ContainsKey(i.Id)) continue;
                if (UiVisible || DetailViewsOpen?.Invoke() == true) i.NotifyProgress();
                var cur = i.Downloaded;
                if (_speed.TryGetValue(i.Id, out var prev))
                {
                    var dt = (now - prev.t).TotalSeconds;
                    if (dt > 0)
                    {
                        var inst = Math.Max(0, (cur - prev.bytes) / dt);
                        var ema = prev.ema <= 0 ? inst : prev.ema * 0.7 + inst * 0.3;
                        _speed[i.Id] = (cur, now, ema);
                        i.Speed = (long)ema;
                        if (ema > 1 && i.TotalSize > 0) i.Eta = TimeSpan.FromSeconds(Math.Min((i.TotalSize - cur) / ema, 99 * 86400));
                    }
                }
                else _speed[i.Id] = (cur, now, 0);
                total += i.Speed;
            }
            foreach (var k in _speed.Keys.Where(k => !_running.ContainsKey(k)).ToList()) _speed.Remove(k);
            TotalSpeed = total;
            Interlocked.Exchange(ref _bytesThisTick, 0);
            if (_running.Count > 0) _dirty = true;

            if (_tickCount % 2 == 0) { Scheduler.Check(this); Pump(); }

            // quota window rolled over → resume waiting items
            if (S.QuotaEnabled && !QuotaManager.Exceeded && _tickCount % 10 == 0)
                foreach (var q in Items.Where(i => i.Status == DownloadStatus.Queued && i.Error == Loc.T("QuotaReached"))) q.Error = null;

            // global "when all done"
            if (_hadActivity && IsIdle)
            {
                _hadActivity = false;
                if (AfterAllDone != PostAction.None) { var a = AfterAllDone; AfterAllDone = PostAction.None; PowerActions.Run(a); }
            }

            if (_dirty && (now - _lastSave).TotalSeconds > 4) Save();
            if (UiVisible) StatsUpdated?.Invoke();
            try { CoreHost.Platform?.Power.KeepAwake(S.PreventSleep && _running.Count > 0); } catch { }
        }

        public int ActiveCount => _running.Count;
        /// <summary>Nothing downloading, nothing queued and no running queue still holding items.</summary>
        public bool IsIdle => _running.Count == 0 && !Items.Any(i => i.Status is DownloadStatus.Queued or DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Retrying or DownloadStatus.Merging or DownloadStatus.Scanning);

        public static void Ui(Action a)
        {
            var d = CoreHost.Ui;
            if (d == null || d.CheckAccess()) a(); else d.Post(a);
        }

        public void Shutdown()
        {
            try { _timer?.Dispose(); } catch { }
            foreach (var c in _running.Values.ToList()) c.Cancel();
            Thread.Sleep(300);
            Save();
        }
    }
}
