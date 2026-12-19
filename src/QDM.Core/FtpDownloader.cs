using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    /// <summary>FTP / FTPS downloader with resume (REST) and multiple parallel connections.</summary>
    public class FtpDownloader : IDownloader
    {
        private readonly SpeedLimiter _global;
        private readonly SpeedLimiter _local = new();
        private readonly object _lock = new();
        private AppSettings S => CoreHost.Settings;

        public FtpDownloader(SpeedLimiter g) { _global = g; }

        static FtpWebRequest Make(DownloadItem item, AppSettings s, string method, long offset = 0)
        {
            var uri = new Uri(item.Url.Replace("ftps://", "ftp://"));
            var req = (FtpWebRequest)WebRequest.Create(new UriBuilder(uri) { UserName = "", Password = "" }.Uri);
            req.Method = method;
            req.UseBinary = true;
            req.UsePassive = true;
            req.KeepAlive = false;
            req.EnableSsl = item.Url.StartsWith("ftps", StringComparison.OrdinalIgnoreCase);
            req.Timeout = Math.Max(10, s.EffTimeout) * 1000;
            req.ReadWriteTimeout = Math.Max(15, s.EffTimeout) * 1000;
            req.Proxy = null;
            var cred = Net.CredentialsFor(item, s);
            req.Credentials = cred ?? new NetworkCredential("anonymous", "qdm@localhost");
            if (offset > 0) req.ContentOffset = offset;
            return req;
        }

        public static async Task<ProbeResult> ProbeAsync(DownloadItem item, AppSettings s, CancellationToken ct)
        {
            var r = new ProbeResult { FinalUrl = item.Url, FileName = Util.FileNameFromUrl(item.Url) };
            try
            {
                var req = Make(item, s, WebRequestMethods.Ftp.GetFileSize);
                using (ct.Register(() => req.Abort()))
                using (var resp = (FtpWebResponse)await req.GetResponseAsync())
                    r.Size = resp.ContentLength;
                r.Resumable = r.Size > 0;
                r.StatusCode = 200;
            }
            catch (WebException ex)
            {
                r.Error = (ex.Response as FtpWebResponse)?.StatusDescription?.Trim() ?? ex.Message;
                if (ex.Response is FtpWebResponse fr && (int)fr.StatusCode == 530) r.StatusCode = 401;
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        public async Task RunAsync(DownloadItem item, CancellationToken ct)
        {
            _local.BytesPerSecond = item.SpeedLimit;
            item.Status = DownloadStatus.Connecting;
            Directory.CreateDirectory(item.SaveFolder);
            ProbeResult p = null;
            for (int a = 0; ; a++)
            {
                p = await ProbeAsync(item, S, ct);
                if (p.Error == null) break;
                if (p.StatusCode == 401 || a >= S.RetryCount) throw new Exception(p.Error);
                item.Status = DownloadStatus.Retrying; item.Error = p.Error;
                await Net.WaitForNetworkAsync(ct);
                await Task.Delay(S.RetryDelayFor(item.RetryCount), ct);
            }
            item.Error = null;
            var part = HttpDownloader.PartPath(item);
            if (item.TotalSize != p.Size || !File.Exists(part)) { item.Segments.Clear(); item.Downloaded = 0; }
            item.TotalSize = p.Size;
            item.Resumable = p.Resumable;

            long total = Math.Max(0, p.Size);
            using (var fs = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                if (total > 0 && fs.Length != total) fs.SetLength(total);

            if (item.Segments.Count == 0)
            {
                int n = total > 0 ? (int)Math.Max(1, Math.Min(Math.Min(item.EffectiveConnections, 8), total / HttpDownloader.MinSegment)) : 1;
                long size = total > 0 ? total / n : 0;
                for (int i = 0; i < n; i++)
                    item.Segments.Add(new Segment { Start = i * size, End = total > 0 ? (i == n - 1 ? total - 1 : (i + 1) * size - 1) : -1 });
            }
            item.Downloaded = item.Segments.Sum(s => s.Downloaded);
            item.Status = DownloadStatus.Downloading;

            var tasks = item.Segments.Where(s => !s.Done).Select(seg => Task.Run(() => SegmentAsync(item, seg, part, ct))).ToList();
            item.ActiveConnections = tasks.Count;
            try { await Task.WhenAll(tasks); }
            finally { item.ActiveConnections = 0; }
            ct.ThrowIfCancellationRequested();
            if (total <= 0) item.TotalSize = item.Downloaded;

            var final = item.FullPath;
            if (File.Exists(final))
            {
                if (S.DuplicateAction == "overwrite" || item.Overwrite) File.Delete(final);
                else { final = Util.UniquePath(final); item.FileName = Path.GetFileName(final); }
            }
            File.Move(part, final);
        }

        private async Task SegmentAsync(DownloadItem item, Segment seg, string part, CancellationToken ct)
        {
            var buf = ArrayPool<byte>.Shared.Rent(65536);
            int failures = 0;
            try
            {
                while (!seg.Done && !ct.IsCancellationRequested)
                {
                    try
                    {
                        var req = Make(item, S, WebRequestMethods.Ftp.DownloadFile, seg.Current);
                        using var reg = ct.Register(() => { try { req.Abort(); } catch { } });
                        using var resp = (FtpWebResponse)await req.GetResponseAsync();
                        using var src = resp.GetResponseStream();
                        using var dst = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1 << 16);
                        dst.Position = seg.Current;
                        if (item.Status == DownloadStatus.Retrying) { item.Status = DownloadStatus.Downloading; item.Error = null; }
                        while (true)
                        {
                            int want = 65536;
                            if (seg.End >= 0) { long rem = seg.End - seg.Current + 1; if (rem <= 0) break; want = (int)Math.Min(want, rem); }
                            int n = await src.ReadAsync(buf.AsMemory(0, want), ct);
                            if (n <= 0) { if (seg.End < 0) seg.End = seg.Current - 1; break; }
                            await _global.WaitAsync(n, ct); await _local.WaitAsync(n, ct);
                            await dst.WriteAsync(buf.AsMemory(0, n), ct);
                            seg.Downloaded += n;
                            HttpDownloader.Account(item, n);
                            failures = 0;
                            if (QuotaManager.Exceeded) throw new QuotaException();
                        }
                        try { req.Abort(); } catch { }
                        if (seg.End < 0) break;
                    }
                    catch (Exception ex) when (ex is not QuotaException && !ct.IsCancellationRequested && failures < S.RetryCount)
                    {
                        failures++;
                        item.Status = DownloadStatus.Retrying; item.Error = ex.Message;
                        await Net.WaitForNetworkAsync(ct);
                        await Task.Delay(S.RetryDelayFor(item.RetryCount), ct);
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }
    }
}
