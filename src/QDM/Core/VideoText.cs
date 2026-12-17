using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace QDM.Core
{
    /// <summary>
    /// Pure helpers for the video engine (no UI, no settings) so they can be unit-tested:
    /// reading yt-dlp's output, classifying its errors, and writing cookie files.
    /// </summary>
    public static class VideoText
    {
        /// <summary>Sites QDM sends to the video window instead of the normal file dialog.</summary>
        public static readonly string[] VideoHosts =
        {
            "youtube.com", "youtu.be", "music.youtube.com", "instagram.com", "tiktok.com", "twitter.com", "x.com", "facebook.com", "fb.watch",
            "threads.net", "threads.com", "pinterest.com", "pin.it", "reddit.com", "redd.it", "linkedin.com", "snapchat.com", "tumblr.com",
            "vimeo.com", "dailymotion.com", "dai.ly", "twitch.tv", "kick.com", "rumble.com", "bitchute.com", "odysee.com", "streamable.com",
            "soundcloud.com", "bandcamp.com", "mixcloud.com", "audiomack.com", "ted.com", "9gag.com", "imgur.com", "coub.com", "vk.com", "vkvideo.ru",
            "ok.ru", "bilibili.com", "bilibili.tv", "nicovideo.jp", "weibo.com", "douyin.com", "kuaishou.com", "likee.video", "triller.co",
            "aparat.com", "telewebion.com", "tamasha.com", "namasha.com", "filmnet.ir", "archive.org", "bbc.co.uk", "cnn.com", "nbcnews.com",
            "espn.com", "imdb.com", "vlive.tv", "periscope.tv", "loom.com", "wistia.com", "vidyard.com", "brightcove.com", "jwplayer.com",
            "t.me", "telegram.me", "zhihu.com", "trovo.live", "dlive.tv", "spankbang.com", "xvideos.com", "pornhub.com", "xhamster.com"
        };

        public static bool IsVideoSite(string url)
        {
            try
            {
                var h = new Uri(url).Host.ToLowerInvariant();
                return VideoHosts.Any(v => h == v || h.EndsWith("." + v));
            }
            catch { return false; }
        }

        public static bool IsYouTube(string url)
        {
            try { var h = new Uri(url).Host.ToLowerInvariant(); return h == "youtu.be" || h == "youtube.com" || h.EndsWith(".youtube.com") || h.EndsWith("youtube-nocookie.com"); }
            catch { return false; }
        }

        /// <summary>The registrable part of a host ("www.instagram.com" → "instagram.com"), good enough for cookie scoping.</summary>
        public static string BaseDomain(string host)
        {
            var parts = (host ?? "").ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 2) return string.Join('.', parts);
            // co.uk, com.au, co.ir, ac.ir …
            var sld = parts[^2];
            if (parts[^1].Length == 2 && (sld is "co" or "com" or "ac" or "org" or "net" or "gov" or "or" or "ne")) return string.Join('.', parts[^3..]);
            return string.Join('.', parts[^2..]);
        }

        /// <summary>
        /// Turns a "name=value; name2=value2" Cookie header (what the browser extension sends) into a Netscape cookies.txt
        /// that yt-dlp reads with --cookies. Cookies are scoped to the page's whole site (YouTube needs .youtube.com).
        /// </summary>
        public static string NetscapeFromHeader(string header, string url)
        {
            if (string.IsNullOrWhiteSpace(header)) return null;
            string host;
            try { host = new Uri(url).Host; } catch { return null; }
            var domain = "." + BaseDomain(host);
            var exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
            var sb = new StringBuilder("# Netscape HTTP Cookie File\n# Written by QDM for yt-dlp\n\n");
            int n = 0;
            foreach (var part in header.Split(';'))
            {
                var i = part.IndexOf('=');
                if (i <= 0) continue;
                var name = part[..i].Trim(); var value = part[(i + 1)..].Trim();
                if (name.Length == 0 || name.Contains('\t') || value.Contains('\t') || value.Contains('\n')) continue;
                sb.Append(domain).Append("\tTRUE\t/\tTRUE\t").Append(exp).Append('\t').Append(name).Append('\t').Append(value).Append('\n');
                n++;
            }
            return n == 0 ? null : sb.ToString();
        }

        /// <summary>Localization key for what a yt-dlp output line says the engine is doing, or null.</summary>
        public static string Stage(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            if (line.Contains("Extracting URL")) return "vs_Reading";
            if (Regex.IsMatch(line, @"Downloading (webpage|.*player|.*API JSON|JSON metadata|m3u8 information|MPD manifest|tv .*config|initial data)", RegexOptions.IgnoreCase)) return "vs_Reading";
            if (line.Contains("[jsc]") || line.Contains("challenge")) return "vs_Solving";
            if (line.StartsWith("[info]") && line.Contains("format(s)")) return "vs_Starting";
            if (line.StartsWith("[download] Destination:")) return "vs_Downloading";
            if (line.StartsWith("[Merger]")) return "vs_Merging";
            if (line.StartsWith("[ExtractAudio]") || line.StartsWith("[FixupM3u8]") || line.StartsWith("[VideoConvertor]") || line.StartsWith("[EmbedSubtitle]") || line.StartsWith("[Fixup")) return "vs_Converting";
            return null;
        }

        /// <summary>The last "ERROR:" line of yt-dlp's output, without the prefix.</summary>
        public static string LastError(string stderr)
        {
            if (string.IsNullOrWhiteSpace(stderr)) return "";
            var lines = stderr.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var e = lines.LastOrDefault(l => l.StartsWith("ERROR:")) ?? lines.LastOrDefault(l => l.Contains("ERROR")) ?? lines.LastOrDefault() ?? "";
            return e.Replace("ERROR:", "").Trim();
        }

        public enum Problem { None, LoginOrBot, Private, Geo, Unavailable, Drm, Unsupported, Outdated, Network, Proxy, RateLimit, Ffmpeg, Live, Other }

        /// <summary>Groups yt-dlp's many error texts into a few causes QDM can explain and act on.</summary>
        public static Problem Classify(string err)
        {
            if (string.IsNullOrWhiteSpace(err)) return Problem.Other;
            var e = err.ToLowerInvariant();
            if (e.Contains("confirm you") && e.Contains("bot") || e.Contains("sign in to confirm") || e.Contains("login required") || e.Contains("login_required")
                || e.Contains("requires login") || e.Contains("use --cookies") || e.Contains("only works when logged-in") || e.Contains("rate-limit reached or login")
                || e.Contains("restricted video") || e.Contains("age-restricted") || e.Contains("sign in to view") || e.Contains("this content isn't available")) return Problem.LoginOrBot;
            if (e.Contains("private video") || e.Contains("this video is private") || e.Contains("account is private")) return Problem.Private;
            if (e.Contains("not available in your country") || e.Contains("geo restrict") || e.Contains("geo-restrict") || e.Contains("blocked it in your country")) return Problem.Geo;
            if (e.Contains("drm")) return Problem.Drm;
            if (e.Contains("unsupported url")) return Problem.Unsupported;
            if (e.Contains("http error 429") || e.Contains("too many requests")) return Problem.RateLimit;
            if (e.Contains("proxy") || e.Contains("tunnel connection failed") || e.Contains("socks")) return Problem.Proxy;
            if (e.Contains("ffmpeg") && (e.Contains("not found") || e.Contains("not installed"))) return Problem.Ffmpeg;
            if (e.Contains("live event will begin") || e.Contains("premieres in") || e.Contains("is live")) return Problem.Live;
            if (e.Contains("video unavailable") || e.Contains("has been removed") || e.Contains("does not exist") || e.Contains("http error 404") || e.Contains("no video formats found")) return Problem.Unavailable;
            if (e.Contains("unable to extract") || e.Contains("signature extraction failed") || e.Contains("nsig extraction failed") || e.Contains("precondition check failed")
                || e.Contains("http error 403") || e.Contains("please report this issue") || e.Contains("n challenge") || e.Contains("only images are available")
                || e.Contains("requested format is not available") || e.Contains("javascript runtime")) return Problem.Outdated;
            if (e.Contains("timed out") || e.Contains("getaddrinfo") || e.Contains("connection reset") || e.Contains("connection refused") || e.Contains("unable to download webpage")
                || e.Contains("ssl") || e.Contains("network is unreachable") || e.Contains("remote end closed") || e.Contains("winerror 10060") || e.Contains("winerror 10054")
                || e.Contains("winerror 10061") || e.Contains("name or service not known") || e.Contains("no address associated")) return Problem.Network;
            return Problem.Other;
        }

        /// <summary>Reads one QDMP progress line: downloaded|total|estimate|speed|eta|title.</summary>
        public static (long done, long total, double speed, string title) ParseProgress(string line)
        {
            var p = line.Substring(5).Split('|');
            long L(int i) => i < p.Length && double.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? (long)v : 0;
            double D(int i) => i < p.Length && double.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
            long tot = L(1); if (tot <= 0) tot = L(2);
            var title = p.Length > 5 ? string.Join("|", p.Skip(5)) : null;
            if (title is "NA" or "") title = null;
            return (L(0), tot, D(3), title);
        }
    }
}
