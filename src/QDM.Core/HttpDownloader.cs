using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QDM.Core
{
    public interface IDownloader
    {
        Task RunAsync(DownloadItem item, CancellationToken ct);
    }

    /// <summary>
    /// Multi-connection segmented HTTP/HTTPS downloader with dynamic segment splitting,
    /// resume, automatic reconnect, and global + per-file speed limiting.
    /// All connections write directly into one pre-allocated .qdm part file (no merge step).
    /// </summary>
    public class HttpDownloader : IDownloader
    {
        public const long MinSegment = 256 * 1024;
        private readonly SpeedLimiter _global;
        private readonly SpeedLimiter _local = new();
        private SafeFileHandle _file;
        private readonly object _segLock = new();
        private DownloadItem _item;
        private AppSettings S => CoreHost.Settings;

        public HttpDownloader(SpeedLimiter global) { _global = global; }

        public static string PartPath(DownloadItem item) => item.FullPath + ".qdm";

        public async Task RunAsync(DownloadItem item, CancellationToken ct)
        {
            _item = item;
            _local.BytesPerSecond = item.SpeedLimit;
            item.Status = DownloadStatus.Connecting;
            Directory.CreateDirectory(item.SaveFolder);

            // 1. Probe (with retries on network loss)
            ProbeResult probe = null;
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                probe = await Net.ProbeAsync(item, S, ct);
                if (probe.Error == null) break;
                if (probe.StatusCode is 401 or 403 or 404 or 410 || attempt >= S.RetryCount) throw new FatalDownloadException(probe.Error);
                item.Status = DownloadStatus.Retrying; item.Error = probe.Error;
                await Net.WaitForNetworkAsync(ct);
                await Task.Delay(S.RetryDelayFor(item.RetryCount), ct);
            }
            item.Error = null;
            if (!string.IsNullOrEmpty(probe.ContentType)) item.ContentType = probe.ContentType;

            var part = PartPath(item);
            bool sizeChanged = item.TotalSize > 0 && probe.Size > 0 && probe.Size != item.TotalSize;
            if (sizeChanged || !probe.Resumable || !File.Exists(part))
            {
                if (!(File.Exists(part) && probe.Resumable && !sizeChanged))
                {
                    item.Segments.Clear();
                    item.Downloaded = 0;
                }
            }
            item.TotalSize = probe.Size;
            item.Resumable = probe.Resumable && probe.Size > 0;
            DiskSpace.Ensure(item.SaveFolder, item.TotalSize > 0 ? item.TotalSize - item.Downloaded : 0);

            if (!item.Resumable)
            {
                await SingleStreamAsync(item, part, ct);
            }
            else
            {
                await SegmentedAsync(item, part, ct);
            }

            // finalize
            _file?.Dispose(); _file = null;
            var final = item.FullPath;
            if (File.Exists(final))
            {
                if (S.DuplicateAction == "overwrite" || item.Overwrite) File.Delete(final);
                else { final = Util.UniquePath(final); item.FileName = Path.GetFileName(final); }
            }
            File.Move(part, final);
        }

        // ---------------- single connection (unknown size / no range support) ----------------
        private async Task SingleStreamAsync(DownloadItem item, string part, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    item.Segments.Clear();
                    item.Segments.Add(new Segment { Start = 0, End = item.TotalSize > 0 ? item.TotalSize - 1 : -1 });
                    item.Downloaded = 0;
                    var cred = Net.CredentialsFor(item, S);
                    var client = Net.Client(S, cred);
                    try
                    {
                        using var req = Net.Request(item, S);
                        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                        resp.EnsureSuccessStatusCode();
                        item.Status = DownloadStatus.Downloading; item.ActiveConnections = 1;
                        await using var src = await resp.Content.ReadAsStreamAsync(ct);
                        await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, true);
                        var buf = ArrayPool<byte>.Shared.Rent(65536);
                        try
                        {
                            var seg = item.Segments[0];
                            while (true)
                            {
                                using var rt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                rt.CancelAfter(TimeSpan.FromSeconds(Math.Max(15, S.EffTimeout)));
                                int n = await src.ReadAsync(buf.AsMemory(0, 65536), rt.Token);
                                if (n <= 0) break;
                                await _global.WaitAsync(n, ct); await _local.WaitAsync(n, ct);
                                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                                seg.Downloaded += n;
                                Account(item, n);
                                if (QuotaManager.Exceeded) throw new QuotaException();
                            }
                        }
                        finally { ArrayPool<byte>.Shared.Return(buf); }
                        if (item.TotalSize <= 0) item.TotalSize = item.Downloaded;
                        return;
                    }
                    finally { if (cred != null) client.Dispose(); item.ActiveConnections = 0; }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is not QuotaException && Net.IsNetworkError(ex) && attempt < S.RetryCount)
                {
                    item.Status = DownloadStatus.Retrying; item.Error = ex.Message;
                    await Net.WaitForNetworkAsync(ct);
                    await Task.Delay(S.RetryDelayFor(item.RetryCount), ct);
                }
            }
        }

        // ---------------- multi connection ----------------
        private async Task SegmentedAsync(DownloadItem item, string part, CancellationToken ct)
        {
            long total = item.TotalSize;
            var fs = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite, 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
            if (fs.Length != total) { try { fs.SetLength(total); } catch { } }
            _file = fs.SafeFileHandle;

            lock (_segLock)
            {
                if (item.Segments.Count == 0 || item.Segments.Any(s => s.End < 0 || s.End >= total))
                {
                    item.Segments.Clear();
                    int n = (int)Math.Max(1, Math.Min(item.EffectiveConnections, total / MinSegment));
                    long size = total / n;
                    for (int i = 0; i < n; i++)
                    {
                        long st = i * size;
                        long en = i == n - 1 ? total - 1 : st + size - 1;
                        item.Segments.Add(new Segment { Start = st, End = en });
                    }
                    item.Downloaded = 0;
                }
                foreach (var s in item.Segments) s.Active = false;
                item.Downloaded = item.Segments.Sum(s => Math.Min(s.Downloaded, s.End - s.Start + 1));
            }

            item.Status = DownloadStatus.Downloading;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Exception fatal = null;
            var workers = new List<Task>();
            for (int i = 0; i < item.EffectiveConnections; i++)
            {
                workers.Add(Task.Run(async () =>
                {
                    try { await WorkerAsync(item, linked.Token); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { fatal ??= ex; linked.Cancel(); }
                }));
                await Task.Delay(60, ct); // ramp-up: avoid hammering the server
            }
            await Task.WhenAll(workers);
            await fs.FlushAsync(CancellationToken.None);
            fs.Dispose(); _file = null;
            ct.ThrowIfCancellationRequested();
            if (fatal != null) throw fatal;
            lock (_segLock)
            {
                if (item.Segments.Any(s => !s.Done)) throw new Exception("Incomplete download");
            }
        }

        private Segment Acquire(DownloadItem item)
        {
            lock (_segLock)
            {
                var free = item.Segments.Where(s => !s.Active && !s.Done).OrderBy(s => s.Start).FirstOrDefault();
                if (free != null) { free.Active = true; return free; }
                // dynamic splitting: steal half of the largest remaining active segment
                var big = item.Segments.Where(s => s.Active && !s.Done && s.Remaining > MinSegment * 2).OrderByDescending(s => s.Remaining).FirstOrDefault();
                if (big == null) return null;
                long mid = big.Current + big.Remaining / 2;
                var ns = new Segment { Start = mid, End = big.End, Active = true };
                big.End = mid - 1;
                item.Segments.Add(ns);
                return ns;
            }
        }

        private async Task WorkerAsync(DownloadItem item, CancellationToken ct)
        {
            var cred = Net.CredentialsFor(item, S);
            var client = Net.Client(S, cred);
            var buf = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var seg = Acquire(item);
                    if (seg == null) return;
                    int failures = 0;
                    lock (_segLock) item.ActiveConnections = item.Segments.Count(s => s.Active);
                    try
                    {
                        while (!seg.Done && !ct.IsCancellationRequested)
                        {
                            try
                            {
                                long from, to;
                                lock (_segLock) { from = seg.Current; to = seg.End; }
                                using var req = Net.Request(item, S, from, to);
                                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { lock (_segLock) seg.Downloaded = seg.End - seg.Start + 1; break; }
                                if ((int)resp.StatusCode is 429 or 503)
                                {
                                    // Server is throttling: this connection steps back so fewer run in parallel.
                                    int act; lock (_segLock) act = item.Segments.Count(x => x.Active);
                                    item.Error = Loc.T("err_busy");
                                    Log.Warn($"{item.FileName}: HTTP {(int)resp.StatusCode}, connections {act} -> {Math.Max(1, act - 1)}");
                                    if (act > 1) return;
                                    var wait = resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date is DateTimeOffset d ? d - DateTimeOffset.Now : TimeSpan.FromSeconds(5));
                                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 2, 60)), ct);
                                    continue;
                                }
                                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone)
                                    throw new FatalDownloadException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
                                resp.EnsureSuccessStatusCode();
                                if (resp.StatusCode != HttpStatusCode.PartialContent && from > 0)
                                    throw new FatalDownloadException("Server stopped accepting ranges");
                                if (item.Status == DownloadStatus.Retrying) { item.Status = DownloadStatus.Downloading; item.Error = null; }
                                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                                while (true)
                                {
                                    int want;
                                    lock (_segLock)
                                    {
                                        long rem = seg.End - seg.Current + 1;
                                        if (rem <= 0) break;
                                        want = (int)Math.Min(65536, rem);
                                    }
                                    using var rt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                    rt.CancelAfter(TimeSpan.FromSeconds(Math.Max(15, S.EffTimeout)));
                                    int n;
                                    try { n = await src.ReadAsync(buf.AsMemory(0, want), rt.Token); }
                                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Read timeout"); }
                                    if (n <= 0) break;
                                    await _global.WaitAsync(n, ct); await _local.WaitAsync(n, ct);
                                    long pos;
                                    lock (_segLock)
                                    {
                                        long rem = seg.End - seg.Current + 1;   // segment may have been split meanwhile
                                        if (rem <= 0) break;
                                        if (n > rem) n = (int)rem;
                                        pos = seg.Current;
                                    }
                                    await RandomAccess.WriteAsync(_file, buf.AsMemory(0, n), pos, ct);
                                    lock (_segLock) seg.Downloaded += n;
                                    Account(item, n);
                                    failures = 0;
                                    if (QuotaManager.Exceeded) throw new QuotaException();
                                }
                            }
                            catch (Exception ex) when (ex is not FatalDownloadException and not QuotaException && !ct.IsCancellationRequested && (Net.IsNetworkError(ex) || ex is HttpRequestException))
                            {
                                failures++;
                                if (failures > S.RetryCount) throw;
                                item.Status = DownloadStatus.Retrying; item.Error = ex.Message;
                                await Net.WaitForNetworkAsync(ct);
                                await Task.Delay(S.RetryDelayFor(failures), ct);
                            }
                        }
                    }
                    finally
                    {
                        lock (_segLock) { seg.Active = false; item.ActiveConnections = item.Segments.Count(s => s.Active); }
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
                if (cred != null) client.Dispose();
            }
        }

        internal static void Account(DownloadItem item, int n)
        {
            item.AddDownloaded(n);
            QuotaManager.Add(n);
            DownloadManager.Instance?.AddBytes(n);
        }
    }

    public class FatalDownloadException : Exception { public FatalDownloadException(string m) : base(m) { } }
    public class DiskFullException : Exception { public DiskFullException(string m) : base(m) { } }

    public static class DiskSpace
    {
        /// <summary>Throws a readable error when the target drive cannot hold the rest of the file (plus 50 MB headroom).
        /// Pre-allocated .qdm files already reserve their size, so only the unreserved remainder is needed.</summary>
        public static void Ensure(string folder, long needed)
        {
            if (needed <= 0) return;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(folder));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return; // network share: no reliable number
                var d = new DriveInfo(root);
                if (d.AvailableFreeSpace < needed + 50L * 1024 * 1024)
                    throw new DiskFullException(Loc.F("DiskFull", root.TrimEnd('\\'), Util.FormatSize(needed), Util.FormatSize(d.AvailableFreeSpace)));
            }
            catch (DiskFullException) { throw; }
            catch { }
        }

        public static bool IsDiskFull(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (e is DiskFullException || (e is IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27)) return true;
            return false;
        }
    }

    /// <summary>Turns exceptions into a short reason the user can act on; the technical detail goes to the log.</summary>
    public static class Errors
    {
        public static string Describe(Exception ex, DownloadItem item)
        {
            var msg = (ex.InnerException?.Message ?? ex.Message ?? "").Split('\n')[0];
            Log.Error($"{item?.FileName} ({item?.Url})", ex);
            if (ex is DiskFullException or VideoException) return ex.Message;
            if (DiskSpace.IsDiskFull(ex)) return Loc.T("err_disk");
            var m = System.Text.RegularExpressions.Regex.Match(msg, @"HTTP (\d{3})");
            int code = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            if (code == 0) for (var e = ex; e != null; e = e.InnerException) if (e is System.Net.Http.HttpRequestException h && h.StatusCode != null) { code = (int)h.StatusCode; break; }
            if (code is 403 or 410 && item != null && item.Downloaded > 0) return Loc.T("err_expired");
            if (code is 401 or 403) return Loc.F("err_forbidden", code);
            if (code is 404 or 410) return Loc.T("err_notfound");
            if (code is 429 or 503) return Loc.T("err_busy");
            if (code >= 400) return Loc.F("err_server", code);
            for (var e = ex; e != null; e = e.InnerException)
                if (e is TimeoutException || e is TaskCanceledException) return Loc.T("err_timeout");
            if (Net.IsNetworkError(ex)) return Loc.T("err_net");
            return msg;
        }
    }
    public class QuotaException : Exception { public QuotaException() : base(Loc.T("QuotaReached")) { } }
}
