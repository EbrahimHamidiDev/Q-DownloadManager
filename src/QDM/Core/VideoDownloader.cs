using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    public class VideoFormat
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public long Size { get; set; }
        public override string ToString() => Label;
    }

    public class VideoInfo
    {
        public string Title, Thumbnail, Extractor, WebpageUrl, Error;
        public double Duration;
        public bool IsPlaylist;
        public int Entries;
        public List<VideoFormat> Formats = new();
    }

    /// <summary>Video downloads from YouTube and 1000+ sites via the yt-dlp engine (auto-installed).</summary>
    public class VideoDownloader : IDownloader
    {
        const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        const string FfmpegUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

        public static string YtDlp => !string.IsNullOrEmpty(App.Settings.YtDlpPath) && File.Exists(App.Settings.YtDlpPath) ? App.Settings.YtDlpPath : Path.Combine(Util.ToolsDir, "yt-dlp.exe");
        public static string Ffmpeg => !string.IsNullOrEmpty(App.Settings.FfmpegPath) && File.Exists(App.Settings.FfmpegPath) ? App.Settings.FfmpegPath : Path.Combine(Util.ToolsDir, "ffmpeg.exe");
        public static bool HasYtDlp => File.Exists(YtDlp);
        public static bool HasFfmpeg => File.Exists(Ffmpeg);

        public static async Task EnsureYtDlpAsync(IProgress<double> progress, CancellationToken ct, bool force = false)
        {
            if (HasYtDlp && !force) return;
            await DownloadToolAsync(YtDlpUrl, Path.Combine(Util.ToolsDir, "yt-dlp.exe"), progress, ct);
        }

        public static async Task EnsureFfmpegAsync(IProgress<double> progress, CancellationToken ct, bool force = false)
        {
            if (HasFfmpeg && !force) return;
            var zip = Path.Combine(Util.TempDir, "ffmpeg.zip");
            await DownloadToolAsync(FfmpegUrl, zip, progress, ct);
            using (var z = ZipFile.OpenRead(zip))
            {
                foreach (var e in z.Entries.Where(e => e.Name is "ffmpeg.exe" or "ffprobe.exe"))
                    e.ExtractToFile(Path.Combine(Util.ToolsDir, e.Name), true);
            }
            try { File.Delete(zip); } catch { }
        }

        static async Task DownloadToolAsync(string url, string dest, IProgress<double> progress, CancellationToken ct)
        {
            var client = Net.Client(App.Settings);
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1, got = 0;
            var tmp = dest + ".tmp";
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[81920]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (total > 0) progress?.Report(got * 100.0 / total);
                }
            }
            File.Move(tmp, dest, true);
        }

        static void CommonArgs(List<string> a, DownloadItem item)
        {
            var s = App.Settings;
            a.Add("--no-colors"); a.Add("--encoding"); a.Add("utf-8");
            var proxy = Net.ProxyForTools(s);
            if (proxy != null) { a.Add("--proxy"); a.Add(proxy); }
            if (item != null)
            {
                if (!string.IsNullOrEmpty(item.Referer)) { a.Add("--referer"); a.Add(item.Referer); }
                if (!string.IsNullOrEmpty(item.Cookies)) { a.Add("--add-header"); a.Add("Cookie:" + item.Cookies); }
                if (!string.IsNullOrEmpty(item.UserAgent)) { a.Add("--user-agent"); a.Add(item.UserAgent); }
                if (!string.IsNullOrEmpty(item.Username)) { a.Add("-u"); a.Add(item.Username); a.Add("-p"); a.Add(item.Password ?? ""); }
            }
            if (HasFfmpeg) { a.Add("--ffmpeg-location"); a.Add(Ffmpeg); }
        }

        public static async Task<VideoInfo> AnalyzeAsync(DownloadItem item, bool playlist, CancellationToken ct)
        {
            var info = new VideoInfo();
            var a = new List<string> { "-J", "--no-warnings" };
            if (!playlist) a.Add("--no-playlist"); else a.Add("--flat-playlist");
            CommonArgs(a, item);
            a.Add(item.Url);
            var (code, stdout, stderr) = await RunCaptureAsync(a, ct);
            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                info.Error = stderr.Split('\n').LastOrDefault(l => l.Contains("ERROR"))?.Trim() ?? stderr.Trim();
                return info;
            }
            using var doc = JsonDocument.Parse(stdout);
            var r = doc.RootElement;
            info.Title = Str(r, "title"); info.Thumbnail = Str(r, "thumbnail"); info.Extractor = Str(r, "extractor_key");
            info.WebpageUrl = Str(r, "webpage_url") ?? item.Url;
            if (r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number) info.Duration = d.GetDouble();
            if (Str(r, "_type") == "playlist")
            {
                info.IsPlaylist = true;
                info.Entries = r.TryGetProperty("entries", out var en) && en.ValueKind == JsonValueKind.Array ? en.GetArrayLength() : 0;
            }
            info.Formats.Add(new VideoFormat { Id = "bv*+ba/b", Label = Loc.T("BestQuality") });
            if (r.TryGetProperty("formats", out var fmts) && fmts.ValueKind == JsonValueKind.Array)
            {
                var heights = new SortedSet<int>(Comparer<int>.Create((x, y) => y.CompareTo(x)));
                long durSize(JsonElement f) => f.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number ? fs.GetInt64()
                    : f.TryGetProperty("filesize_approx", out var fa) && fa.ValueKind == JsonValueKind.Number ? fa.GetInt64() : 0;
                var list = fmts.EnumerateArray().ToList();
                foreach (var f in list)
                    if (f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number && Str(f, "vcodec") != "none") heights.Add(h.GetInt32());
                foreach (var h in heights)
                {
                    long size = list.Where(f => f.TryGetProperty("height", out var hh) && hh.ValueKind == JsonValueKind.Number && hh.GetInt32() == h).Select(durSize).DefaultIfEmpty(0).Max();
                    var label = h >= 2160 ? $"4K ({h}p)" : h >= 1440 ? $"2K ({h}p)" : $"{h}p";
                    info.Formats.Add(new VideoFormat { Id = $"bv*[height<={h}]+ba/b[height<={h}]", Label = label + (size > 0 ? "  ~" + Util.FormatSize(size) : ""), Size = size });
                }
            }
            info.Formats.Add(new VideoFormat { Id = "audio-mp3", Label = Loc.T("AudioOnly") });
            return info;
        }

        static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        static async Task<(int, string, string)> RunCaptureAsync(List<string> args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(YtDlp) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, await o, await e);
        }

        public async Task RunAsync(DownloadItem item, CancellationToken ct)
        {
            item.Status = DownloadStatus.Connecting;
            await EnsureYtDlpAsync(null, ct);
            if (!HasFfmpeg) { try { await EnsureFfmpegAsync(null, ct); } catch (OperationCanceledException) { throw; } catch { } }
            Directory.CreateDirectory(item.SaveFolder);
            var a = new List<string> { "--newline", "--continue", "--no-mtime", "--windows-filenames",
                "--progress-template", "download:QDMP %(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(info.title)s",
                "--print", "after_move:QDMF %(filepath)s",
                "-N", Math.Clamp(item.EffectiveConnections, 1, 16).ToString(CultureInfo.InvariantCulture),
                "-P", item.SaveFolder, "-P", "temp:" + Util.TempDir };
            var fmt = string.IsNullOrEmpty(item.VideoFormat) ? "bv*+ba/b" : item.VideoFormat;
            bool playlist = item.Description?.Contains("[playlist]") == true;
            if (!playlist) a.Add("--no-playlist");
            if (fmt == "audio-mp3")
            {
                a.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
            }
            else
            {
                if (HasFfmpeg) a.AddRange(new[] { "-f", fmt, "--merge-output-format", "mp4" });
                else
                {
                    // without ffmpeg we can only take pre-merged (progressive) streams
                    var m = System.Text.RegularExpressions.Regex.Match(fmt, @"height<=(\d+)");
                    a.AddRange(new[] { "-f", m.Success ? $"b[height<={m.Groups[1].Value}]/b" : "b" });
                }
            }
            if (item.Description?.Contains("[subs]") == true) a.AddRange(new[] { "--write-subs", "--sub-langs", "fa,en.*", "--embed-subs" });
            if (playlist) a.AddRange(new[] { "-o", "%(playlist_title|Playlist)s/%(playlist_index)03d - %(title)s.%(ext)s" });
            else a.AddRange(new[] { "-o", "%(title).180B.%(ext)s" });
            long lim = item.SpeedLimit > 0 ? item.SpeedLimit : (App.Settings.SpeedLimitEnabled ? App.Settings.GlobalSpeedLimit * 1024 : 0);
            if (lim > 0) a.AddRange(new[] { "-r", lim.ToString(CultureInfo.InvariantCulture) });
            a.AddRange(new[] { "--retries", App.Settings.RetryCount.ToString(), "--fragment-retries", App.Settings.RetryCount.ToString() });
            CommonArgs(a, item);
            a.Add(item.Url);

            var psi = new ProcessStartInfo(YtDlp) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (var x in a) psi.ArgumentList.Add(x);
            using var p = new Process { StartInfo = psi };
            var err = new StringBuilder();
            string finalPath = null;
            long lastBytes = 0;
            p.OutputDataReceived += (_, e) =>
            {
                var l = e.Data; if (l == null) return;
                if (l.StartsWith("QDMP "))
                {
                    var parts = l.Substring(5).Split('|');
                    long dl = L(parts, 0), tot = L(parts, 1); if (tot <= 0) tot = L(parts, 2);
                    if (dl < lastBytes) lastBytes = 0; // next fragment/file
                    var delta = dl - lastBytes; lastBytes = dl;
                    if (delta > 0) HttpDownloader.Account(item, (int)Math.Min(int.MaxValue, delta));
                    if (tot > 0 && tot != item.TotalSize) item.TotalSize = tot;
                    if (item.Downloaded > tot && tot > 0) item.Downloaded = dl;
                    item.Status = DownloadStatus.Downloading; item.ActiveConnections = item.EffectiveConnections;
                    if (parts.Length > 5 && !string.IsNullOrWhiteSpace(parts[5]) && parts[5] != "NA" && item.Description?.Contains("[named]") != true)
                    { item.FileName = Util.SanitizeFileName(parts[5]); item.Description = (item.Description ?? "") + "[named]"; }
                }
                else if (l.StartsWith("QDMF ")) finalPath = l.Substring(5).Trim();
                else if (l.Contains("[Merger]") || l.Contains("[ExtractAudio]")) item.Status = DownloadStatus.Merging;
            };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) err.AppendLine(e.Data); };
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            using (ct.Register(() => { try { p.Kill(true); } catch { } }))
                await p.WaitForExitAsync(CancellationToken.None);
            item.ActiveConnections = 0;
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode != 0)
            {
                var msg = err.ToString().Split('\n').LastOrDefault(x => x.Contains("ERROR")) ?? err.ToString().Trim().Split('\n').LastOrDefault() ?? "yt-dlp failed";
                throw new Exception(msg.Replace("ERROR:", "").Trim());
            }
            if (!string.IsNullOrEmpty(finalPath) && File.Exists(finalPath))
            {
                item.SaveFolder = Path.GetDirectoryName(finalPath);
                item.FileName = Path.GetFileName(finalPath);
                item.TotalSize = new FileInfo(finalPath).Length;
                item.Downloaded = item.TotalSize;
            }
        }

        static long L(string[] p, int i) => i < p.Length && double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (long)v : 0;
    }
}
