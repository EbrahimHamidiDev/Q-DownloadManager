using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    public class ProbeResult
    {
        public long Size = -1;
        public bool Resumable;
        public string FileName;
        public string ContentType;
        public string FinalUrl;
        public int StatusCode;
        public string Error;
    }

    public static class Net
    {
        private static HttpClient _shared;
        private static string _sharedKey;
        private static readonly object L = new();

        static string Key(AppSettings s) => $"{s.ProxyMode}|{s.ProxyHost}|{s.ProxyPort}|{s.ProxyUser}|{s.ProxyPassword}|{s.TimeoutSeconds}";

        public static IWebProxy BuildProxy(AppSettings s)
        {
            switch (s.ProxyMode)
            {
                case ProxyMode.None: return null;
                case ProxyMode.Http:
                case ProxyMode.Socks5:
                    if (string.IsNullOrWhiteSpace(s.ProxyHost)) return null;
                    var scheme = s.ProxyMode == ProxyMode.Socks5 ? "socks5" : "http";
                    var p = new WebProxy(new Uri($"{scheme}://{s.ProxyHost.Trim()}:{s.ProxyPort}"));
                    if (!string.IsNullOrEmpty(s.ProxyUser)) p.Credentials = new NetworkCredential(s.ProxyUser, s.ProxyPassword);
                    return p;
                default: return WebRequest.GetSystemWebProxy();
            }
        }

        public static string ProxyForTools(AppSettings s)
        {
            if (s.ProxyMode is not (ProxyMode.Http or ProxyMode.Socks5) || string.IsNullOrWhiteSpace(s.ProxyHost)) return null;
            var auth = string.IsNullOrEmpty(s.ProxyUser) ? "" : $"{Uri.EscapeDataString(s.ProxyUser)}:{Uri.EscapeDataString(s.ProxyPassword ?? "")}@";
            return $"{(s.ProxyMode == ProxyMode.Socks5 ? "socks5" : "http")}://{auth}{s.ProxyHost.Trim()}:{s.ProxyPort}";
        }

        public static HttpMessageHandler BuildHandler(AppSettings s, ICredentials creds = null)
        {
            var h = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 20,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                MaxConnectionsPerServer = 256,
                ConnectTimeout = TimeSpan.FromSeconds(Math.Max(5, s.EffTimeout)),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                UseProxy = s.ProxyMode != ProxyMode.None,
                Proxy = BuildProxy(s),
            };
            h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true; // download managers accept self-signed mirrors
            if (creds != null) { h.Credentials = creds; h.PreAuthenticate = true; }
            return h;
        }

        public static HttpClient Client(AppSettings s, ICredentials creds = null)
        {
            if (creds != null)
                return new HttpClient(BuildHandler(s, creds), true) { Timeout = Timeout.InfiniteTimeSpan };
            lock (L)
            {
                var k = Key(s);
                if (_shared == null || _sharedKey != k)
                {
                    _shared = new HttpClient(BuildHandler(s), true) { Timeout = Timeout.InfiniteTimeSpan };
                    _sharedKey = k;
                }
                return _shared;
            }
        }

        public static NetworkCredential CredentialsFor(DownloadItem item, AppSettings s)
        {
            if (!string.IsNullOrEmpty(item.Username)) return new NetworkCredential(item.Username, item.Password ?? "");
            try
            {
                var u = new Uri(item.Url);
                if (!string.IsNullOrEmpty(u.UserInfo))
                {
                    var parts = u.UserInfo.Split(':');
                    return new NetworkCredential(Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
                }
                var login = s.SiteLogins.FirstOrDefault(l => Util.WildcardMatch(u.Host, l.Pattern) || string.Equals(u.Host, l.Pattern, StringComparison.OrdinalIgnoreCase));
                if (login != null) return new NetworkCredential(login.Username, login.Password ?? "");
            }
            catch { }
            return null;
        }

        public static HttpRequestMessage Request(DownloadItem item, AppSettings s, long from = -1, long to = -1, HttpMethod method = null)
        {
            var req = new HttpRequestMessage(method ?? HttpMethod.Get, item.Url);
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrEmpty(item.UserAgent) ? s.EffUserAgent : item.UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (!string.IsNullOrEmpty(item.Referer)) req.Headers.TryAddWithoutValidation("Referer", item.Referer);
            if (!string.IsNullOrEmpty(item.Cookies)) req.Headers.TryAddWithoutValidation("Cookie", item.Cookies);
            if (item.ExtraHeaders != null)
                foreach (var kv in item.ExtraHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            var cred = CredentialsFor(item, s);
            if (cred != null && !string.IsNullOrEmpty(cred.UserName))
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(cred.UserName + ":" + cred.Password)));
            if (from >= 0) req.Headers.Range = new RangeHeaderValue(from, to >= 0 ? to : null);
            return req;
        }

        public static async Task<ProbeResult> ProbeAsync(DownloadItem item, AppSettings s, CancellationToken ct)
        {
            var r = new ProbeResult();
            if (item.Url.StartsWith("ftp", StringComparison.OrdinalIgnoreCase)) return await FtpDownloader.ProbeAsync(item, s, ct);
            var cred = CredentialsFor(item, s);
            var client = Client(s, cred);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, s.EffTimeout)));
                using var req = Request(item, s, 0, -1);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                r.StatusCode = (int)resp.StatusCode;
                r.FinalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? item.Url;
                if (!resp.IsSuccessStatusCode)
                {
                    r.Error = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                    return r;
                }
                r.ContentType = resp.Content.Headers.ContentType?.MediaType;
                if (resp.StatusCode == HttpStatusCode.PartialContent)
                {
                    r.Resumable = true;
                    r.Size = resp.Content.Headers.ContentRange?.Length ?? -1;
                }
                else
                {
                    r.Size = resp.Content.Headers.ContentLength ?? -1;
                    r.Resumable = resp.Headers.AcceptRanges.Contains("bytes");
                }
                var cd = resp.Content.Headers.ContentDisposition;
                r.FileName = cd?.FileNameStar ?? cd?.FileName;
                if (!string.IsNullOrEmpty(r.FileName)) r.FileName = Util.SanitizeFileName(r.FileName.Trim('"'));
                if (string.IsNullOrEmpty(r.FileName) && resp.Content.Headers.TryGetValues("Content-Disposition", out var raw))
                    r.FileName = Util.FileNameFromContentDisposition(raw.FirstOrDefault());
                if (string.IsNullOrEmpty(r.FileName)) r.FileName = Util.FileNameFromUrl(r.FinalUrl);
                if (string.IsNullOrEmpty(System.IO.Path.GetExtension(r.FileName)))
                {
                    var ext = Util.MimeToExtension(r.ContentType);
                    if (ext != null) r.FileName += ext;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                r.Error = ex.InnerException?.Message ?? ex.Message;
            }
            finally { if (cred != null) client.Dispose(); }
            return r;
        }

        /// <summary>What Windows would use for a normal web request (manual proxy, WPAD or PAC script).</summary>
        public static string DescribeSystemProxy()
        {
            try
            {
                var probe = new Uri("http://www.gstatic.com/generate_204");
                var p = WebRequest.GetSystemWebProxy();
                var u = p.GetProxy(probe);
                if (u == null || u == probe || p.IsBypassed(probe)) return Loc.T("ProxyDirect");
                return Loc.F("ProxyDetected", u.Authority);
            }
            catch { return Loc.T("ProxyDirect"); }
        }

        public static string DescribeProxyError(Exception ex, AppSettings s)
        {
            var where = $"{s.ProxyHost}:{s.ProxyPort}";
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is System.Net.Sockets.SocketException se)
                    return se.SocketErrorCode switch
                    {
                        System.Net.Sockets.SocketError.ConnectionRefused => Loc.F("px_Refused", where),
                        System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData => Loc.F("px_NoHostFound", s.ProxyHost),
                        System.Net.Sockets.SocketError.TimedOut => Loc.F("px_Timeout", where),
                        _ => Loc.F("px_Refused", where)
                    };
                if (e is TaskCanceledException or TimeoutException) return Loc.F("px_Timeout", where);
                if (e.Message.Contains("407")) return Loc.T("px_Auth");
                if (e is NotSupportedException) return Loc.T("px_NotSupported");
            }
            return ex.InnerException?.Message ?? ex.Message;
        }

        public static bool IsNetworkError(Exception ex)
        {
            if (DiskSpace.IsDiskFull(ex)) return false;
            for (var e = ex; e != null; e = e.InnerException)
                if (e is HttpRequestException or System.Net.Sockets.SocketException or System.IO.IOException or TimeoutException or WebException) return true;
            return false;
        }

        public static async Task WaitForNetworkAsync(CancellationToken ct)
        {
            while (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                await Task.Delay(2000, ct);
        }
    }
}
