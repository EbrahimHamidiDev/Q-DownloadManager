using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace QDM.Core
{
    public static class Util
    {
        /// <summary>Portable build: a "portable" file next to QDM.exe keeps all data in a Data folder beside it.</summary>
        public static readonly bool Portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable"));
        public static readonly string DataDir = Portable ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QDM");
        public static readonly string TempDir = Path.Combine(DataDir, "Temp");
        public static readonly string ToolsDir = Path.Combine(DataDir, "Tools");

        public static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        static Util()
        {
            try { Directory.CreateDirectory(DataDir); Directory.CreateDirectory(TempDir); Directory.CreateDirectory(ToolsDir); } catch { }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "—";
            string[] u = { "B", "KB", "MB", "GB", "TB" };   // units stay Latin in both languages, like IDM
            double v = bytes; int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return (i == 0 ? v.ToString("0") : v.ToString(v < 10 ? "0.00" : v < 100 ? "0.0" : "0")) + " " + u[i];
        }

        public static string FormatTime(TimeSpan t)
        {
            if (t.TotalSeconds < 1) return "";
            if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h";
            if (t.TotalHours >= 1) return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
            return $"{t.Minutes:00}:{t.Seconds:00}";
        }

        /// <summary>"9 minutes 30 seconds" style text for the download window.</summary>
        public static string FormatTimeLong(TimeSpan t)
        {
            if (t.TotalSeconds < 1) return "—";
            var parts = new List<string>();
            if (t.Days > 0) parts.Add(Loc.F("t_d", t.Days));
            if (t.Hours > 0) parts.Add(Loc.F("t_h", t.Hours));
            if (t.Minutes > 0 && t.Days == 0) parts.Add(Loc.F("t_m", t.Minutes));
            if (t.TotalMinutes < 60) parts.Add(Loc.F("t_s", t.Seconds));
            return string.Join(Loc.IsFa ? " و " : " ", parts);
        }

        public static string DefaultDownloadFolder()
        {
            try
            {
                var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "QDM");
                Directory.CreateDirectory(p);
                return p;
            }
            catch { return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }
        }

        static readonly char[] Invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).Distinct().ToArray();
        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "download";
            var sb = new StringBuilder();
            foreach (var c in name) sb.Append(Invalid.Contains(c) || c < 32 ? '_' : c);
            var s = sb.ToString().Trim().TrimEnd('.');
            if (s.Length > 200) { var ext = Path.GetExtension(s); s = s.Substring(0, 200 - ext.Length) + ext; }
            return string.IsNullOrWhiteSpace(s) ? "download" : s;
        }

        public static string FileNameFromUrl(string url)
        {
            try
            {
                var u = new Uri(url);
                var last = Uri.UnescapeDataString(u.AbsolutePath.Split('/').LastOrDefault() ?? "");
                if (string.IsNullOrWhiteSpace(last)) last = u.Host.Replace('.', '_') + ".html";
                return SanitizeFileName(last);
            }
            catch { return "download"; }
        }

        public static string FileNameFromContentDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return null;
            var m = Regex.Match(cd, @"filename\*\s*=\s*(?:UTF-8|utf-8)?''([^;]+)", RegexOptions.IgnoreCase);
            if (m.Success) return SanitizeFileName(Uri.UnescapeDataString(m.Groups[1].Value.Trim('"', ' ')));
            m = Regex.Match(cd, @"filename\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var raw = m.Groups[1].Value.Trim();
                try
                {
                    // Servers often send UTF-8 bytes as Latin-1
                    var bytes = Encoding.Latin1.GetBytes(raw);
                    var utf = Encoding.UTF8.GetString(bytes);
                    if (!utf.Contains('\uFFFD')) raw = utf;
                }
                catch { }
                return SanitizeFileName(Uri.UnescapeDataString(raw));
            }
            return null;
        }

        public static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            var dir = Path.GetDirectoryName(path); var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
            for (int i = 2; i < 10000; i++)
            {
                var p = Path.Combine(dir, $"{name} ({i}){ext}");
                if (!File.Exists(p)) return p;
            }
            return path;
        }

        public static bool WildcardMatch(string text, string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            var rx = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(text ?? "", rx, RegexOptions.IgnoreCase);
        }

        public static bool ExtensionMatches(string ext, string list)
        {
            if (string.IsNullOrEmpty(ext) || string.IsNullOrEmpty(list)) return false;
            foreach (var p in list.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (WildcardMatch(ext, p.TrimStart('.'))) return true;
            return false;
        }

        public static T Load<T>(string file) where T : new()
        {
            try
            {
                var p = Path.Combine(DataDir, file);
                if (File.Exists(p)) return JsonSerializer.Deserialize<T>(File.ReadAllText(p), Json) ?? new T();
                var bak = p + ".bak";
                if (File.Exists(bak)) return JsonSerializer.Deserialize<T>(File.ReadAllText(bak), Json) ?? new T();
            }
            catch { }
            return new T();
        }

        private static readonly object SaveLock = new();
        public static void Save<T>(string file, T data)
        {
            lock (SaveLock)
            {
                try
                {
                    var p = Path.Combine(DataDir, file);
                    var tmp = p + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(data, Json));
                    if (File.Exists(p)) File.Copy(p, p + ".bak", true);
                    File.Move(tmp, p, true);
                }
                catch { }
            }
        }

        public static bool IsUrl(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "ftp" || u.Scheme == "ftps");
        }

        public static IEnumerable<string> ExtractUrls(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            foreach (Match m in Regex.Matches(text, @"(?:https?|ftp)://[^\s""'<>]+", RegexOptions.IgnoreCase))
                yield return m.Value.TrimEnd('.', ',', ')', ']');
        }

        public static void OpenShell(string path, string args = null)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, Arguments = args ?? "" }); } catch { }
        }

        public static void ShowInFolder(string file)
        {
            try
            {
                if (File.Exists(file)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");
                else if (Directory.Exists(Path.GetDirectoryName(file))) OpenShell(Path.GetDirectoryName(file));
            }
            catch { }
        }

        public static string MimeToExtension(string mime)
        {
            if (string.IsNullOrEmpty(mime)) return null;
            mime = mime.Split(';')[0].Trim().ToLowerInvariant();
            return mime switch
            {
                "video/mp4" => ".mp4", "video/webm" => ".webm", "video/x-matroska" => ".mkv", "audio/mpeg" => ".mp3", "audio/mp4" => ".m4a",
                "application/zip" => ".zip", "application/pdf" => ".pdf", "application/x-rar-compressed" => ".rar", "application/vnd.rar" => ".rar",
                "application/x-7z-compressed" => ".7z", "application/x-msdownload" => ".exe", "application/x-msi" => ".msi",
                "image/jpeg" => ".jpg", "image/png" => ".png", "image/gif" => ".gif", "image/webp" => ".webp", "text/html" => ".html",
                "application/vnd.android.package-archive" => ".apk", "application/x-iso9660-image" => ".iso", "audio/ogg" => ".ogg", "audio/wav" => ".wav",
                _ => null
            };
        }
    }

    /// <summary>Windows DPAPI (CurrentUser scope) through crypt32; no extra packages.</summary>
    public static class Secret
    {
        const string Prefix = "dpapi:";
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Blob { public int cb; public IntPtr pb; }
        [System.Runtime.InteropServices.DllImport("crypt32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool CryptProtectData(ref Blob input, string desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [System.Runtime.InteropServices.DllImport("crypt32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool CryptUnprotectData(ref Blob input, IntPtr desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
        const int UiForbidden = 1;

        static byte[] Run(byte[] data, bool protect)
        {
            var h = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var inp = new Blob { cb = data.Length, pb = h.AddrOfPinnedObject() };
                bool ok = protect ? CryptProtectData(ref inp, "QDM", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var o)
                                  : CryptUnprotectData(ref inp, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out o);
                if (!ok) return null;
                try { var r = new byte[o.cb]; System.Runtime.InteropServices.Marshal.Copy(o.pb, r, 0, o.cb); return r; }
                finally { LocalFree(o.pb); }
            }
            finally { h.Free(); }
        }

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            try { var b = Run(System.Text.Encoding.UTF8.GetBytes(plain), true); if (b != null) return Prefix + Convert.ToBase64String(b); } catch { }
            return null; // never fall back to writing the password in clear text
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix)) return stored; // legacy plain value
            try { var b = Run(Convert.FromBase64String(stored.Substring(Prefix.Length)), false); return b == null ? "" : System.Text.Encoding.UTF8.GetString(b); }
            catch { return ""; }
        }
    }

    /// <summary>Small rolling log file (qdm.log, 1 MB, one backup) shown in Help › View log.</summary>
    public static class Log
    {
        public static string FilePath => Path.Combine(Util.DataDir, "qdm.log");
        static readonly object L = new();
        public static void Info(string msg) => Write("INFO", msg);
        public static void Warn(string msg) => Write("WARN", msg);
        public static void Error(string msg, Exception ex = null) => Write("ERROR", ex == null ? msg : msg + " — " + ex.GetType().Name + ": " + ex.Message);
        static void Write(string lvl, string msg)
        {
            try
            {
                lock (L)
                {
                    Directory.CreateDirectory(Util.DataDir);
                    var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > 1_000_000) File.Move(FilePath, FilePath + ".1", true);
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{lvl}] {msg}{Environment.NewLine}");
                }
            }
            catch { }
        }
        public static string ReadAll()
        {
            try { lock (L) return File.Exists(FilePath) ? File.ReadAllText(FilePath) : ""; } catch { return ""; }
        }
    }
}
