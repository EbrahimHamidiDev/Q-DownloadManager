using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    public class GrabbedFile : ObservableObject
    {
        private bool _sel = true;
        public bool Selected { get => _sel; set => Set(ref _sel, value); }
        public string Url { get; set; }
        public string Name { get; set; }
        public string Ext { get; set; }
        public string Page { get; set; }
        public string Text { get; set; }
        private long _size = -1;
        public long Size { get => _size; set { if (Set(ref _size, value)) Raise(nameof(SizeText)); } }
        public string SizeText => Size > 0 ? Util.FormatSize(Size) : "";
    }

    /// <summary>Site spider: crawls pages (with depth / page limits) and collects downloadable files by extension.</summary>
    public class Grabber
    {
        public static readonly Dictionary<string, string> Presets = new()
        {
            ["pr_all"] = "zip rar 7z exe msi iso mp4 mkv avi mov webm mp3 flac wav m4a pdf doc docx xls xlsx ppt pptx epub jpg jpeg png gif webp svg apk dmg tar gz",
            ["pr_img"] = "jpg jpeg png gif webp bmp svg avif tif tiff ico",
            ["pr_vid"] = "mp4 mkv avi mov webm wmv flv m4v mp3 flac wav m4a aac ogg opus",
            ["pr_doc"] = "pdf doc docx xls xlsx ppt pptx txt rtf epub odt csv",
            ["pr_arc"] = "zip rar 7z tar gz bz2 xz iso exe msi apk dmg deb rpm",
            ["pr_site"] = "*",
        };

        static readonly Regex LinkRx = new(@"(?:href|src|data-src|data-original|content|poster)\s*=\s*[""']([^""'#>]+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex SrcSetRx = new(@"srcset\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex CssUrlRx = new(@"url\(\s*['""]?([^'""\)]+)['""]?\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly HashSet<string> PageExt = new(StringComparer.OrdinalIgnoreCase) { "", "html", "htm", "php", "asp", "aspx", "jsp", "shtml", "xhtml", "cgi" };

        public event Action<GrabbedFile> FileFound;
        public event Action<string, int, int> Progress;
        public int PagesVisited, FilesFound;

        public async Task RunAsync(string startUrl, int depth, int maxPages, bool sameSite, string extensions, CancellationToken ct)
        {
            var client = Net.Client(CoreHost.Settings);
            var start = new Uri(startUrl);
            bool all = extensions.Trim() == "*";
            var exts = new HashSet<string>(extensions.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(e => e.TrimStart('.').ToLowerInvariant()));
            var visited = new ConcurrentDictionary<string, bool>();
            var files = new ConcurrentDictionary<string, bool>();
            var frontier = new List<(Uri u, int d)> { (start, 0) };
            using var sem = new SemaphoreSlim(6);
            PagesVisited = 0; FilesFound = 0;

            while (frontier.Count > 0 && !ct.IsCancellationRequested && PagesVisited < maxPages)
            {
                var next = new ConcurrentBag<(Uri, int)>();
                var tasks = frontier.Where(f => visited.TryAdd(f.u.GetLeftPart(UriPartial.Query), true)).Take(Math.Max(0, maxPages - PagesVisited)).Select(async f =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        Interlocked.Increment(ref PagesVisited);
                        Progress?.Invoke(f.u.ToString(), PagesVisited, FilesFound);
                        using var req = new HttpRequestMessage(HttpMethod.Get, f.u);
                        req.Headers.TryAddWithoutValidation("User-Agent", CoreHost.Settings.EffUserAgent);
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(30));
                        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                        var ctype = resp.Content.Headers.ContentType?.MediaType ?? "";
                        if (!ctype.Contains("html") && !ctype.Contains("xml") && !ctype.Contains("text")) return;
                        if ((resp.Content.Headers.ContentLength ?? 0) > 8_000_000) return;
                        var html = await resp.Content.ReadAsStringAsync(cts.Token);
                        var baseUri = resp.RequestMessage?.RequestUri ?? f.u;
                        var m = Regex.Match(html, @"<base\s+href\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase);
                        if (m.Success && Uri.TryCreate(baseUri, m.Groups[1].Value, out var bu)) baseUri = bu;

                        var raw = new List<string>();
                        foreach (Match x in LinkRx.Matches(html)) raw.Add(x.Groups[1].Value);
                        foreach (Match x in SrcSetRx.Matches(html)) raw.AddRange(x.Groups[1].Value.Split(',').Select(p => p.Trim().Split(' ')[0]));
                        foreach (Match x in CssUrlRx.Matches(html)) raw.Add(x.Groups[1].Value);
                        raw.AddRange(Util.ExtractUrls(html));

                        foreach (var r in raw.Distinct())
                        {
                            var val = WebUtility.HtmlDecode(r.Trim());
                            if (val.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || val.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || val.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!Uri.TryCreate(baseUri, val, out var u) || (u.Scheme != "http" && u.Scheme != "https" && u.Scheme != "ftp")) continue;
                            var ext = System.IO.Path.GetExtension(u.AbsolutePath).TrimStart('.').ToLowerInvariant();
                            bool isPage = PageExt.Contains(ext) || u.AbsolutePath.EndsWith("/");
                            if (isPage && !all)
                            {
                                if (f.d < depth && (!sameSite || SameSite(u, start))) next.Add((u, f.d + 1));
                                continue;
                            }
                            if (all || exts.Contains(ext))
                            {
                                if (sameSite && all && !SameSite(u, start)) continue;
                                if (files.TryAdd(u.AbsoluteUri, true))
                                {
                                    Interlocked.Increment(ref FilesFound);
                                    FileFound?.Invoke(new GrabbedFile { Url = u.AbsoluteUri, Name = Util.FileNameFromUrl(u.AbsoluteUri), Ext = string.IsNullOrEmpty(ext) ? "html" : ext, Page = f.u.ToString() });
                                }
                                if (all && isPage && f.d < depth && SameSite(u, start)) next.Add((u, f.d + 1));
                            }
                        }
                    }
                    catch { }
                    finally { sem.Release(); }
                }).ToList();
                try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { break; }
                frontier = next.Distinct().ToList();
            }
            Progress?.Invoke(null, PagesVisited, FilesFound);
        }

        static bool SameSite(Uri a, Uri b)
        {
            string root(string h) { var p = h.Split('.'); return p.Length >= 2 ? p[^2] + "." + p[^1] : h; }
            return string.Equals(root(a.Host), root(b.Host), StringComparison.OrdinalIgnoreCase);
        }

        public static async Task FillSizesAsync(IEnumerable<GrabbedFile> files, CancellationToken ct)
        {
            var client = Net.Client(CoreHost.Settings);
            using var sem = new SemaphoreSlim(8);
            await Task.WhenAll(files.Select(async f =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Head, f.Url);
                    req.Headers.TryAddWithoutValidation("User-Agent", CoreHost.Settings.EffUserAgent);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(10000);
                    using var r = await client.SendAsync(req, cts.Token);
                    var len = r.Content.Headers.ContentLength ?? -1;
                    DownloadManager.Ui(() => f.Size = len);
                }
                catch { }
                finally { sem.Release(); }
            }));
        }

        /// <summary>Expands a batch pattern such as http://site/img[001-120].jpg or http://site/file*.zip (with from/to).</summary>
        public static List<string> ExpandPattern(string pattern, int from, int to, int width, bool letters)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(pattern)) return list;
            var m = Regex.Match(pattern, @"\[(\w+)-(\w+)\]");
            if (m.Success)
            {
                var a = m.Groups[1].Value; var b = m.Groups[2].Value;
                if (int.TryParse(a, out var ia) && int.TryParse(b, out var ib))
                {
                    int w = a.Length > 1 && a.StartsWith("0") ? a.Length : 0;
                    for (int i = ia; ia <= ib ? i <= ib : i >= ib; i += ia <= ib ? 1 : -1)
                        list.Add(pattern.Substring(0, m.Index) + i.ToString().PadLeft(w, '0') + pattern.Substring(m.Index + m.Length));
                }
                else if (a.Length == 1 && b.Length == 1)
                    for (char c = a[0]; c <= b[0]; c++) list.Add(pattern.Substring(0, m.Index) + c + pattern.Substring(m.Index + m.Length));
                return list;
            }
            if (!pattern.Contains('*')) { list.Add(pattern); return list; }
            if (letters)
            {
                for (char c = (char)('a' + Math.Clamp(from, 0, 25)); c <= (char)('a' + Math.Clamp(to, 0, 25)); c++) list.Add(pattern.Replace("*", c.ToString()));
                return list;
            }
            for (int i = from; from <= to ? i <= to : i >= to; i += from <= to ? 1 : -1)
                list.Add(pattern.Replace("*", i.ToString().PadLeft(Math.Max(0, width), '0')));
            return list;
        }
    }
}
