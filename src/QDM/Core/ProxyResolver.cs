using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace QDM.Core
{
    /// <summary>
    /// Works out which proxy an external tool (yt-dlp, FFmpeg) must use, because those tools do not read
    /// Windows proxy settings reliably. Also finds local VPN/anti-filter clients (v2rayN, Nekoray, Clash, Hiddify…)
    /// that expose a proxy port on 127.0.0.1.
    /// </summary>
    public static class ProxyResolver
    {
        /// <summary>Common local ports of VPN / anti-filter clients. Kind: socks, http or mixed.</summary>
        public static readonly (int port, string app)[] KnownVpnPorts =
        {
            (10808, "v2rayN"), (10809, "v2rayN"), (2080, "Nekoray / Hiddify"), (2081, "Nekoray"), (12334, "Hiddify"),
            (7890, "Clash"), (7891, "Clash"), (7897, "Clash Verge"), (1080, "SOCKS"), (20170, "v2rayA"), (20171, "v2rayA"),
            (20172, "v2rayA"), (9050, "Tor"), (9150, "Tor Browser"), (8889, "Lantern"), (1087, "V2Ray"), (8118, "Privoxy"),
        };

        /// <summary>
        /// Parses the WinINET "ProxyServer" registry value. Accepts "host:port", "http=h:p;https=h:p;socks=h:p",
        /// and values that already carry a scheme. Returns a URL like http://h:p or socks5://h:p, or null.
        /// </summary>
        public static string ParseWinInet(string server, bool https = true)
        {
            if (string.IsNullOrWhiteSpace(server)) return null;
            server = server.Trim();
            if (!server.Contains('='))
                return Normalize(server, "http");
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in server.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var i = part.IndexOf('=');
                if (i > 0) map[part[..i].Trim()] = part[(i + 1)..].Trim();
            }
            if (https && map.TryGetValue("https", out var h) && h.Length > 0) return Normalize(h, "http");
            if (map.TryGetValue("http", out var p) && p.Length > 0) return Normalize(p, "http");
            if (map.TryGetValue("socks", out var s) && s.Length > 0) return Normalize(s, "socks5");
            return null;
        }

        static string Normalize(string hostPort, string scheme)
        {
            hostPort = hostPort.Trim();
            if (hostPort.Contains("://"))
            {
                // socks:// and socks4:// from some clients mean SOCKS5 in practice for yt-dlp; keep socks5h for remote DNS
                var lower = hostPort.ToLowerInvariant();
                if (lower.StartsWith("socks://")) return "socks5://" + hostPort[8..];
                return hostPort.TrimEnd('/');
            }
            return $"{scheme}://{hostPort.TrimEnd('/')}";
        }

        /// <summary>Static proxy set in Windows (Settings › Network › Proxy, or written there by a VPN client).</summary>
        public static string FromRegistry()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                if (k == null) return null;
                if (Convert.ToInt32(k.GetValue("ProxyEnable", 0)) != 1) return null;
                return ParseWinInet(k.GetValue("ProxyServer") as string);
            }
            catch { return null; }
        }

        /// <summary>Proxy Windows would use for this address through a PAC script / WPAD, or null for direct.</summary>
        public static string FromPac(string url)
        {
            try
            {
                var target = new Uri(url);
                var p = WebRequest.GetSystemWebProxy();
                if (p.IsBypassed(target)) return null;
                var u = p.GetProxy(target);
                if (u == null || u == target || u.Host == target.Host) return null;
                return $"{(u.Scheme.StartsWith("socks") ? "socks5" : "http")}://{u.Authority}";
            }
            catch { return null; }
        }

        static string _vpnCache; static DateTime _vpnAt;

        /// <summary>
        /// Proxy for an external tool: manual proxy in QDM settings → Windows proxy → PAC → (optionally) a local VPN client port.
        /// </summary>
        public static string ForTool(AppSettings s, string url, bool allowVpnProbe)
        {
            var manual = Net.ProxyForTools(s);
            if (manual != null) return manual;
            if (s.ProxyMode == ProxyMode.None) return null;
            var sys = FromRegistry() ?? FromPac(url);
            if (sys != null) return sys;
            if (!allowVpnProbe || !s.AutoVpnProxy) return null;
            if (DateTime.Now - _vpnAt < TimeSpan.FromSeconds(30)) return _vpnCache;
            _vpnAt = DateTime.Now;
            _vpnCache = DetectVpnAsync().GetAwaiter().GetResult().FirstOrDefault()?.Url;
            if (_vpnCache != null) Log.Info("Video engine uses local VPN proxy " + _vpnCache);
            return _vpnCache;
        }

        public class Found { public int Port; public string App; public bool Socks; public string Url => (Socks ? "socks5://" : "http://") + "127.0.0.1:" + Port; }

        /// <summary>Looks for VPN clients listening on 127.0.0.1 and tells SOCKS5 from HTTP with a handshake.</summary>
        public static async Task<List<Found>> DetectVpnAsync()
        {
            var tasks = KnownVpnPorts.Select(async k =>
            {
                var kind = await ProbeAsync(k.port);
                return kind == null ? null : new Found { Port = k.port, App = k.app, Socks = kind == "socks" };
            }).ToList();
            var res = await Task.WhenAll(tasks);
            // prefer HTTP ports (yt-dlp, FFmpeg and Deno all speak HTTP proxies), then SOCKS
            return res.Where(r => r != null).OrderBy(r => r.Socks).ToList();
        }

        /// <summary>"socks", "http", or null when nothing listens.</summary>
        public static async Task<string> ProbeAsync(int port, int timeoutMs = 400)
        {
            try
            {
                using var c = new TcpClient();
                var connect = c.ConnectAsync(IPAddress.Loopback, port);
                if (await Task.WhenAny(connect, Task.Delay(timeoutMs)) != connect || !c.Connected) return null;
                var ns = c.GetStream();
                ns.ReadTimeout = timeoutMs; ns.WriteTimeout = timeoutMs;
                await ns.WriteAsync(new byte[] { 5, 1, 0 });
                var buf = new byte[2];
                var read = ns.ReadAsync(buf, 0, 2);
                if (await Task.WhenAny(read, Task.Delay(timeoutMs)) == read && read.Result == 2 && buf[0] == 5 && buf[1] == 0) return "socks";
                return await IsHttpProxyAsync(port) ? "http" : null;
            }
            catch { return null; }
        }

        static async Task<bool> IsHttpProxyAsync(int port)
        {
            try
            {
                using var c = new TcpClient();
                var connect = c.ConnectAsync(IPAddress.Loopback, port);
                if (await Task.WhenAny(connect, Task.Delay(400)) != connect || !c.Connected) return false;
                var ns = c.GetStream();
                var req = System.Text.Encoding.ASCII.GetBytes("CONNECT www.youtube.com:443 HTTP/1.1\r\nHost: www.youtube.com:443\r\n\r\n");
                await ns.WriteAsync(req);
                var buf = new byte[12];
                var read = ns.ReadAsync(buf, 0, buf.Length);
                if (await Task.WhenAny(read, Task.Delay(2500)) != read || read.Result < 5) return false;
                return System.Text.Encoding.ASCII.GetString(buf, 0, read.Result).StartsWith("HTTP/");
            }
            catch { return false; }
        }
    }
}
