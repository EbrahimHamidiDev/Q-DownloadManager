using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace QDM.Platform.Windows
{
    /// <summary>Windows implementation. The behaviour is the same as QDM 1.1 (the code moved here from QDM.Core).</summary>
    public sealed class WindowsPlatform : IPlatform
    {
        public string Id => "windows";
        public ISecretStore Secrets { get; } = new DpapiSecrets();
        public IShell Shell { get; } = new WinShell();
        public IAutostart Autostart { get; } = new RunKeyAutostart();
        public IJobScheduler Jobs { get; }
        public IPowerService Power { get; } = new WinPower();
        public ISystemProxy Proxy { get; } = new WinInetProxy();
        public IToolCatalog Tools { get; } = new WinTools();
        public IAntivirus Antivirus { get; } = new DefenderScanner();
        public IUpdateInstaller Updates { get; } = new NsisUpdates();

        /// <param name="tempDir">QDM's temp folder (task XML files are written there).</param>
        /// <param name="log">QDM's log (warnings from schtasks).</param>
        public WindowsPlatform(string tempDir, Action<string> log) { Jobs = new TaskSchedulerJobs(tempDir, log); }
    }

    // ------------------------------------------------------------------ DPAPI (CurrentUser), no extra packages
    sealed class DpapiSecrets : ISecretStore
    {
        const string Prefix = "dpapi:";
        [StructLayout(LayoutKind.Sequential)] struct Blob { public int cb; public IntPtr pb; }
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptProtectData(ref Blob input, string desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptUnprotectData(ref Blob input, IntPtr desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
        const int UiForbidden = 1;

        static byte[] Run(byte[] data, bool protect)
        {
            var h = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var inp = new Blob { cb = data.Length, pb = h.AddrOfPinnedObject() };
                bool ok = protect ? CryptProtectData(ref inp, "QDM", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var o)
                                  : CryptUnprotectData(ref inp, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out o);
                if (!ok) return null;
                try { var r = new byte[o.cb]; Marshal.Copy(o.pb, r, 0, o.cb); return r; }
                finally { LocalFree(o.pb); }
            }
            finally { h.Free(); }
        }

        public string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            try { var b = Run(Encoding.UTF8.GetBytes(plain), true); if (b != null) return Prefix + Convert.ToBase64String(b); } catch { }
            return null; // never fall back to writing the password in clear text
        }

        public string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix)) return stored; // legacy plain value
            try { var b = Run(Convert.FromBase64String(stored.Substring(Prefix.Length)), false); return b == null ? "" : Encoding.UTF8.GetString(b); }
            catch { return ""; }
        }
    }

    // ------------------------------------------------------------------ Explorer
    sealed class WinShell : IShell
    {
        public void Open(string path, string args = null)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Arguments = args ?? "" }); } catch { }
        }

        public void Reveal(string file)
        {
            try
            {
                if (File.Exists(file)) Process.Start("explorer.exe", $"/select,\"{file}\"");
                else if (Directory.Exists(Path.GetDirectoryName(file))) Open(Path.GetDirectoryName(file));
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ HKCU\...\Run
    sealed class RunKeyAutostart : IAutostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public void Apply(bool on, string exe, string args)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key, true);
                if (on) k?.SetValue("QDM", $"\"{exe}\" {args}".TrimEnd());
                else k?.DeleteValue("QDM", false);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ Windows Task Scheduler (current user, no admin)
    /// <summary>Registered with an XML definition so dates and times do not depend on the Windows locale.</summary>
    sealed class TaskSchedulerJobs : IJobScheduler
    {
        const string Folder = @"QDM\";
        readonly string _temp; readonly Action<string> _log;
        public TaskSchedulerJobs(string temp, Action<string> log) { _temp = temp; _log = log; }

        public void Sync(IEnumerable<ScheduledJob> jobs, string exe)
        {
            foreach (var j in jobs)
            {
                try { if (j.Enabled) Register(j, exe); else Remove(j.Id); }
                catch (Exception ex) { _log?.Invoke("Task Scheduler sync " + j.Name + ": " + ex.Message); }
            }
        }

        public void Remove(string id) => Run($"/Delete /TN \"{Folder}Queue-{id}\" /F", quiet: true);

        void Register(ScheduledJob q, string exe)
        {
            var start = (q.Once ? q.OnceDate.Date : DateTime.Today) + q.StartTime;
            string trigger;
            if (q.Once) trigger = $"<TimeTrigger><StartBoundary>{start:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Enabled>true</Enabled></TimeTrigger>";
            else
            {
                var days = string.Concat(q.Days.Distinct().Select(d => $"<{d} />"));
                if (days.Length == 0) { Remove(q.Id); return; }
                trigger = $"<CalendarTrigger><StartBoundary>{start:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><DaysOfWeek>{days}</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger>";
            }
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>QDM: start queue {System.Security.SecurityElement.Escape(q.Name)}</Description></RegistrationInfo>
  <Triggers>{trigger}</Triggers>
  <Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>
  <Actions Context=""Author""><Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>/tray /startqueue:{q.Id}</Arguments></Exec></Actions>
</Task>";
            var tmp = Path.Combine(_temp, $"task-{q.Id}.xml");
            Directory.CreateDirectory(_temp);
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            try { Run($"/Create /TN \"{Folder}Queue-{q.Id}\" /XML \"{tmp}\" /F"); }
            finally { try { File.Delete(tmp); } catch { } }
        }

        void Run(string args, bool quiet = false)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi);
            var err = p.StandardError.ReadToEnd(); p.WaitForExit(15000);
            if (p.ExitCode != 0 && !quiet) _log?.Invoke("schtasks " + args.Split(' ')[0] + " failed: " + err.Trim());
        }
    }

    // ------------------------------------------------------------------ power
    sealed class WinPower : IPowerService
    {
        [DllImport("powrprof.dll", SetLastError = true)] static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;
        System.Threading.Thread _awake;
        volatile bool _awakeOn;

        public bool Supports(PowerKind kind) => true;

        public void Run(PowerKind kind)
        {
            switch (kind)
            {
                case PowerKind.Shutdown: Process.Start(new ProcessStartInfo("shutdown", "/s /f /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
                case PowerKind.LogOff: Process.Start(new ProcessStartInfo("shutdown", "/l /f") { CreateNoWindow = true, UseShellExecute = false }); break;
                // same calls WinForms' Application.SetSuspendState makes
                case PowerKind.Sleep: SetSuspendState(false, false, false); break;
                case PowerKind.Hibernate: SetSuspendState(true, false, false); break;
            }
        }

        /// <summary>SetThreadExecutionState is per thread, so one small thread holds the request while downloads run.</summary>
        public void KeepAwake(bool on)
        {
            if (on == _awakeOn) return;
            _awakeOn = on;
            if (!on) return;
            _awake = new System.Threading.Thread(() =>
            {
                SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
                while (_awakeOn) System.Threading.Thread.Sleep(1000);
                SetThreadExecutionState(ES_CONTINUOUS);
            }) { IsBackground = true, Name = "QDM keep-awake" };
            _awake.Start();
        }
    }

    // ------------------------------------------------------------------ WinINET proxy (Settings › Network › Proxy)
    sealed class WinInetProxy : ISystemProxy
    {
        public string SystemProxy()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                if (k == null) return null;
                if (Convert.ToInt32(k.GetValue("ProxyEnable", 0)) != 1) return null;
                return k.GetValue("ProxyServer") as string;
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ helpers (same builds as QDM 1.1)
    sealed class WinTools : IToolCatalog
    {
        public ToolInfo YtDlp { get; } = new() { FileName = "yt-dlp.exe", Url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe" };
        public ToolInfo Ffmpeg { get; } = new() { FileName = "ffmpeg.exe", Url = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip", Archive = "zip", Entries = new[] { "ffmpeg.exe", "ffprobe.exe" } };
        public ToolInfo Deno { get; } = new() { FileName = "deno.exe", Url = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip", Archive = "zip", Entries = new[] { "deno.exe" } };
        public void MakeExecutable(string file) { }
    }

    // ------------------------------------------------------------------ Windows Defender
    sealed class DefenderScanner : IAntivirus
    {
        public int ThreatExitCode => 2;   // MpCmdRun: 0 = no threat, 2 = threat found
        public string DefaultArgs(string file) => $"-Scan -ScanType 3 -File \"{file}\" -DisableRemediation";
        public string DefaultScanner()
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var p = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(p)) return p;
            var plat = @"C:\ProgramData\Microsoft\Windows Defender\Platform";
            try
            {
                if (Directory.Exists(plat))
                    return Directory.GetDirectories(plat).OrderByDescending(d => d).Select(d => Path.Combine(d, "MpCmdRun.exe")).FirstOrDefault(File.Exists);
            }
            catch { }
            return null;
        }
    }

    // ------------------------------------------------------------------ in-place update with the NSIS installer
    sealed class NsisUpdates : IUpdateInstaller
    {
        public bool CanSelfInstall => true;
        public string FileName(string version) => $"QDM-Setup-{version}.exe";
        public void Launch(string file) => new WinShell().Open(file, "/S /UPDATE");

        /// <summary>If the installer carries an Authenticode signature it must chain to a trusted root;
        /// an unsigned installer is accepted on the strength of the SHA-256 from the HTTPS feed.</summary>
        public bool VerifySignature(string file)
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            try { cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file)); }
            catch { return true; } // not signed
            using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
            chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.Online;
            return chain.Build(cert);
        }
    }
}
