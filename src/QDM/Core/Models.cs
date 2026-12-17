using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace QDM.Core
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>
        /// Download workers change items from background threads. Raising PropertyChanged there makes WPF
        /// marshal every single notification and breaks live filtering/sorting, so it is always posted to the UI thread.
        /// </summary>
        protected void Raise([CallerMemberName] string name = null)
        {
            var h = PropertyChanged; if (h == null) return;
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) h(this, new PropertyChangedEventArgs(name));
            else d.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, new Action(() => h(this, new PropertyChangedEventArgs(name))));
        }
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; Raise(name); return true;
        }
    }

    /// <summary>Colourful file-type icons, one hue per category (like IDM's coloured file icons).</summary>
    public static class FileColors
    {
        static readonly Dictionary<string, System.Windows.Media.Brush> Map = new(StringComparer.OrdinalIgnoreCase);
        static System.Windows.Media.Brush B(string hex)
        {
            var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)); b.Freeze(); return b;
        }
        static FileColors()
        {
            Map["Video"] = B("#7B4DFF"); Map["Music"] = B("#1E9BF0"); Map["Documents"] = B("#E5484D");
            Map["Compressed"] = B("#E7A21B"); Map["Programs"] = B("#16A974"); Map["Images"] = B("#E8457A");
            Map["General"] = B("#6A7390"); Map["All"] = B("#E7A21B"); Map["Unfinished"] = B("#1E9BF0"); Map["Finished"] = B("#16A974");
            Map["Queue"] = B("#7B4DFF"); Map["Grabber"] = B("#00A3B4"); Map["Active"] = B("#16A974");
        }
        public static System.Windows.Media.Brush For(string key) => key != null && Map.TryGetValue(key, out var b) ? b : Map["General"];
    }

    public enum DownloadStatus { Queued, Waiting, Connecting, Downloading, Paused, Completed, Error, Merging, Scanning, Retrying }
    public enum DownloadKind { Http, Ftp, Video, Torrent }

    public class Segment
    {
        public long Start { get; set; }
        public long End { get; set; }          // inclusive, -1 = unknown length
        public long Downloaded { get; set; }
        [JsonIgnore] public long Current => Start + Downloaded;
        [JsonIgnore] public bool Done => End >= 0 && Start + Downloaded > End;
        [JsonIgnore] public long Remaining => End < 0 ? long.MaxValue : End - (Start + Downloaded) + 1;
        [JsonIgnore] public bool Active { get; set; }
    }

    public class DownloadItem : ObservableObject
    {
        private string _fileName, _url, _saveFolder, _category = "General", _error, _queueId = "main", _referer, _cookies, _userAgent, _description, _videoFormat, _scanResult, _contentType;
        private long _totalSize = -1, _downloaded, _speed, _speedLimit;
        private DownloadStatus _status = DownloadStatus.Paused;
        private int _connections = 0, _activeConnections, _retryCount;
        private DateTime _added = DateTime.Now, _lastTry;
        private DateTime? _completed;
        private bool _resumable = true;
        private TimeSpan _eta;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DownloadKind Kind { get; set; } = DownloadKind.Http;
        public string Url { get => _url; set => Set(ref _url, value); }
        public string FileName { get => _fileName; set { if (Set(ref _fileName, value)) { Raise(nameof(FullPath)); Raise(nameof(Extension)); } } }
        public string SaveFolder { get => _saveFolder; set { if (Set(ref _saveFolder, value)) Raise(nameof(FullPath)); } }
        public string Category { get => _category; set { if (Set(ref _category, value)) { Raise(nameof(Icon)); Raise(nameof(IconKind)); } } }
        public string QueueId { get => _queueId; set => Set(ref _queueId, value); }
        private int _queuePos;
        /// <summary>Position inside its queue (1 = first to download). Persisted so a reordered queue keeps its order.</summary>
        public int QueuePos { get => _queuePos; set => Set(ref _queuePos, value); }
        public string Referer { get => _referer; set => Set(ref _referer, value); }
        public string Cookies { get => _cookies; set => Set(ref _cookies, value); }
        public string UserAgent { get => _userAgent; set => Set(ref _userAgent, value); }
        public string Description { get => _description; set => Set(ref _description, value); }
        public string VideoFormat { get => _videoFormat; set => Set(ref _videoFormat, value); }
        public string ContentType { get => _contentType; set => Set(ref _contentType, value); }
        public string Username { get; set; }
        [JsonIgnore] public string Password { get; set; }
        /// <summary>Stored encrypted with Windows DPAPI (current user); plain values from older versions are read and re-saved encrypted.</summary>
        [JsonPropertyName("Password"), JsonInclude] public string PasswordStored { get => Secret.Protect(Password); set => Password = Secret.Unprotect(value); }
        public string ExpectedHash { get; set; }
        public bool OpenWhenDone { get; set; }
        /// <summary>User agreed to replace an existing file for this download only.</summary>
        public bool Overwrite { get; set; }
        public long TotalSize { get => _totalSize; set { if (Set(ref _totalSize, value)) { Raise(nameof(Progress)); Raise(nameof(SizeText)); } } }
        public long Downloaded { get => _downloaded; set { if (Set(ref _downloaded, value)) { Raise(nameof(Progress)); Raise(nameof(ProgressText)); Raise(nameof(SizeText)); } } }
        public long SpeedLimit { get => _speedLimit; set => Set(ref _speedLimit, value); } // bytes/sec, 0 = none
        /// <summary>0 = follow the global "connections per download" setting, read again at every start.</summary>
        public int Connections { get => _connections; set => Set(ref _connections, Math.Clamp(value, 0, 32)); }
        [JsonIgnore] public int EffectiveConnections => _connections > 0 ? _connections : Math.Clamp(App.Settings?.DefaultConnections ?? 8, 1, 32);
        public bool Resumable { get => _resumable; set => Set(ref _resumable, value); }
        public DateTime Added { get => _added; set => Set(ref _added, value); }
        public DateTime? CompletedAt { get => _completed; set => Set(ref _completed, value); }
        public DateTime LastTry { get => _lastTry; set { if (Set(ref _lastTry, value)) Raise(nameof(LastTryText)); } }
        public int RetryCount { get => _retryCount; set => Set(ref _retryCount, value); }
        public string ScanResult { get => _scanResult; set => Set(ref _scanResult, value); }
        public List<Segment> Segments { get; set; } = new();
        public Dictionary<string, string> ExtraHeaders { get; set; } = new();

        public DownloadStatus Status
        {
            get => _status;
            set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(IsActive)); Raise(nameof(ProgressText)); Raise(nameof(SubText)); Raise(nameof(Progress)); Raise(nameof(ListStatus)); Raise(nameof(SpeedText)); Raise(nameof(EtaText)); } }
        }
        public string Error { get => _error; set { if (Set(ref _error, value)) Raise(nameof(StatusText)); } }
        private string _detail;
        /// <summary>What a download is doing right now while it has no progress yet (installing the video engine, reading the page, finding peers…).</summary>
        [JsonIgnore] public string Detail { get => _detail; set { if (Set(ref _detail, value)) { Raise(nameof(StatusText)); Raise(nameof(ListStatus)); Raise(nameof(SubText)); } } }
        /// <summary>Torrent: indexes of files the user chose not to download.</summary>
        public List<int> SkippedFiles { get; set; } = new();
        /// <summary>Torrent: seeders/peers connected right now.</summary>
        [JsonIgnore] public string PeersText { get; set; }

        [JsonIgnore] public long Speed { get => _speed; set { if (Set(ref _speed, value)) Raise(nameof(SpeedText)); } }
        [JsonIgnore] public int ActiveConnections { get => _activeConnections; set => Set(ref _activeConnections, value); }
        [JsonIgnore] public TimeSpan Eta { get => _eta; set { if (Set(ref _eta, value)) Raise(nameof(EtaText)); } }
        [JsonIgnore] public string FullPath => System.IO.Path.Combine(SaveFolder ?? "", FileName ?? "");
        [JsonIgnore] public string Extension => System.IO.Path.GetExtension(FileName ?? "").TrimStart('.').ToLowerInvariant();
        [JsonIgnore] public double Progress => TotalSize > 0 ? Math.Min(100.0, Downloaded * 100.0 / TotalSize) : (Status == DownloadStatus.Completed ? 100 : 0);
        [JsonIgnore] public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Retrying or DownloadStatus.Merging or DownloadStatus.Scanning;
        [JsonIgnore] public string SizeText => TotalSize > 0 ? Util.FormatSize(TotalSize) : (Downloaded > 0 ? Util.FormatSize(Downloaded) : "—");
        [JsonIgnore] public string SpeedText => IsActive && Speed > 0 ? Util.FormatSize(Speed) + "/s" : "";
        [JsonIgnore] public string EtaText => IsActive && Eta.TotalSeconds > 0 ? Util.FormatTime(Eta) : "";
        [JsonIgnore] public string ProgressText => Status == DownloadStatus.Completed ? "100%" : (TotalSize > 0 ? $"{Progress:0.0}%" : (Downloaded > 0 ? Util.FormatSize(Downloaded) : ""));
        [JsonIgnore] public string StatusText => Loc.Status(Status) + (Status == DownloadStatus.Error && !string.IsNullOrEmpty(Error) ? ": " + Error
            : (Status is DownloadStatus.Connecting or DownloadStatus.Merging or DownloadStatus.Retrying) && !string.IsNullOrEmpty(Detail) ? " — " + Detail : "");
        [JsonIgnore] public object Tag { get; set; }
        [JsonIgnore] public string Icon => Kind == DownloadKind.Torrent ? "\uE896" : Kind == DownloadKind.Video ? "\uE714" : Category switch
        {
            "Video" => "\uE714", "Music" => "\uE8D6", "Documents" => "\uE8A5", "Compressed" => "\uF012",
            "Programs" => "\uE7B8", "Images" => "\uEB9F", _ => "\uE7C3"
        };
        [JsonIgnore] public string IconKind => Kind == DownloadKind.Video ? "cat_video" : FileKinds.ForCategory(Category);
        /// <summary>IDM-style status column: percentage while unfinished, a word when idle or done.</summary>
        [JsonIgnore] public string ListStatus => Status switch
        {
            DownloadStatus.Completed => Loc.T("st_Completed"),
            DownloadStatus.Downloading => ProgressText,
            DownloadStatus.Error => Loc.T("st_Error"),
            DownloadStatus.Connecting or DownloadStatus.Merging when !string.IsNullOrEmpty(Detail) => Detail,
            _ => Progress > 0 ? $"{Loc.Status(Status)}  {Progress:0.0}%" : Loc.Status(Status)
        };
        [JsonIgnore] public string LastTryText => (Status == DownloadStatus.Completed && CompletedAt.HasValue ? CompletedAt.Value : (LastTry == default ? Added : LastTry)).ToString("yyyy/MM/dd HH:mm");
        [JsonIgnore] public System.Windows.Media.Brush IconBrush => FileColors.For(Kind == DownloadKind.Video ? "Video" : Category);
        [JsonIgnore] public string SubText => Status switch
        {
            DownloadStatus.Downloading or DownloadStatus.Retrying => $"{Util.FormatSize(Downloaded)} / {SizeText}" + (ActiveConnections > 0 ? $"  •  {ActiveConnections}×" : ""),
            DownloadStatus.Completed => (CompletedAt?.ToString("yyyy/MM/dd HH:mm") ?? "") + (string.IsNullOrEmpty(ScanResult) ? "" : "  •  " + ScanResult),
            DownloadStatus.Error => Error ?? "",
            DownloadStatus.Connecting or DownloadStatus.Merging when !string.IsNullOrEmpty(Detail) => Detail,
            _ => TryHost()
        };
        string TryHost() { try { return new Uri(Url).Host; } catch { return ""; } }

        public void AddDownloaded(long n) => System.Threading.Interlocked.Add(ref _downloaded, n);
        public void NotifyProgress() { Raise(nameof(Downloaded)); Raise(nameof(Progress)); Raise(nameof(ProgressText)); Raise(nameof(SizeText)); Raise(nameof(SubText)); Raise(nameof(ListStatus)); }
        public void RefreshTexts() { Raise(nameof(StatusText)); Raise(nameof(SpeedText)); Raise(nameof(EtaText)); Raise(nameof(SizeText)); Raise(nameof(ProgressText)); Raise(nameof(ListStatus)); Raise(nameof(LastTryText)); }
    }

    /// <summary>Maps a category to the glyph used for it in the tree and in the list.</summary>
    public static class FileKinds
    {
        public static string ForCategory(string cat) => cat switch
        {
            "Video" => "cat_video", "Music" => "cat_music", "Documents" => "cat_doc", "Compressed" => "cat_zip",
            "Programs" => "cat_app", "Images" => "cat_img", _ => "cat_general"
        };
    }

    public enum QueueRepeat { Once, Daily, Days }

    public class DownloadQueue : ObservableObject
    {
        private string _name; private bool _running;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get => _name; set => Set(ref _name, value); }
        /// <summary>How many files of this queue download at the same time (1 = strictly one after another).</summary>
        public int MaxParallel { get; set; } = 1;
        /// <summary>Auto start at <see cref="StartTime"/>.</summary>
        public bool ScheduleEnabled { get; set; }
        public TimeSpan StartTime { get; set; } = new TimeSpan(2, 0, 0);
        /// <summary>Auto stop at <see cref="StopTime"/>.</summary>
        public bool StopEnabled { get; set; }
        public TimeSpan StopTime { get; set; } = new TimeSpan(7, 0, 0);
        // Repeat is declared before Once: older files only carry Once, newer ones carry both and stay consistent.
        public QueueRepeat Repeat { get; set; } = QueueRepeat.Days;
        public bool Once { get => Repeat == QueueRepeat.Once; set { if (value) Repeat = QueueRepeat.Once; else if (Repeat == QueueRepeat.Once) Repeat = QueueRepeat.Days; } }
        public DateTime OnceDate { get; set; } = DateTime.Today;
        public List<DayOfWeek> Days { get; set; } = new() { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        /// <summary>Also register the start time with Windows Task Scheduler so the queue starts when QDM is closed.</summary>
        public bool RunWhenClosed { get; set; } = true;
        public int RetryFailed { get; set; } = 3;
        public PostAction AfterDone { get; set; } = PostAction.None;
        public DateTime LastStartFired { get; set; }
        public DateTime LastStopFired { get; set; }
        /// <summary>Saved with the queue so a queue that was running when QDM closed resumes on the next launch.</summary>
        public bool Running { get => _running; set => Set(ref _running, value); }
        [JsonIgnore] public IEnumerable<DayOfWeek> EffectiveDays => Repeat == QueueRepeat.Daily ? (IEnumerable<DayOfWeek>)Enum.GetValues<DayOfWeek>() : Days;
        public bool RunsOn(DateTime day) => Repeat switch
        {
            QueueRepeat.Once => day.Date == OnceDate.Date,
            QueueRepeat.Daily => true,
            _ => Days.Contains(day.DayOfWeek)
        };
        /// <summary>Next automatic start, or null when the schedule is off or has nothing left to run.</summary>
        public DateTime? NextStart(DateTime now)
        {
            if (!ScheduleEnabled) return null;
            if (Repeat == QueueRepeat.Once) { var t = OnceDate.Date + StartTime; return t >= now.AddMinutes(-1) ? t : null; }
            for (int d = 0; d < 8; d++)
            {
                var day = now.Date.AddDays(d);
                if (RunsOn(day) && day + StartTime > now) return day + StartTime;
            }
            return null;
        }
        public override string ToString() => Name;
    }

    public class PairedBrowser
    {
        public string Name { get; set; }
        public string TokenHash { get; set; }
        public DateTime Added { get; set; }
    }

    public enum PostAction { None, Shutdown, Sleep, Hibernate, Exit, LogOff }

    public enum ProxyMode { None, System, Http, Socks5 }

    public class SiteLogin
    {
        public string Pattern { get; set; }   // host or wildcard e.g. *.example.com
        public string Username { get; set; }
        [JsonIgnore] public string Password { get; set; }
        /// <summary>Stored encrypted with Windows DPAPI (current user); plain values from older versions are read and re-saved encrypted.</summary>
        [JsonPropertyName("Password"), JsonInclude] public string PasswordStored { get => Secret.Protect(Password); set => Password = Secret.Unprotect(value); }
    }

    public class CategoryDef
    {
        public string Name { get; set; }
        public string Extensions { get; set; }
        public string Folder { get; set; }
        public string Icon { get; set; }
    }

    public class AppSettings
    {
        public string Language { get; set; } = "en";
        public string Theme { get; set; } = "Midnight";
        public string AccentOverride { get; set; } = "";
        public int DefaultConnections { get; set; } = 16;
        public int MaxConcurrentDownloads { get; set; } = 4;
        public long GlobalSpeedLimit { get; set; } = 0; // KB/s
        public bool SpeedLimitEnabled { get; set; }
        public bool QuotaEnabled { get; set; }
        public long QuotaMB { get; set; } = 2048;
        public int QuotaHours { get; set; } = 24;
        public DateTime QuotaWindowStart { get; set; } = DateTime.Now;
        public long QuotaUsedBytes { get; set; }
        public ProxyMode ProxyMode { get; set; } = ProxyMode.System;
        public string ProxyHost { get; set; } = "";
        public int ProxyPort { get; set; } = 1080;
        public string ProxyUser { get; set; } = "";
        [JsonIgnore] public string ProxyPassword { get; set; } = "";
        /// <summary>Stored encrypted with Windows DPAPI (current user); plain values from older versions are read and re-saved encrypted.</summary>
        [JsonPropertyName("ProxyPassword"), JsonInclude] public string ProxyPasswordStored { get => Secret.Protect(ProxyPassword); set => ProxyPassword = Secret.Unprotect(value); }
        public string DefaultFolder { get; set; } = "";
        public bool UseCategoryFolders { get; set; } = true;
        public bool MonitorClipboard { get; set; } = true;
        public bool StartWithWindows { get; set; } = true;
        public bool MinimizeToTray { get; set; } = true;
        public bool ShowCompleteDialog { get; set; } = true;
        public bool ShowProgressWindow { get; set; } = true;
        public bool ShowSegmentMap { get; set; } = true;
        public bool ShowSpeedGraph { get; set; } = true;
        public bool PlaySound { get; set; } = true;
        public int RetryCount { get; set; } = 20;
        /// <summary>0 = automatic (grows with each failed attempt, 2s … 30s).</summary>
        public int RetryDelaySeconds { get; set; } = 0;
        /// <summary>0 = automatic (30 s).</summary>
        public int TimeoutSeconds { get; set; } = 0;
        /// <summary>Empty = automatic (current Chrome user agent).</summary>
        public string UserAgent { get; set; } = "";
        public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        [JsonIgnore] public int EffTimeout => TimeoutSeconds > 0 ? TimeoutSeconds : 30;
        [JsonIgnore] public string EffUserAgent => string.IsNullOrWhiteSpace(UserAgent) ? DefaultUserAgent : UserAgent;
        public TimeSpan RetryDelayFor(int attempt) => TimeSpan.FromSeconds(RetryDelaySeconds > 0 ? RetryDelaySeconds : Math.Min(30, 2 * Math.Max(1, attempt)));
        public int BridgePort { get; set; } = 9614;
        public bool BrowserIntegration { get; set; } = true;
        public string CaptureExtensions { get; set; } = "3gp 7z aac ace aif apk arj asf avi bin bz2 exe gz gzip img iso lzh m4a m4v mkv mov mp3 mp4 mpeg mpg msi msu ogg ogv pdf qt r0* r1* ra rar rm rmvb sea sit sitx tar tif tiff wav webm wma wmv xz z zip deb rpm dmg flac epub torrent";
        public List<string> SiteExceptions { get; set; } = new() { "*.update.microsoft.com", "download.windowsupdate.com" };
        public int MinCaptureSizeKB { get; set; } = 0;
        public bool AntivirusEnabled { get; set; } = false;
        public string AntivirusPath { get; set; } = "";
        public string AntivirusArgs { get; set; } = "-Scan -ScanType 3 -File \"[FILE]\" -DisableRemediation";
        public bool UseDefender { get; set; } = true;
        public string AntivirusExtensions { get; set; } = "exe msi zip rar 7z dll bat cmd ps1 scr js vbs jar apk iso";
        public bool AutoCheckUpdates { get; set; } = true;
        public string UpdateUrl { get; set; } = "https://raw.githubusercontent.com/qdm-app/qdm/main/update.json";
        public DateTime LastUpdateCheck { get; set; }
        public string YtDlpPath { get; set; } = "";
        public string FfmpegPath { get; set; } = "";
        public string DenoPath { get; set; } = "";
        /// <summary>Last automatic "yt-dlp -U". Sites like YouTube change often, so the engine updates itself every few days.</summary>
        public DateTime LastYtDlpUpdate { get; set; }
        /// <summary>IPv6 often breaks or hangs behind VPNs; video downloads use IPv4 by default.</summary>
        public bool VideoForceIPv4 { get; set; } = true;
        /// <summary>When Windows has no proxy set, let the video engine use a VPN client's local proxy port (v2rayN, Nekoray, Clash…).</summary>
        public bool AutoVpnProxy { get; set; } = true;
        /// <summary>Read site cookies (YouTube, Instagram logins) from this browser: "" (off), firefox, chrome, edge, brave, opera, vivaldi.</summary>
        public string VideoCookiesBrowser { get; set; } = "";
        // torrent
        public int TorrentPort { get; set; } = 0;           // 0 = random free port
        public bool TorrentSeed { get; set; } = false;      // keep seeding after finish
        public int TorrentUploadLimitKB { get; set; } = 0;  // 0 = unlimited
        public bool TorrentDht { get; set; } = true;
        public bool TorrentEncryption { get; set; } = true;
        public string PreferredVideoQuality { get; set; } = "best";
        public bool ShowVideoButton { get; set; } = true;
        public string DuplicateAction { get; set; } = "rename"; // rename|overwrite|ask
        public PostAction GlobalAfterAll { get; set; } = PostAction.None;
        public bool VerifyHashAfterDownload { get; set; } = false;
        public List<SiteLogin> SiteLogins { get; set; } = new();
        public List<PairedBrowser> PairedBrowsers { get; set; } = new();
        public List<CategoryDef> Categories { get; set; } = CategoryDefaults();
        public double WindowWidth { get; set; } = 1000;
        public double WindowHeight { get; set; } = 620;
        public bool ToolbarLabels { get; set; } = true;
        public bool Animations { get; set; } = true;
        public bool ShowCategories { get; set; } = true;
        public double CategoriesWidth { get; set; } = 190;

        public static List<CategoryDef> CategoryDefaults() => new()
        {
            new CategoryDef { Name = "Video", Icon = "\uE714", Extensions = "mp4 mkv avi mov wmv flv webm m4v 3gp mpg mpeg ts m2ts vob ogv rm rmvb" },
            new CategoryDef { Name = "Music", Icon = "\uE8D6", Extensions = "mp3 wav flac aac ogg wma m4a opus aif aiff ape mid" },
            new CategoryDef { Name = "Documents", Icon = "\uE8A5", Extensions = "pdf doc docx xls xlsx ppt pptx txt rtf odt ods epub csv md chm djvu" },
            new CategoryDef { Name = "Compressed", Icon = "\uF012", Extensions = "zip rar 7z tar gz bz2 xz tgz iso img cab arj lzh z" },
            new CategoryDef { Name = "Programs", Icon = "\uE7B8", Extensions = "exe msi msix appx apk dmg deb rpm bat cmd jar msu" },
            new CategoryDef { Name = "Images", Icon = "\uEB9F", Extensions = "jpg jpeg png gif bmp webp svg tif tiff ico heic avif psd raw" },
        };
    }
}
