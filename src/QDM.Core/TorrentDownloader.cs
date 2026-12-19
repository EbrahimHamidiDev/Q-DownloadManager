using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;

namespace QDM.Core
{
    /// <summary>One BitTorrent engine (MonoTorrent) shared by all torrent downloads.</summary>
    public static class TorrentEngine
    {
        static ClientEngine _engine;
        static readonly SemaphoreSlim Gate = new(1, 1);
        public static string Dir => Path.Combine(Util.DataDir, "Torrents");

        public static string TorrentFileFor(DownloadItem i) => Path.Combine(Dir, i.Id + ".torrent");

        static EngineSettings Build(AppSettings s)
        {
            var port = s.TorrentPort is > 0 and < 65536 ? s.TorrentPort : 0;
            var b = new EngineSettingsBuilder
            {
                CacheDirectory = Path.Combine(Dir, "cache"),
                AllowPortForwarding = true,
                AutoSaveLoadDhtCache = true,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadMagnetLinkMetadata = true,
                ListenEndPoints = new Dictionary<string, IPEndPoint> { { "ipv4", new IPEndPoint(IPAddress.Any, port) } },
                DhtEndPoint = s.TorrentDht ? new IPEndPoint(IPAddress.Any, port) : null,
                MaximumUploadRate = Math.Max(0, s.TorrentUploadLimitKB) * 1024,
                MaximumDownloadRate = s.SpeedLimitEnabled ? (int)Math.Min(int.MaxValue, s.GlobalSpeedLimit * 1024) : 0,
            };
            if (!s.TorrentEncryption)
                b.AllowedEncryption = new List<MonoTorrent.Connections.EncryptionType> { MonoTorrent.Connections.EncryptionType.PlainText, MonoTorrent.Connections.EncryptionType.RC4Header, MonoTorrent.Connections.EncryptionType.RC4Full };
            return b.ToSettings();
        }

        public static async Task<ClientEngine> GetAsync()
        {
            await Gate.WaitAsync();
            try
            {
                if (_engine == null)
                {
                    Directory.CreateDirectory(Path.Combine(Dir, "cache"));
                    _engine = new ClientEngine(Build(CoreHost.Settings));
                    _engine.CriticalException += (_, e) => Log.Error("Torrent engine", e.Exception);
                }
                return _engine;
            }
            finally { Gate.Release(); }
        }

        /// <summary>Applies changed settings (upload limit, speed limit) to the running engine.</summary>
        public static async Task ApplySettingsAsync()
        {
            if (_engine == null) return;
            try { await _engine.UpdateSettingsAsync(Build(CoreHost.Settings)); } catch (Exception ex) { Log.Warn("Torrent settings: " + ex.Message); }
        }

        public static async Task ShutdownAsync()
        {
            var e = _engine; _engine = null;
            if (e == null) return;
            try { await e.StopAllAsync(TimeSpan.FromSeconds(3)); } catch { }
            try { e.Dispose(); } catch { }
        }

        public static bool IsMagnet(string s) => s != null && s.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);

        /// <summary>Reads a .torrent from a magnet link (asks peers via DHT/trackers), a web address, or a local file.</summary>
        public static async Task<byte[]> FetchAsync(string address, CancellationToken ct)
        {
            address = address.Trim();
            if (IsMagnet(address))
            {
                var magnet = MagnetLink.Parse(address);
                var engine = await GetAsync();
                // a manager left over from an earlier attempt blocks the metadata download
                var old = engine.Torrents.FirstOrDefault(t => t.InfoHashes == magnet.InfoHashes);
                if (old != null) { try { await old.StopAsync(); await engine.RemoveAsync(old, RemoveMode.KeepAllData); } catch { } }
                var data = await engine.DownloadMetadataAsync(magnet, ct);
                if (Torrent.TryLoad(data.Span, out _)) return data.ToArray(); // MonoTorrent 3 returns a complete .torrent
                // older behaviour: only the info dictionary is the bencoded "info" dictionary; wrap it with the trackers into a full .torrent
                var info = MonoTorrent.BEncoding.BEncodedValue.Decode<MonoTorrent.BEncoding.BEncodedDictionary>(data.ToArray());
                var dict = new MonoTorrent.BEncoding.BEncodedDictionary { ["info"] = info };
                var trackers = magnet.AnnounceUrls?.ToList() ?? new List<string>();
                if (trackers.Count > 0)
                {
                    dict["announce"] = new MonoTorrent.BEncoding.BEncodedString(trackers[0]);
                    var list = new MonoTorrent.BEncoding.BEncodedList();
                    foreach (var t in trackers) list.Add(new MonoTorrent.BEncoding.BEncodedList { new MonoTorrent.BEncoding.BEncodedString(t) });
                    dict["announce-list"] = list;
                }
                return dict.Encode();
            }
            if (File.Exists(address)) return await File.ReadAllBytesAsync(address, ct);
            if (Uri.TryCreate(address, UriKind.Absolute, out var u) && u.IsFile && File.Exists(u.LocalPath)) return await File.ReadAllBytesAsync(u.LocalPath, ct);
            var client = Net.Client(CoreHost.Settings);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            using var req = new HttpRequestMessage(HttpMethod.Get, address);
            req.Headers.TryAddWithoutValidation("User-Agent", CoreHost.Settings.EffUserAgent);
            using var resp = await client.SendAsync(req, cts.Token);
            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsByteArrayAsync(cts.Token);
        }
    }

    /// <summary>Downloads a torrent: selected files only, resumable (fast-resume data in the cache), seeding optional.</summary>
    public class TorrentDownloader : IDownloader
    {
        public async Task RunAsync(DownloadItem item, CancellationToken ct)
        {
            item.Status = DownloadStatus.Connecting;
            item.Detail = Loc.T("TorrentMeta");
            Directory.CreateDirectory(TorrentEngine.Dir);
            var tf = TorrentEngine.TorrentFileFor(item);
            if (!File.Exists(tf))
            {
                var bytes = await TorrentEngine.FetchAsync(item.Url, ct);
                await File.WriteAllBytesAsync(tf, bytes, ct);
            }
            var torrent = await Torrent.LoadAsync(tf);
            var engine = await TorrentEngine.GetAsync();
            var old = engine.Torrents.FirstOrDefault(t => t.InfoHashes == torrent.InfoHashes);
            if (old != null) { try { await old.StopAsync(); await engine.RemoveAsync(old, RemoveMode.KeepAllData); } catch { } }

            Directory.CreateDirectory(item.SaveFolder);
            var m = await engine.AddAsync(torrent, item.SaveFolder, new TorrentSettingsBuilder
            {
                CreateContainingDirectory = true,
                MaximumDownloadRate = item.SpeedLimit > 0 ? (int)Math.Min(int.MaxValue, item.SpeedLimit) : 0,
                AllowDht = CoreHost.Settings.TorrentDht,
            }.ToSettings());
            long total = 0;
            for (int k = 0; k < m.Files.Count; k++)
            {
                if (item.SkippedFiles?.Contains(k) == true) await m.SetFilePriorityAsync(m.Files[k], Priority.DoNotDownload);
                else total += m.Files[k].Length;
            }
            item.TotalSize = total;
            item.FileName = torrent.Files.Count == 1 ? Path.GetFileName(torrent.Files[0].Path) : torrent.Name;
            bool finished = false;
            try
            {
                await m.StartAsync();
                long last = item.Downloaded;
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(500, ct).ContinueWith(_ => { });
                    if (m.State == TorrentState.Error) throw new Exception(m.Error?.Exception?.Message ?? m.Error?.Reason.ToString() ?? "torrent error");
                    long done = total > 0 ? (long)(m.PartialProgress / 100.0 * total) : 0;
                    var delta = done - last;
                    if (delta > 0) { QuotaManager.Add(delta); DownloadManager.Instance?.AddBytes(delta); }
                    last = done;
                    item.Downloaded = done;
                    item.ActiveConnections = m.OpenConnections;
                    item.PeersText = Loc.F("TorrentSeedsPeers", m.Peers.Seeds, m.Peers.Leechs);
                    switch (m.State)
                    {
                        case TorrentState.Hashing: item.Status = DownloadStatus.Connecting; item.Detail = Loc.T("TorrentChecking"); break;
                        case TorrentState.Metadata: case TorrentState.Starting: case TorrentState.FetchingHashes: item.Status = DownloadStatus.Connecting; item.Detail = Loc.T("TorrentMeta"); break;
                        default:
                            if (m.Monitor.DownloadRate > 0 || done > 0) { if (item.Status != DownloadStatus.Downloading) { item.Status = DownloadStatus.Downloading; item.Detail = null; } }
                            else { item.Status = DownloadStatus.Connecting; item.Detail = Loc.T("TorrentPeers") + "  " + item.PeersText; }
                            break;
                    }
                    if (QuotaManager.Exceeded) throw new QuotaException();
                    if (m.Complete || m.State == TorrentState.Seeding || (total > 0 && m.PartialProgress >= 100.0)) { finished = true; break; }
                }
                ct.ThrowIfCancellationRequested();
                item.Downloaded = total;
            }
            finally
            {
                item.ActiveConnections = 0;
                if (!(finished && CoreHost.Settings.TorrentSeed))
                {
                    try { await m.StopAsync(TimeSpan.FromSeconds(5)); } catch { }
                    try { await engine.RemoveAsync(m, RemoveMode.KeepAllData); } catch { }
                }
            }
        }
    }
}
