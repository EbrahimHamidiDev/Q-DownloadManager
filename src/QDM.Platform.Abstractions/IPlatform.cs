using System;
using System.Collections.Generic;

namespace QDM.Platform
{
    /// <summary>
    /// Everything QDM needs from the operating system. QDM.Core only talks to these interfaces;
    /// QDM.Platform.Windows and QDM.Platform.Unix (Linux, macOS) implement them.
    /// </summary>
    public interface IPlatform
    {
        /// <summary>windows, linux or macos.</summary>
        string Id { get; }
        ISecretStore Secrets { get; }
        IShell Shell { get; }
        IAutostart Autostart { get; }
        IJobScheduler Jobs { get; }
        IPowerService Power { get; }
        ISystemProxy Proxy { get; }
        IToolCatalog Tools { get; }
        IAntivirus Antivirus { get; }
        IUpdateInstaller Updates { get; }
    }

    /// <summary>Saved site passwords. Windows: DPAPI. Linux: Secret Service. macOS: Keychain.</summary>
    public interface ISecretStore
    {
        /// <summary>Returns a value safe to write to settings.json, or null when it cannot be protected
        /// (the password is then not saved, never written in clear text).</summary>
        string Protect(string plain);
        /// <summary>Reverse of Protect. A value without this store's prefix is returned unchanged (older plain values).</summary>
        string Unprotect(string stored);
    }

    public interface IShell
    {
        void Open(string path, string args = null);
        /// <summary>Shows the file selected in the file manager, or opens its folder.</summary>
        void Reveal(string file);
    }

    public interface IAutostart
    {
        /// <summary>Start QDM (hidden, with <paramref name="args"/>) when the user signs in.</summary>
        void Apply(bool on, string exe, string args);
    }

    /// <summary>A scheduled queue start, so a queue still starts while QDM is closed.</summary>
    public sealed class ScheduledJob
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public bool Once { get; set; }
        public DateTime OnceDate { get; set; }
        public TimeSpan StartTime { get; set; }
        public List<DayOfWeek> Days { get; set; } = new();
    }

    public interface IJobScheduler
    {
        /// <summary>Registers enabled jobs and removes the others. Runs QDM with "/tray /startqueue:ID".</summary>
        void Sync(IEnumerable<ScheduledJob> jobs, string exe);
        void Remove(string id);
    }

    public enum PowerKind { Shutdown, LogOff, Sleep, Hibernate }

    public interface IPowerService
    {
        bool Supports(PowerKind kind);
        void Run(PowerKind kind);
        /// <summary>Keeps the computer from sleeping while downloads run (not the screen).</summary>
        void KeepAwake(bool on);
    }

    public interface ISystemProxy
    {
        /// <summary>The proxy set in the operating system (static, not PAC), or null. Either a URL (http://127.0.0.1:10809,
        /// socks5://...) or the WinINET form ("host:port", "http=h:p;https=h:p;socks=h:p"); QDM.Core normalises it.</summary>
        string SystemProxy();
    }

    /// <summary>How to get one helper program (yt-dlp, FFmpeg, Deno) on this system.</summary>
    public sealed class ToolInfo
    {
        /// <summary>File name inside QDM's Tools folder (yt-dlp.exe, yt-dlp, ...).</summary>
        public string FileName { get; set; }
        /// <summary>Download address, or null when the user installs it with the system package manager.</summary>
        public string Url { get; set; }
        /// <summary>none, zip or tar.xz.</summary>
        public string Archive { get; set; } = "none";
        /// <summary>Files to take out of the archive.</summary>
        public string[] Entries { get; set; } = Array.Empty<string>();
        /// <summary>Name to look for on PATH when it is not in the Tools folder (ffmpeg from apt / Homebrew).</summary>
        public string PathName { get; set; }
        /// <summary>Shown when it cannot be downloaded automatically.</summary>
        public string InstallHint { get; set; }
    }

    public interface IToolCatalog
    {
        ToolInfo YtDlp { get; }
        ToolInfo Ffmpeg { get; }
        ToolInfo Deno { get; }
        /// <summary>Make a downloaded file runnable (chmod +x, remove macOS quarantine). No-op on Windows.</summary>
        void MakeExecutable(string file);
    }

    public interface IAntivirus
    {
        /// <summary>Built-in scanner (Defender's MpCmdRun, clamscan) or null.</summary>
        string DefaultScanner();
        string DefaultArgs(string file);
        /// <summary>Exit code that means "threat found".</summary>
        int ThreatExitCode { get; }
    }

    public interface IUpdateInstaller
    {
        /// <summary>True when the downloaded update can be installed in place (Windows installer).</summary>
        bool CanSelfInstall { get; }
        /// <summary>File name for the downloaded update.</summary>
        string FileName(string version);
        /// <summary>Extra check on the downloaded file (Authenticode on Windows).</summary>
        bool VerifySignature(string file);
        /// <summary>Runs the installer; QDM exits right after.</summary>
        void Launch(string file);
    }
}
