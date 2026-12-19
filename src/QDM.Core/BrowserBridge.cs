using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    public class BrowserRequest
    {
        public string url { get; set; }
        public string filename { get; set; }
        public string referer { get; set; }
        public string cookies { get; set; }
        public string userAgent { get; set; }
        public long fileSize { get; set; }
        public string mime { get; set; }
        public string pageUrl { get; set; }
        public string title { get; set; }
        public bool video { get; set; }
        public List<LinkEntry> links { get; set; }
        public bool queue { get; set; }
    }

    public class LinkEntry { public string url { get; set; } public string text { get; set; } }

    /// <summary>
    /// Local bridge used by the QDM browser extension (Chrome, Edge, Firefox).
    /// Listens only on 127.0.0.1 and only accepts requests coming from browser extensions.
    /// </summary>
    public class BrowserBridge
    {
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        public int Port { get; private set; }
        public bool Running => _listener != null;

        public event Action<BrowserRequest> DownloadRequested;
        public event Action<BrowserRequest> VideoRequested;
        public event Action<BrowserRequest> LinksRequested;
        public event Action<BrowserRequest> QueueRequested;
        public event Action<BrowserRequest> TorrentRequested;

        /// <summary>Listens on the first free port of 9614-9623; the extension probes the same range.</summary>
        public const int FirstPort = 9614, PortRange = 10;
        public void Start(int port = FirstPort)
        {
            Stop();
            for (int p = FirstPort; p < FirstPort + PortRange; p++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, p);
                    l.Start();
                    _listener = l; Port = p;
                    _cts = new CancellationTokenSource();
                    _ = AcceptLoop(_cts.Token);
                    return;
                }
                catch { /* port busy, try next */ }
            }
            _listener = null;
        }

        public void Stop()
        {
            try { _cts?.Cancel(); _listener?.Stop(); } catch { }
            _listener = null;
        }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(ct); }
                catch { break; }
                _ = Task.Run(() => Handle(c));
            }
        }

        private async Task Handle(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 10000;
                    var ns = c.GetStream();
                    var headerBytes = new List<byte>();
                    var one = new byte[1];
                    while (headerBytes.Count < 65536)
                    {
                        int n = await ns.ReadAsync(one, 0, 1);
                        if (n <= 0) return;
                        headerBytes.Add(one[0]);
                        int k = headerBytes.Count;
                        if (k >= 4 && headerBytes[k - 4] == '\r' && headerBytes[k - 3] == '\n' && headerBytes[k - 2] == '\r' && headerBytes[k - 1] == '\n') break;
                    }
                    var head = Encoding.ASCII.GetString(headerBytes.ToArray());
                    var lines = head.Split("\r\n");
                    var first = lines[0].Split(' ');
                    if (first.Length < 2) return;
                    string method = first[0], path = first[1];
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var l in lines.Skip(1)) { var i = l.IndexOf(':'); if (i > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim(); }
                    headers.TryGetValue("Origin", out var origin);
                    bool allowed = string.IsNullOrEmpty(origin) || origin.StartsWith("chrome-extension://") || origin.StartsWith("moz-extension://") || origin.StartsWith("extension://") || origin == "null";
                    string body = "";
                    if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var len) && len > 0 && len < 20_000_000)
                    {
                        var buf = new byte[len]; int read = 0;
                        while (read < len) { int n = await ns.ReadAsync(buf, read, len - read); if (n <= 0) break; read += n; }
                        body = Encoding.UTF8.GetString(buf, 0, read);
                    }
                    if (!allowed) { await Respond(ns, 403, "{\"ok\":false}", origin); return; }
                    if (method == "OPTIONS") { await Respond(ns, 204, "", origin); return; }

                    // Pairing: every request except /ping and /pair must carry a token this QDM issued.
                    // The token is handed out once, after the user approves the browser in a dialog.
                    headers.TryGetValue("X-QDM-Token", out var token);
                    bool paired = IsPaired(token);
                    var route = path.Split('?')[0];
                    if (!paired && route != "/ping" && route != "/pair") { await Respond(ns, 401, "{\"ok\":false,\"paired\":false}", origin); return; }

                    string resp = "{\"ok\":true}";
                    switch (route)
                    {
                        case "/pair":
                            if (paired) { resp = JsonSerializer.Serialize(new { ok = true, token }); break; }
                            if (Interlocked.Exchange(ref _pairing, 1) == 1) { await Respond(ns, 429, "{\"ok\":false}", origin); return; }
                            try
                            {
                                var browser = BrowserName(headers.TryGetValue("User-Agent", out var ua) ? ua : "", origin);
                                bool ok = await Application_Ask(Loc.F("PairAsk", browser));
                                if (!ok) { await Respond(ns, 403, "{\"ok\":false}", origin); return; }
                                var nt = NewToken();
                                lock (PairLock) { CoreHost.Settings.PairedBrowsers.Add(new PairedBrowser { Name = browser, TokenHash = Hash(nt), Added = DateTime.Now }); }
                                DownloadManager.Instance?.Save();
                                resp = JsonSerializer.Serialize(new { ok = true, token = nt });
                            }
                            finally { Interlocked.Exchange(ref _pairing, 0); }
                            break;
                        case "/ping":
                            if (!paired) { resp = JsonSerializer.Serialize(new { ok = true, app = "QDM", paired = false, lang = Loc.Lang }); break; }
                            var s = CoreHost.Settings;
                            resp = JsonSerializer.Serialize(new
                            {
                                ok = true,
                                app = "QDM",
                                paired = true,
                                version = Updater.Current.ToString(3),
                                enabled = s.BrowserIntegration,
                                extensions = s.CaptureExtensions,
                                exceptions = s.SiteExceptions,
                                minSizeKB = s.MinCaptureSizeKB,
                                videoButton = s.ShowVideoButton,
                                floatingPanel = s.ShowVideoButton,
                                videoSites = VideoText.VideoHosts,
                                queues = DownloadManager.Instance?.Queues.Select(q => new { id = q.Id, name = q.Name }).ToArray(),
                                lang = Loc.Lang
                            });
                            break;
                        case "/download":
                            var r = JsonSerializer.Deserialize<BrowserRequest>(body);
                            if (r != null && !string.IsNullOrEmpty(r.url)) DownloadManager.Ui(() => DownloadRequested?.Invoke(r));
                            break;
                        case "/video":
                            var v = JsonSerializer.Deserialize<BrowserRequest>(body);
                            if (v != null) DownloadManager.Ui(() => VideoRequested?.Invoke(v));
                            break;
                        case "/links":
                            var lr = JsonSerializer.Deserialize<BrowserRequest>(body);
                            if (lr?.links != null) DownloadManager.Ui(() => LinksRequested?.Invoke(lr));
                            break;
                        case "/queue":
                            var qr = JsonSerializer.Deserialize<BrowserRequest>(body);
                            if (qr != null && (qr.links?.Count > 0 || !string.IsNullOrEmpty(qr.url))) DownloadManager.Ui(() => QueueRequested?.Invoke(qr));
                            break;
                        case "/torrent":
                            var tr = JsonSerializer.Deserialize<BrowserRequest>(body);
                            if (tr != null && !string.IsNullOrEmpty(tr.url)) DownloadManager.Ui(() => TorrentRequested?.Invoke(tr));
                            break;
                        default:
                            await Respond(ns, 404, "{\"ok\":false}", origin); return;
                    }
                    await Respond(ns, 200, resp, origin);
                }
                catch { }
            }
        }

        static int _pairing;
        static readonly object PairLock = new();

        static string NewToken() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        static string Hash(string t) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(t ?? ""))).ToLowerInvariant();

        static bool IsPaired(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length < 32) return false;
            var h = Encoding.ASCII.GetBytes(Hash(token));
            lock (PairLock)
                return CoreHost.Settings.PairedBrowsers.Any(b => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(b.TokenHash ?? ""), h));
        }

        static string BrowserName(string ua, string origin)
        {
            string n = ua.Contains("Edg/") ? "Microsoft Edge" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("OPR/") ? "Opera" : ua.Contains("Chrome/") ? "Chrome" : "Browser";
            return n;
        }

        static Task<bool> Application_Ask(string msg)
        {
            var tcs = new TaskCompletionSource<bool>();
            DownloadManager.Ui(async () =>
            {
                try { CoreHost.ShowMain(); tcs.TrySetResult(await CoreHost.ConfirmAsync(msg, Loc.T("PairTitle"))); }
                catch { tcs.TrySetResult(false); }
            });
            return tcs.Task;
        }

        private static async Task Respond(Stream ns, int code, string body, string origin)
        {
            var b = Encoding.UTF8.GetBytes(body);
            var status = code switch { 200 => "OK", 204 => "No Content", 401 => "Unauthorized", 403 => "Forbidden", 429 => "Too Many Requests", _ => "Not Found" };
            var h = $"HTTP/1.1 {code} {status}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {b.Length}\r\n" +
                    $"Access-Control-Allow-Origin: {(string.IsNullOrEmpty(origin) ? "*" : origin)}\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                    "Access-Control-Allow-Headers: Content-Type, X-QDM, X-QDM-Token\r\nAccess-Control-Allow-Private-Network: true\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(h);
            await ns.WriteAsync(hb, 0, hb.Length);
            if (b.Length > 0) await ns.WriteAsync(b, 0, b.Length);
            await ns.FlushAsync();
        }
    }
}
