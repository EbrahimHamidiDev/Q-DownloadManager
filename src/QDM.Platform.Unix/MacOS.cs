using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;

namespace QDM.Platform.Unix
{
    public sealed class MacPlatform : IPlatform
    {
        public string Id => "macos";
        public ISecretStore Secrets { get; }
        public IShell Shell { get; } = new FinderShell();
        public IAutostart Autostart { get; } = new LaunchAgentAutostart();
        public IJobScheduler Jobs { get; }
        public IPowerService Power { get; } = new MacPower();
        public ISystemProxy Proxy { get; } = new MacProxy();
        public IToolCatalog Tools { get; } = new MacTools();
        public IAntivirus Antivirus { get; } = new ClamAv();
        public IUpdateInstaller Updates { get; } = new ManualUpdates();

        public MacPlatform(string dataDir, Action<string> log)
        {
            Secrets = new KeychainStore(dataDir, log);
            Jobs = new LaunchAgentJobs(log);
        }

        internal static string Agents => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");

        /// <summary>Inside a .app bundle, autostart and schedules start the bundle (open -a), not the inner binary.</summary>
        internal static string[] LaunchCommand(string exe, params string[] args)
        {
            var i = exe.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
            if (i > 0) return new[] { "/usr/bin/open", "-g", "-a", exe[..(i + 4)], "--args" }.Concat(args).ToArray();
            return new[] { exe }.Concat(args).ToArray();
        }

        internal static string Plist(string label, string[] program, string extra) =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
            "<plist version=\"1.0\"><dict>\n" +
            $"  <key>Label</key><string>{SecurityElement.Escape(label)}</string>\n" +
            "  <key>ProgramArguments</key><array>" + string.Concat(program.Select(a => $"<string>{SecurityElement.Escape(a)}</string>")) + "</array>\n" +
            extra + "</dict></plist>\n";
    }

    // ------------------------------------------------------------------ Keychain (login keychain) via /usr/bin/security
    sealed class KeychainStore : ISecretStore
    {
        const string Prefix = "keychain:";
        const string Service = "QDM - Q Download Manager";
        readonly KeyFileSecrets _fallback; readonly Action<string> _log;
        public KeychainStore(string dataDir, Action<string> log) { _fallback = new KeyFileSecrets(dataDir); _log = log; }

        public string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            var id = Guid.NewGuid().ToString("N");
            // -w as the last option makes security read the password from the prompt (stdin), not the command line
            var r = Proc.Run("/usr/bin/security", new[] { "add-generic-password", "-U", "-s", Service, "-a", id, "-w" }, plain + "\n" + plain + "\n");
            if (r.code == 0) return Prefix + id;
            _log?.Invoke("Keychain not available, using QDM's key file: " + r.output.Trim());
            return _fallback.Protect(plain);
        }

        public string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            if (stored.StartsWith(Prefix))
            {
                var r = Proc.Run("/usr/bin/security", new[] { "find-generic-password", "-s", Service, "-a", stored.Substring(Prefix.Length), "-w" });
                return r.code == 0 ? r.output.TrimEnd('\n') : "";
            }
            if (stored.StartsWith("dpapi:")) return "";
            return _fallback.Unprotect(stored);
        }
    }

    sealed class FinderShell : IShell
    {
        public void Open(string path, string args = null) => Proc.Start("/usr/bin/open", path);
        public void Reveal(string file)
        {
            if (File.Exists(file)) Proc.Start("/usr/bin/open", "-R", file);
            else { var d = Path.GetDirectoryName(file); if (Directory.Exists(d)) Open(d); }
        }
    }

    // ------------------------------------------------------------------ ~/Library/LaunchAgents/app.qdm.autostart.plist
    sealed class LaunchAgentAutostart : IAutostart
    {
        const string Label = "app.qdm.autostart";
        public void Apply(bool on, string exe, string args)
        {
            var f = Path.Combine(MacPlatform.Agents, Label + ".plist");
            try
            {
                if (!on) { if (File.Exists(f)) File.Delete(f); return; }
                Directory.CreateDirectory(MacPlatform.Agents);
                var argv = MacPlatform.LaunchCommand(exe, (args ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
                File.WriteAllText(f, MacPlatform.Plist(Label, argv, "  <key>RunAtLoad</key><true/>\n"));
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ scheduled queues: LaunchAgent with StartCalendarInterval
    sealed class LaunchAgentJobs : IJobScheduler
    {
        readonly Action<string> _log;
        public LaunchAgentJobs(Action<string> log) { _log = log; }
        static string Label(string id) => "app.qdm.queue." + new string(id.Where(char.IsLetterOrDigit).ToArray());
        static string FileOf(string id) => Path.Combine(MacPlatform.Agents, Label(id) + ".plist");

        public void Sync(IEnumerable<ScheduledJob> jobs, string exe)
        {
            foreach (var j in jobs)
            {
                try
                {
                    if (!j.Enabled || !j.Once && j.Days.Count == 0) { Remove(j.Id); continue; }
                    string cal;
                    if (j.Once)
                        cal = $"<dict><key>Month</key><integer>{j.OnceDate.Month}</integer><key>Day</key><integer>{j.OnceDate.Day}</integer><key>Hour</key><integer>{j.StartTime.Hours}</integer><key>Minute</key><integer>{j.StartTime.Minutes}</integer></dict>";
                    else
                        cal = "<array>" + string.Concat(j.Days.Distinct().Select(d => $"<dict><key>Weekday</key><integer>{(int)d}</integer><key>Hour</key><integer>{j.StartTime.Hours}</integer><key>Minute</key><integer>{j.StartTime.Minutes}</integer></dict>")) + "</array>";
                    Directory.CreateDirectory(MacPlatform.Agents);
                    var f = FileOf(j.Id);
                    var argv = MacPlatform.LaunchCommand(exe, "/tray", "/startqueue:" + j.Id);
                    Proc.Run("/bin/launchctl", new[] { "unload", f });
                    File.WriteAllText(f, MacPlatform.Plist(Label(j.Id), argv, $"  <key>StartCalendarInterval</key>{cal}\n"));
                    var r = Proc.Run("/bin/launchctl", new[] { "load", f });
                    if (r.code != 0) _log?.Invoke("launchctl " + Label(j.Id) + ": " + r.output.Trim());
                }
                catch (Exception ex) { _log?.Invoke("LaunchAgent " + j.Name + ": " + ex.Message); }
            }
        }

        public void Remove(string id)
        {
            var f = FileOf(id);
            if (!File.Exists(f)) return;
            Proc.Run("/bin/launchctl", new[] { "unload", f });
            try { File.Delete(f); } catch { }
        }
    }

    // ------------------------------------------------------------------ power
    sealed class MacPower : IPowerService
    {
        Process _caffeinate;
        public bool Supports(PowerKind kind) => kind != PowerKind.Hibernate;   // macOS decides hibernation itself

        public void Run(PowerKind kind)
        {
            switch (kind)
            {
                // System Events asks the apps to quit like the Apple menu does (needs the Automation permission once)
                case PowerKind.Shutdown: Proc.Start("/usr/bin/osascript", "-e", "tell application \"System Events\" to shut down"); break;
                case PowerKind.LogOff: Proc.Start("/usr/bin/osascript", "-e", "tell application \"System Events\" to log out"); break;
                case PowerKind.Sleep: Proc.Start("/usr/bin/pmset", "sleepnow"); break;
            }
        }

        public void KeepAwake(bool on)
        {
            if (on)
            {
                if (_caffeinate != null && !_caffeinate.HasExited) return;
                try
                {
                    var psi = new ProcessStartInfo("/usr/bin/caffeinate") { UseShellExecute = false, CreateNoWindow = true };
                    psi.ArgumentList.Add("-i"); psi.ArgumentList.Add("-w"); psi.ArgumentList.Add(Environment.ProcessId.ToString());
                    _caffeinate = Process.Start(psi);
                }
                catch { }
            }
            else if (_caffeinate != null)
            {
                try { if (!_caffeinate.HasExited) _caffeinate.Kill(); } catch { }
                _caffeinate.Dispose(); _caffeinate = null;
            }
        }
    }

    // ------------------------------------------------------------------ proxy from System Settings › Network (scutil --proxy)
    sealed class MacProxy : ISystemProxy
    {
        public string SystemProxy()
        {
            var r = Proc.Run("/usr/sbin/scutil", new[] { "--proxy" }, timeoutMs: 3000);
            if (r.code != 0) return null;
            var map = r.output.Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            string Get(string k) => map.TryGetValue(k, out var v) ? v : null;
            foreach (var (pre, scheme) in new[] { ("HTTPS", "http"), ("HTTP", "http"), ("SOCKS", "socks5") })
                if (Get(pre + "Enable") == "1" && Get(pre + "Proxy") is string h && int.TryParse(Get(pre + "Port"), out var port))
                    return $"{scheme}://{h}:{port}";
            return null;
        }
    }

    // ------------------------------------------------------------------ helpers for macOS (universal yt-dlp, Deno per CPU; FFmpeg from Homebrew)
    sealed class MacTools : IToolCatalog
    {
        public ToolInfo YtDlp { get; } = new() { FileName = "yt-dlp", Url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_macos", PathName = "yt-dlp" };
        public ToolInfo Ffmpeg { get; } = new() { FileName = "ffmpeg", Url = null, PathName = "ffmpeg", InstallHint = "FFmpeg: brew install ffmpeg" };
        public ToolInfo Deno { get; } = new()
        {
            FileName = "deno",
            Url = UnixPlatform.Arm ? "https://github.com/denoland/deno/releases/latest/download/deno-aarch64-apple-darwin.zip" : "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-apple-darwin.zip",
            Archive = "zip", Entries = new[] { "deno" }, PathName = "deno"
        };

        /// <summary>chmod +x and remove the quarantine flag so Gatekeeper does not block a tool QDM downloaded itself.</summary>
        public void MakeExecutable(string file)
        {
            Proc.ChmodX(file);
            Proc.Run("/usr/bin/xattr", new[] { "-d", "com.apple.quarantine", file }, timeoutMs: 3000);
        }
    }
}
