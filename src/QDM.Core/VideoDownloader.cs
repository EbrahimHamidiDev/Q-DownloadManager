using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QDM.Platform;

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
        public VideoText.Problem Problem;
        public double Duration;
        public bool IsPlaylist;
        public int Entries;
        public List<VideoFormat> Formats = new();
    }

    /// <summary>
    /// Video downloads from YouTube, Instagram, TikTok, X and 1800+ sites via yt-dlp.
    /// The engine (yt-dlp), its JavaScript runtime (Deno, needed by YouTube) and FFmpeg are installed on first use,
    /// with visible progress, through the same proxy / VPN the downloads use.
    /// </summary>
    public class VideoDownloader : IDownloader
    {
        // Where each helper comes from depends on the system (QDM.Platform.*): Windows .exe builds, Linux / macOS binaries,
        // or the system package (ffmpeg from apt / Homebrew) when there is no build to download.
        static ToolInfo YtDlpInfo => CoreHost.Platform?.Tools.YtDlp ?? new ToolInfo { FileName = "yt-dlp.exe", Url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe" };
        static ToolInfo FfmpegInfo => CoreHost.Platform?.Tools.Ffmpeg ?? new ToolInfo { FileName = "ffmpeg.exe", Url = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip", Archive = "zip", Entries = new[] { "ffmpeg.exe", "ffprobe.exe" } };
        static ToolInfo DenoInfo => CoreHost.Platform?.Tools.Deno ?? new ToolInfo { FileName = "deno.exe", Url = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip", Archive = "zip", Entries = new[] { "deno.exe" } };

        static string Pick(string custom, ToolInfo t)
        {
            if (!string.IsNullOrEmpty(custom) && File.Exists(custom)) return custom;
            var local = Path.Combine(Util.ToolsDir, t.FileName);
            if (File.Exists(local) || string.IsNullOrEmpty(t.PathName)) return local;
            return FindOnPath(t.PathName) ?? local;
        }

        /// <summary>A program installed by the system (e.g. /usr/bin/ffmpeg, /opt/homebrew/bin/ffmpeg).</summary>
        static string FindOnPath(string name)
        {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (OperatingSystem.IsMacOS()) { dirs.Add("/opt/homebrew/bin"); dirs.Add("/usr/local/bin"); }
            foreach (var d in dirs)
            {
                try { var f = Path.Combine(d, name); if (File.Exists(f)) return f; } catch { }
            }
            return null;
        }

        public static string YtDlp => Pick(CoreHost.Settings.YtDlpPath, YtDlpInfo);
        public static string Ffmpeg => Pick(CoreHost.Settings.FfmpegPath, FfmpegInfo);
        public static string Deno => Pick(CoreHost.Settings.DenoPath, DenoInfo);
        public static bool HasYtDlp => File.Exists(YtDlp);
        public static bool HasFfmpeg => File.Exists(Ffmpeg);
        public static bool HasDeno => File.Exists(Deno);

        static readonly SemaphoreSlim ToolLock = new(1, 1);

        // ------------------------------------------------------------------ tools
        public static async Task EnsureYtDlpAsync(IProgress<double> progress, CancellationToken ct, bool force = false)
        {
            if (HasYtDlp && !force) return;
            await ToolLock.WaitAsync(ct);
            try
            {
                if (HasYtDlp && !force) return;
                await InstallToolAsync(YtDlpInfo, progress, ct);
                CoreHost.Settings.LastYtDlpUpdate = DateTime.Now;
            }
            finally { ToolLock.Release(); }
        }

        public static async Task EnsureFfmpegAsync(IProgress<double> progress, CancellationToken ct, bool force = false)
        {
            if (HasFfmpeg && !force) return;
            await ToolLock.WaitAsync(ct);
            try
            {
                if (HasFfmpeg && !force) return;
                await InstallToolAsync(FfmpegInfo, progress, ct);
            }
            finally { ToolLock.Release(); }
        }

        /// <summary>YouTube makes yt-dlp solve JavaScript challenges; without a runtime only a few low formats (or none) come back.</summary>
        public static async Task EnsureDenoAsync(IProgress<double> progress, CancellationToken ct, bool force = false)
        {
            if (HasDeno && !force) return;
            await ToolLock.WaitAsync(ct);
            try
            {
                if (HasDeno && !force) return;
                await InstallToolAsync(DenoInfo, progress, ct);
            }
            finally { ToolLock.Release(); }
        }

        /// <summary>Downloads one helper into the Tools folder: a single file, or the listed files out of a zip / tar.xz.</summary>
        static async Task InstallToolAsync(ToolInfo t, IProgress<double> progress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(t.Url)) throw new VideoException(string.IsNullOrEmpty(t.InstallHint) ? Loc.T("ToolInstallHint") : t.InstallHint);
            var dest = Path.Combine(Util.ToolsDir, t.FileName);
            if (t.Archive == "none")
            {
                await DownloadToolAsync(t.Url, dest, progress, ct);
                CoreHost.Platform?.Tools.MakeExecutable(dest);
                return;
            }
            var arc = Path.Combine(Util.TempDir, t.FileName + (t.Archive == "zip" ? ".zip" : ".tar.xz"));
            await DownloadToolAsync(t.Url, arc, progress, ct);
            try
            {
                if (t.Archive == "zip")
                {
                    using var z = ZipFile.OpenRead(arc);
                    foreach (var e in z.Entries.Where(e => t.Entries.Contains(e.Name)))
                    {
                        var to = Path.Combine(Util.ToolsDir, e.Name);
                        e.ExtractToFile(to, true);
                        CoreHost.Platform?.Tools.MakeExecutable(to);
                    }
                }
                else
                {
                    // tar.xz (FFmpeg for Linux): the system tar handles xz
                    var tmp = Path.Combine(Util.TempDir, "x-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tmp);
                    try
                    {
                        var psi = new ProcessStartInfo("tar") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                        psi.ArgumentList.Add("-xJf"); psi.ArgumentList.Add(arc); psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(tmp);
                        using (var p = Process.Start(psi)) { var err = await p.StandardError.ReadToEndAsync(ct); await p.WaitForExitAsync(ct); if (p.ExitCode != 0) throw new IOException("tar: " + err.Trim()); }
                        foreach (var f in Directory.EnumerateFiles(tmp, "*", SearchOption.AllDirectories).Where(f => t.Entries.Contains(Path.GetFileName(f))))
                        {
                            var to = Path.Combine(Util.ToolsDir, Path.GetFileName(f));
                            File.Copy(f, to, true);
                            CoreHost.Platform?.Tools.MakeExecutable(to);
                        }
                    }
                    finally { try { Directory.Delete(tmp, true); } catch { } }
                }
            }
            finally { try { File.Delete(arc); } catch { } }
        }

        static HttpClient ToolClient(string url)
        {
            var s = CoreHost.Settings;
            // System proxy mode with no Windows proxy: try the VPN client's local port so GitHub downloads also work behind filters
            if (s.ProxyMode == ProxyMode.System)
            {
                var px = ProxyResolver.ForTool(s, url, true);
                if (px != null)
                    return new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(new Uri(px)), UseProxy = true, AllowAutoRedirect = true, ConnectTimeout = TimeSpan.FromSeconds(20) }, true) { Timeout = Timeout.InfiniteTimeSpan };
            }
            return Net.Client(s);
        }

        /// <summary>Downloads a tool with progress, resume and three attempts.</summary>
        static async Task DownloadToolAsync(string url, string dest, IProgress<double> progress, CancellationToken ct)
        {
            var client = ToolClient(url);
            var tmp = dest + ".part";
            Exception last = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    long have = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", "QDM");
                    if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(45)); // headers must arrive in time; reset below once data flows
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    if (have > 0 && resp.StatusCode != HttpStatusCode.PartialContent) have = 0;
                    resp.EnsureSuccessStatusCode();
                    long total = (resp.Content.Headers.ContentLength ?? -1) + (have > 0 ? have : 0), got = have;
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                    await using (var dst = new FileStream(tmp, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        var buf = new byte[1 << 16]; int n;
                        while (true)
                        {
                            cts.CancelAfter(TimeSpan.FromSeconds(60)); // stalled for a minute = retry
                            n = await src.ReadAsync(buf, cts.Token);
                            if (n <= 0) break;
                            await dst.WriteAsync(buf.AsMemory(0, n), ct);
                            got += n;
                            if (total > 0) progress?.Report(got * 100.0 / total);
                        }
                    }
                    if (total > 0 && got < total) throw new IOException("incomplete download");
                    File.Move(tmp, dest, true);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    Log.Warn($"Tool download attempt {attempt} failed ({Path.GetFileName(dest)}): {ex.Message}");
                    await Task.Delay(1500 * attempt, ct);
                }
            }
            throw new Exception(Loc.F("vs_ToolFailed", Path.GetFileNameWithoutExtension(dest)) + " " + (last?.InnerException?.Message ?? last?.Message));
        }

        /// <summary>Sites change often; keep our own copy of yt-dlp current (every 3 days, or right away after an "outdated" failure).</summary>
        public static async Task<bool> SelfUpdateAsync(CancellationToken ct, bool force)
        {
            if (!HasYtDlp || !string.IsNullOrEmpty(CoreHost.Settings.YtDlpPath)) return false; // user-managed copy
            if (!force && DateTime.Now - CoreHost.Settings.LastYtDlpUpdate < TimeSpan.FromDays(3)) return false;
            await ToolLock.WaitAsync(ct);
            try
            {
                if (!force && DateTime.Now - CoreHost.Settings.LastYtDlpUpdate < TimeSpan.FromDays(3)) return false;
                CoreHost.Settings.LastYtDlpUpdate = DateTime.Now;
                var a = new List<string> { "-U" };
                var px = ProxyResolver.ForTool(CoreHost.Settings, YtDlpInfo.Url ?? "https://github.com/", true);
                if (px != null) { a.Add("--proxy"); a.Add(px); }
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(90));
                var (code, o, e) = await RunCaptureAsync(a, cts.Token, null);
                Log.Info("yt-dlp update: " + (o + e).Trim().Split('\n').LastOrDefault());
                return code == 0 && (o + e).Contains("Updated yt-dlp");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Warn("yt-dlp update failed: " + ex.Message); return false; }
            finally { ToolLock.Release(); }
        }

        /// <summary>Installs whatever this address needs, telling the user what is happening through <paramref name="status"/>.</summary>
        public static async Task PrepareAsync(string url, bool needFfmpeg, Action<string> status, CancellationToken ct)
        {
            if (!HasYtDlp)
                await EnsureYtDlpAsync(new Progress<double>(p => status?.Invoke(Loc.F("vs_InstallEngine", (int)p))), ct);
            else
            {
                status?.Invoke(Loc.T("vs_UpdatingEngine"));
                await SelfUpdateAsync(ct, false);
            }
            if (VideoText.IsYouTube(url) && !HasDeno)
            {
                try { await EnsureDenoAsync(new Progress<double>(p => status?.Invoke(Loc.F("vs_InstallJs", (int)p))), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Warn("Deno install failed, YouTube may offer fewer formats: " + ex.Message); }
            }
            if (needFfmpeg && !HasFfmpeg)
            {
                try { await EnsureFfmpegAsync(new Progress<double>(p => status?.Invoke(Loc.F("vs_InstallFfmpeg", (int)p))), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Warn("FFmpeg install failed, using single-file formats: " + ex.Message); }
            }
        }

        // ------------------------------------------------------------------ arguments
        /// <summary>Options shared by analysis and download. Returns the cookie file to delete afterwards (or null).</summary>
        static string CommonArgs(List<string> a, DownloadItem item, string url)
        {
            var s = CoreHost.Settings;
            a.AddRange(new[] { "--no-colors", "--encoding", "utf-8", "--socket-timeout", "20", "--extractor-retries", "3", "--no-check-formats" });
            if (s.VideoForceIPv4) a.Add("--force-ipv4");
            var proxy = ProxyResolver.ForTool(s, url, true);
            if (proxy != null) { a.Add("--proxy"); a.Add(proxy); }
            if (HasDeno) { a.Add("--js-runtimes"); a.Add("deno:" + Deno); }
            string cookieFile = null;
            if (item != null)
            {
                if (!string.IsNullOrEmpty(item.Referer)) { a.Add("--referer"); a.Add(item.Referer); }
                if (!string.IsNullOrEmpty(item.UserAgent)) { a.Add("--user-agent"); a.Add(item.UserAgent); }
                if (!string.IsNullOrEmpty(item.Username)) { a.Add("-u"); a.Add(item.Username); a.Add("-p"); a.Add(item.Password ?? ""); }
                var txt = VideoText.NetscapeFromHeader(item.Cookies, url);
                if (txt != null)
                {
                    cookieFile = Path.Combine(Util.TempDir, "ck_" + Guid.NewGuid().ToString("N") + ".txt");
                    File.WriteAllText(cookieFile, txt);
                    a.Add("--cookies"); a.Add(cookieFile);
                }
            }
            if (cookieFile == null && !string.IsNullOrEmpty(s.VideoCookiesBrowser)) { a.Add("--cookies-from-browser"); a.Add(s.VideoCookiesBrowser); }
            if (HasFfmpeg) { a.Add("--ffmpeg-location"); a.Add(Ffmpeg); }
            return cookieFile;
        }

        static void DeleteQuietly(string f) { if (f != null) try { File.Delete(f); } catch { } }

        // ------------------------------------------------------------------ analysis
        public static async Task<VideoInfo> AnalyzeAsync(DownloadItem item, bool playlist, CancellationToken ct, Action<string> status = null)
        {
            var info = new VideoInfo();
            await PrepareAsync(item.Url, false, status, ct);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                status?.Invoke(Loc.T("Analyzing"));
                var a = new List<string> { "-J", "--no-warnings" };
                a.Add(playlist ? "--flat-playlist" : "--no-playlist");
                var ck = CommonArgs(a, item, item.Url);
                a.Add("--"); a.Add(item.Url);
                int code; string stdout, stderr;
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(120));
                    (code, stdout, stderr) = await RunCaptureAsync(a, cts.Token, item.Url);
                    if (cts.IsCancellationRequested && !ct.IsCancellationRequested) { code = -1; stderr = "ERROR: timed out"; }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { code = -1; stdout = ""; stderr = "ERROR: timed out"; }
                finally { DeleteQuietly(ck); }
                ct.ThrowIfCancellationRequested();
                if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    try { Fill(info, stdout, item.Url); return info; }
                    catch (Exception ex) { stderr = "ERROR: " + ex.Message; }
                }
                var err = VideoText.LastError(stderr);
                var prob = VideoText.Classify(err);
                Log.Warn($"Video analysis failed ({prob}): {err}");
                if (attempt == 0 && prob == VideoText.Problem.Outdated)
                {
                    status?.Invoke(Loc.T("vs_UpdatingEngine"));
                    if (await SelfUpdateAsync(ct, true)) continue;
                }
                info.Problem = prob;
                info.Error = Explain(prob, err, item);
                return info;
            }
            return info;
        }

        static void Fill(VideoInfo info, string json, string url)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            info.Title = Str(r, "title"); info.Thumbnail = Str(r, "thumbnail"); info.Extractor = Str(r, "extractor_key");
            info.WebpageUrl = Str(r, "webpage_url") ?? url;
            if (r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number) info.Duration = d.GetDouble();
            if (Str(r, "_type") == "playlist")
            {
                info.IsPlaylist = true;
                info.Entries = r.TryGetProperty("entries", out var en) && en.ValueKind == JsonValueKind.Array ? en.GetArrayLength() : 0;
            }
            info.Formats.Add(new VideoFormat { Id = "bv*+ba/b", Label = Loc.T("BestQuality") });
            if (r.TryGetProperty("formats", out var fmts) && fmts.ValueKind == JsonValueKind.Array)
            {
                var list = fmts.EnumerateArray().ToList();
                long size(JsonElement f) => f.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number ? fs.GetInt64()
                    : f.TryGetProperty("filesize_approx", out var fa) && fa.ValueKind == JsonValueKind.Number ? fa.GetInt64() : 0;
                int height(JsonElement f) => f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 0;
                bool isVideo(JsonElement f) => Str(f, "vcodec") is string vc && vc != "none";
                long bestAudio = list.Where(f => !isVideo(f) && Str(f, "acodec") is string ac && ac != "none").Select(size).DefaultIfEmpty(0).Max();
                foreach (var h in list.Where(isVideo).Select(height).Where(h => h > 0).Distinct().OrderByDescending(x => x))
                {
                    var vs = list.Where(f => isVideo(f) && height(f) == h).Select(size).DefaultIfEmpty(0).Max();
                    var total = vs > 0 ? vs + bestAudio : 0;
                    var label = h >= 4320 ? $"8K ({h}p)" : h >= 2160 ? $"4K ({h}p)" : h >= 1440 ? $"2K ({h}p)" : $"{h}p";
                    info.Formats.Add(new VideoFormat { Id = $"bv*[height<={h}]+ba/b[height<={h}]", Label = label + (total > 0 ? "  ~" + Util.FormatSize(total) : ""), Size = total });
                }
            }
            info.Formats.Add(new VideoFormat { Id = "audio-mp3", Label = Loc.T("AudioOnly") });
            info.Formats.Add(new VideoFormat { Id = "audio-m4a", Label = Loc.T("AudioOriginal") });
        }

        /// <summary>Plain-language reason, with what to do about it.</summary>
        public static string Explain(VideoText.Problem p, string raw, DownloadItem item)
        {
            bool vpn = ProxyResolver.ForTool(CoreHost.Settings, item?.Url ?? "https://www.youtube.com", true) != null;
            // through a proxy, "connection refused" means the VPN app's port is closed, not the site
            if (vpn && p == VideoText.Problem.Network && (raw ?? "").Contains("refused", StringComparison.OrdinalIgnoreCase)) p = VideoText.Problem.Proxy;
            return p switch
            {
                VideoText.Problem.LoginOrBot => string.IsNullOrEmpty(item?.Cookies) && string.IsNullOrEmpty(CoreHost.Settings.VideoCookiesBrowser)
                    ? Loc.T(vpn ? "ve_BotVpn" : "ve_Login") : Loc.T("ve_LoginCookies"),
                VideoText.Problem.Private => Loc.T("ve_Private"),
                VideoText.Problem.Geo => Loc.T("ve_Geo"),
                VideoText.Problem.Drm => Loc.T("ve_Drm"),
                VideoText.Problem.Unsupported => Loc.T("ve_Unsupported"),
                VideoText.Problem.RateLimit => Loc.T("ve_RateLimit"),
                VideoText.Problem.Proxy => Loc.T("ve_Proxy"),
                VideoText.Problem.Network => Loc.T(vpn ? "ve_NetworkVpn" : "ve_Network"),
                VideoText.Problem.Unavailable => Loc.T("ve_Unavailable"),
                VideoText.Problem.Live => Loc.T("ve_Live"),
                VideoText.Problem.Outdated => Loc.T("ve_Outdated"),
                VideoText.Problem.Ffmpeg => Loc.T("ve_Ffmpeg"),
                _ => string.IsNullOrWhiteSpace(raw) ? Loc.T("ve_Unknown") : raw
            };
        }

        static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        static ProcessStartInfo Psi(List<string> args, string url)
        {
            var psi = new ProcessStartInfo(YtDlp)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Util.ToolsDir
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            // FFmpeg and Deno read these when yt-dlp hands work to them (HLS streams, npm)
            var px = url == null ? null : ProxyResolver.ForTool(CoreHost.Settings, url, true);
            if (px != null && px.StartsWith("http")) { psi.Environment["HTTP_PROXY"] = px; psi.Environment["HTTPS_PROXY"] = px; }
            return psi;
        }

        static async Task<(int, string, string)> RunCaptureAsync(List<string> args, CancellationToken ct, string url)
        {
            using var p = Process.Start(Psi(args, url));
            try { p.StandardInput.Close(); } catch { }
            using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            return (p.ExitCode, await o, await e);
        }

        // ------------------------------------------------------------------ download
        public async Task RunAsync(DownloadItem item, CancellationToken ct)
        {
            item.Status = DownloadStatus.Connecting;
            var fmt = string.IsNullOrEmpty(item.VideoFormat) ? "bv*+ba/b" : item.VideoFormat;
            bool audio = fmt.StartsWith("audio-");
            try
            {
                await PrepareAsync(item.Url, fmt != "audio-m4a", s => item.Detail = s, ct);
                Directory.CreateDirectory(item.SaveFolder);
                for (int attempt = 0; ; attempt++)
                {
                    item.Detail = Loc.T("vs_Reading");
                    var (code, err) = await RunOnceAsync(item, fmt, ct);
                    if (code == 0) return;
                    var msg = VideoText.LastError(err);
                    var prob = VideoText.Classify(msg);
                    Log.Warn($"Video download failed ({prob}): {msg}");
                    if (attempt == 0 && prob == VideoText.Problem.Outdated)
                    {
                        item.Detail = Loc.T("vs_UpdatingEngine");
                        if (await SelfUpdateAsync(ct, true)) continue;
                    }
                    if (attempt < 2 && prob == VideoText.Problem.Network) { item.Status = DownloadStatus.Retrying; await Task.Delay(3000 * (attempt + 1), ct); item.Status = DownloadStatus.Connecting; continue; }
                    throw new VideoException(Explain(prob, msg, item));
                }
            }
            finally { item.Detail = null; item.ActiveConnections = 0; }
        }

        async Task<(int code, string err)> RunOnceAsync(DownloadItem item, string fmt, CancellationToken ct)
        {
            var a = new List<string> { "--newline", "--continue", "--no-mtime", "--windows-filenames",
                "--print", "after_move:QDMF %(filepath)s", "--no-quiet", "--progress",
                "--progress-template", "download:QDMP %(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(info.title)s",
                "-N", Math.Clamp(item.EffectiveConnections, 1, 16).ToString(CultureInfo.InvariantCulture),
                "-P", item.SaveFolder, "-P", "temp:" + Util.TempDir };
            bool playlist = item.Description?.Contains("[playlist]") == true;
            a.Add(playlist ? "--yes-playlist" : "--no-playlist");
            if (fmt == "audio-mp3")
                a.AddRange(HasFfmpeg ? new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" } : new[] { "-f", "ba[ext=m4a]/ba/b" });
            else if (fmt == "audio-m4a")
                a.AddRange(new[] { "-f", "ba[ext=m4a]/ba/b" });
            else if (HasFfmpeg)
                a.AddRange(new[] { "-f", fmt, "-S", "res,ext:mp4:m4a", "--merge-output-format", "mp4" });
            else
            {
                // without FFmpeg only single-file (already merged) streams can be saved
                var m = System.Text.RegularExpressions.Regex.Match(fmt, @"height<=(\d+)");
                a.AddRange(new[] { "-f", m.Success ? $"b[height<={m.Groups[1].Value}]/b" : "b" });
            }
            if (item.Description?.Contains("[subs]") == true && HasFfmpeg) a.AddRange(new[] { "--write-subs", "--sub-langs", "fa,en.*,-live_chat", "--embed-subs" });
            a.AddRange(new[] { "-o", playlist ? "%(playlist_title|Playlist).120B/%(playlist_index)03d - %(title).150B.%(ext)s" : "%(title).180B [%(id)s].%(ext)s" });
            long lim = item.SpeedLimit > 0 ? item.SpeedLimit : (CoreHost.Settings.SpeedLimitEnabled ? CoreHost.Settings.GlobalSpeedLimit * 1024 : 0);
            if (lim > 0) a.AddRange(new[] { "-r", lim.ToString(CultureInfo.InvariantCulture) });
            var r = Math.Clamp(CoreHost.Settings.RetryCount, 3, 50).ToString();
            a.AddRange(new[] { "--retries", r, "--fragment-retries", r, "--retry-sleep", "linear=1::2" });
            var ck = CommonArgs(a, item, item.Url);
            a.Add("--"); a.Add(item.Url);

            using var p = new Process { StartInfo = Psi(a, item.Url) };
            var err = new StringBuilder();
            string finalPath = null;
            long lastBytes = 0, doneBefore = 0, lastTotal = 0;
            p.OutputDataReceived += (_, e) =>
            {
                var l = e.Data; if (l == null) return;
                if (l.StartsWith("QDMP "))
                {
                    var (dl, tot, _, title) = VideoText.ParseProgress(l);
                    if (dl < lastBytes) { doneBefore += Math.Max(lastBytes, lastTotal); lastBytes = 0; } // next stream (video → audio) or next playlist entry
                    var delta = dl - lastBytes; lastBytes = dl; if (tot > 0) lastTotal = tot;
                    if (delta > 0) HttpDownloader.Account(item, (int)Math.Min(int.MaxValue, delta));
                    if (tot > 0 && doneBefore + tot != item.TotalSize) item.TotalSize = doneBefore + tot;
                    if (item.TotalSize > 0 && item.Downloaded > item.TotalSize) item.Downloaded = doneBefore + dl;
                    if (item.Status != DownloadStatus.Downloading) { item.Status = DownloadStatus.Downloading; item.Detail = null; }
                    item.ActiveConnections = item.EffectiveConnections;
                    if (title != null && item.Description?.Contains("[named]") != true && !playlist)
                    { item.FileName = Util.SanitizeFileName(title) + Path.GetExtension(item.FileName ?? ".mp4"); item.Description = (item.Description ?? "") + "[named]"; }
                }
                else if (l.StartsWith("QDMF ")) finalPath = l.Substring(5).Trim();
                else
                {
                    var st = VideoText.Stage(l);
                    if (st == "vs_Merging" || st == "vs_Converting") { item.Status = DownloadStatus.Merging; item.Detail = Loc.T(st); }
                    else if (st != null && item.Status == DownloadStatus.Connecting) item.Detail = Loc.T(st);
                    if (l.Contains("has already been downloaded")) item.Downloaded = Math.Max(item.Downloaded, item.TotalSize);
                }
            };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (err) err.AppendLine(e.Data);
                var st = VideoText.Stage(e.Data);
                if (st != null && item.Status == DownloadStatus.Connecting) item.Detail = Loc.T(st);
            };
            try
            {
                p.Start(); try { p.StandardInput.Close(); } catch { }
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                using (ct.Register(() => { try { p.Kill(true); } catch { } }))
                    await p.WaitForExitAsync(CancellationToken.None);
            }
            finally { DeleteQuietly(ck); }
            item.ActiveConnections = 0;
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode != 0) return (p.ExitCode, err.ToString());
            if (!string.IsNullOrEmpty(finalPath) && File.Exists(finalPath))
            {
                item.SaveFolder = Path.GetDirectoryName(finalPath);
                item.FileName = Path.GetFileName(finalPath);
                item.TotalSize = new FileInfo(finalPath).Length;
                item.Downloaded = item.TotalSize;
            }
            else if (playlist && !string.IsNullOrEmpty(finalPath)) { item.Downloaded = Math.Max(item.Downloaded, item.TotalSize); }
            return (0, null);
        }
    }

    /// <summary>A video failure already worded for the user (not retried by the network retry loop).</summary>
    public class VideoException : Exception { public VideoException(string m) : base(m) { } }
}
