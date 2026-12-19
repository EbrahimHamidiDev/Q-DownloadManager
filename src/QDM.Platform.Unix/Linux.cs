using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace QDM.Platform.Unix
{
    public sealed class LinuxPlatform : IPlatform
    {
        public string Id => "linux";
        public ISecretStore Secrets { get; }
        public IShell Shell { get; } = new XdgShell();
        public IAutostart Autostart { get; } = new XdgAutostart();
        public IJobScheduler Jobs { get; }
        public IPowerService Power { get; } = new LogindPower();
        public ISystemProxy Proxy { get; } = new LinuxProxy();
        public IToolCatalog Tools { get; } = new LinuxTools();
        public IAntivirus Antivirus { get; } = new ClamAv();
        public IUpdateInstaller Updates { get; } = new ManualUpdates();

        public LinuxPlatform(string dataDir, Action<string> log)
        {
            Secrets = new SecretServiceStore(dataDir, log);
            Jobs = new SystemdTimers(log);
        }

        internal static string ConfigHome
        {
            get
            {
                var x = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                return string.IsNullOrWhiteSpace(x) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config") : x;
            }
        }
    }

    // ------------------------------------------------------------------ Secret Service (GNOME Keyring, KWallet) via secret-tool
    sealed class SecretServiceStore : ISecretStore
    {
        const string Prefix = "secret:";
        readonly KeyFileSecrets _fallback;
        readonly Action<string> _log;
        public SecretServiceStore(string dataDir, Action<string> log) { _fallback = new KeyFileSecrets(dataDir); _log = log; }

        static string Tool => Proc.Which("secret-tool");

        public string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            var tool = Tool;
            if (tool != null)
            {
                var id = Guid.NewGuid().ToString("N");
                var r = Proc.Run(tool, new[] { "store", "--label=QDM site password", "application", "qdm", "id", id }, plain);
                if (r.code == 0) return Prefix + id;
                _log?.Invoke("Secret Service not available, using QDM's key file: " + r.output.Trim());
            }
            return _fallback.Protect(plain);
        }

        public string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            if (stored.StartsWith(Prefix))
            {
                var tool = Tool; if (tool == null) return "";
                var r = Proc.Run(tool, new[] { "lookup", "application", "qdm", "id", stored.Substring(Prefix.Length) });
                return r.code == 0 ? r.output.TrimEnd('\n') : "";
            }
            if (stored.StartsWith("dpapi:")) return "";   // copied from Windows: cannot be read here
            return _fallback.Unprotect(stored);
        }
    }

    // ------------------------------------------------------------------ open / show in folder
    sealed class XdgShell : IShell
    {
        public void Open(string path, string args = null) => Proc.Start(Proc.Which("xdg-open") ?? "xdg-open", path);

        /// <summary>Selects the file in Nautilus, Dolphin, Nemo, ... (freedesktop FileManager1); otherwise opens the folder.</summary>
        public void Reveal(string file)
        {
            if (File.Exists(file))
            {
                var dbus = Proc.Which("dbus-send");
                if (dbus != null)
                {
                    var uri = new Uri(file).AbsoluteUri;
                    var r = Proc.Run(dbus, new[] { "--session", "--dest=org.freedesktop.FileManager1", "--type=method_call", "/org/freedesktop/FileManager1",
                        "org.freedesktop.FileManager1.ShowItems", $"array:string:{uri}", "string:" }, timeoutMs: 4000);
                    if (r.code == 0) return;
                }
            }
            var dir = Directory.Exists(file) ? file : Path.GetDirectoryName(file);
            if (Directory.Exists(dir)) Open(dir);
        }
    }

    // ------------------------------------------------------------------ ~/.config/autostart/qdm.desktop
    sealed class XdgAutostart : IAutostart
    {
        public void Apply(bool on, string exe, string args)
        {
            var dir = Path.Combine(LinuxPlatform.ConfigHome, "autostart");
            var f = Path.Combine(dir, "qdm.desktop");
            try
            {
                if (!on) { if (File.Exists(f)) File.Delete(f); return; }
                // inside an AppImage the running file is a temporary mount; start the AppImage itself
                var target = Environment.GetEnvironmentVariable("APPIMAGE") ?? exe;
                Directory.CreateDirectory(dir);
                File.WriteAllText(f, $"[Desktop Entry]\nType=Application\nName=QDM\nComment=Q Download Manager\nExec=\"{target}\" {args}\nIcon=qdm\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ systemd user timers (scheduled queues while QDM is closed)
    sealed class SystemdTimers : IJobScheduler
    {
        readonly Action<string> _log;
        public SystemdTimers(Action<string> log) { _log = log; }
        static string Dir => Path.Combine(LinuxPlatform.ConfigHome, "systemd", "user");
        static string Name(string id) => "qdm-queue-" + new string(id.Where(char.IsLetterOrDigit).ToArray());
        static string Systemctl => Proc.Which("systemctl");

        public void Sync(IEnumerable<ScheduledJob> jobs, string exe)
        {
            if (Systemctl == null) return;   // no systemd: queues still start while QDM runs
            var target = Environment.GetEnvironmentVariable("APPIMAGE") ?? exe;
            bool changed = false;
            foreach (var j in jobs)
            {
                try
                {
                    if (!j.Enabled) { changed |= Delete(j.Id); continue; }
                    string when;
                    if (j.Once) when = $"{j.OnceDate:yyyy-MM-dd} {j.StartTime:hh\\:mm}:00";
                    else
                    {
                        if (j.Days.Count == 0) { changed |= Delete(j.Id); continue; }
                        var days = j.Days.Count == 7 ? "*" : string.Join(",", j.Days.Distinct().Select(d => d.ToString()[..3]));
                        when = $"{days} *-*-* {j.StartTime:hh\\:mm}:00";
                    }
                    Directory.CreateDirectory(Dir);
                    var n = Name(j.Id);
                    File.WriteAllText(Path.Combine(Dir, n + ".service"),
                        $"[Unit]\nDescription=QDM: start queue {j.Name}\n\n[Service]\nType=oneshot\nExecStart=\"{target}\" /tray /startqueue:{j.Id}\n");
                    File.WriteAllText(Path.Combine(Dir, n + ".timer"),
                        $"[Unit]\nDescription=QDM: start queue {j.Name}\n\n[Timer]\nOnCalendar={when}\nPersistent=true\n\n[Install]\nWantedBy=timers.target\n");
                    changed = true;
                    Proc.Run(Systemctl, new[] { "--user", "daemon-reload" });
                    var r = Proc.Run(Systemctl, new[] { "--user", "enable", "--now", n + ".timer" });
                    if (r.code != 0) _log?.Invoke("systemd timer " + n + ": " + r.output.Trim());
                }
                catch (Exception ex) { _log?.Invoke("systemd timer " + j.Name + ": " + ex.Message); }
            }
            if (changed) Proc.Run(Systemctl, new[] { "--user", "daemon-reload" });
        }

        public void Remove(string id) { if (Delete(id) && Systemctl != null) Proc.Run(Systemctl, new[] { "--user", "daemon-reload" }); }

        bool Delete(string id)
        {
            var n = Name(id);
            var t = Path.Combine(Dir, n + ".timer");
            if (!File.Exists(t)) return false;
            if (Systemctl != null) Proc.Run(Systemctl, new[] { "--user", "disable", "--now", n + ".timer" });
            try { File.Delete(t); File.Delete(Path.Combine(Dir, n + ".service")); } catch { }
            return true;
        }
    }

    // ------------------------------------------------------------------ power (systemd-logind)
    sealed class LogindPower : IPowerService
    {
        Process _inhibit;

        public bool Supports(PowerKind kind) => Proc.Which(kind == PowerKind.LogOff ? "loginctl" : "systemctl") != null;

        public void Run(PowerKind kind)
        {
            switch (kind)
            {
                case PowerKind.Shutdown: Proc.Start(Proc.Which("systemctl"), "poweroff"); break;
                case PowerKind.Sleep: Proc.Start(Proc.Which("systemctl"), "suspend"); break;
                case PowerKind.Hibernate: Proc.Start(Proc.Which("systemctl"), "hibernate"); break;
                case PowerKind.LogOff:
                    var sid = Environment.GetEnvironmentVariable("XDG_SESSION_ID");
                    if (!string.IsNullOrEmpty(sid)) Proc.Start(Proc.Which("loginctl"), "terminate-session", sid);
                    else Proc.Start(Proc.Which("loginctl"), "terminate-user", Environment.UserName);
                    break;
            }
        }

        /// <summary>Holds a systemd-inhibit "sleep" lock while downloads run.</summary>
        public void KeepAwake(bool on)
        {
            if (on)
            {
                if (_inhibit != null && !_inhibit.HasExited) return;
                var tool = Proc.Which("systemd-inhibit"); if (tool == null) return;
                try
                {
                    var psi = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var a in new[] { "--what=sleep:idle", "--who=QDM", "--why=Downloading", "--mode=block", "sleep", "infinity" }) psi.ArgumentList.Add(a);
                    _inhibit = Process.Start(psi);
                }
                catch { }
            }
            else if (_inhibit != null)
            {
                try { if (!_inhibit.HasExited) _inhibit.Kill(true); } catch { }
                _inhibit.Dispose(); _inhibit = null;
            }
        }
    }

    // ------------------------------------------------------------------ proxy: environment, then GNOME settings
    sealed class LinuxProxy : ISystemProxy
    {
        public string SystemProxy()
        {
            foreach (var v in new[] { "https_proxy", "HTTPS_PROXY", "http_proxy", "HTTP_PROXY", "all_proxy", "ALL_PROXY" })
            {
                var s = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            var gs = Proc.Which("gsettings");
            if (gs == null) return null;
            var mode = Proc.Run(gs, new[] { "get", "org.gnome.system.proxy", "mode" }, timeoutMs: 3000).output.Trim().Trim('\'');
            if (mode != "manual") return null;
            foreach (var (schema, scheme) in new[] { ("org.gnome.system.proxy.https", "http"), ("org.gnome.system.proxy.http", "http"), ("org.gnome.system.proxy.socks", "socks5") })
            {
                var host = Proc.Run(gs, new[] { "get", schema, "host" }, timeoutMs: 3000).output.Trim().Trim('\'');
                var port = Proc.Run(gs, new[] { "get", schema, "port" }, timeoutMs: 3000).output.Trim();
                if (host.Length > 0 && int.TryParse(port, out var p) && p > 0) return $"{scheme}://{host}:{p}";
            }
            return null;
        }
    }

    // ------------------------------------------------------------------ yt-dlp, FFmpeg, Deno builds for Linux
    sealed class LinuxTools : IToolCatalog
    {
        public ToolInfo YtDlp { get; } = new()
        {
            FileName = "yt-dlp",
            Url = UnixPlatform.Arm ? "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux_aarch64" : "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux",
            PathName = "yt-dlp"
        };
        public ToolInfo Ffmpeg { get; } = new()
        {
            FileName = "ffmpeg",
            Url = UnixPlatform.Arm ? "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linuxarm64-gpl.tar.xz" : "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linux64-gpl.tar.xz",
            Archive = "tar.xz", Entries = new[] { "ffmpeg", "ffprobe" }, PathName = "ffmpeg"
        };
        public ToolInfo Deno { get; } = new()
        {
            FileName = "deno",
            Url = UnixPlatform.Arm ? "https://github.com/denoland/deno/releases/latest/download/deno-aarch64-unknown-linux-gnu.zip" : "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-unknown-linux-gnu.zip",
            Archive = "zip", Entries = new[] { "deno" }, PathName = "deno"
        };
        public void MakeExecutable(string file) => Proc.ChmodX(file);
    }
}
