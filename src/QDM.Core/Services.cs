using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QDM.Platform;

namespace QDM.Core
{
    // ============================================================== Scheduler
    public static class Scheduler
    {
        public static void Check(DownloadManager m)
        {
            var now = DateTime.Now;
            foreach (var q in m.Queues.ToList())
            {
                if (q.ScheduleEnabled && q.RunsOn(now))
                {
                    var start = now.Date + q.StartTime;
                    if (!q.Running && now >= start && now < start.AddMinutes(1) && q.LastStartFired < start)
                    {
                        q.LastStartFired = now;
                        m.StartQueue(q);
                        CoreHost.Notify(Loc.T("Scheduler"), Loc.T("StartQueue") + ": " + q.Name);
                        if (q.Repeat == QueueRepeat.Once) q.ScheduleEnabled = false;
                        m.NotifyQueues();
                    }
                }
                // auto stop is its own switch: it stops the queue at that time every day, however it was started
                if (q.StopEnabled)
                {
                    var stop = now.Date + q.StopTime;
                    if (now >= stop && now < stop.AddMinutes(1) && q.LastStopFired < stop)
                    {
                        q.LastStopFired = now;
                        if (q.Running)
                        {
                            m.StopQueue(q);
                            CoreHost.Notify(Loc.T("Scheduler"), Loc.T("StopQueue") + ": " + q.Name);
                        }
                        m.NotifyQueues();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Mirrors each scheduled queue into the operating system's scheduler (Windows Task Scheduler, a systemd user
    /// timer on Linux, a LaunchAgent on macOS) so the queue still starts when QDM is closed: it runs
    /// "QDM /tray /startqueue:ID".
    /// </summary>
    public static class SystemTasks
    {
        public static void Sync(System.Collections.Generic.IEnumerable<DownloadQueue> queues)
        {
            var jobs = CoreHost.Platform?.Jobs;
            if (jobs == null) return;
            var list = queues.Select(q => new ScheduledJob
            {
                Id = q.Id, Name = q.Name, Once = q.Once, OnceDate = q.OnceDate, StartTime = q.StartTime,
                Days = q.EffectiveDays.Distinct().ToList(),
                Enabled = q.ScheduleEnabled && q.RunWhenClosed && !(q.Once && q.OnceDate.Date + q.StartTime < DateTime.Now)
            }).ToList();
            var exe = CoreHost.ExePath;
            _ = Task.Run(() =>
            {
                try { jobs.Sync(list, exe); }
                catch (Exception ex) { Log.Error("System scheduler sync", ex); }
            });
        }

        public static void RemoveNow(string id) { try { CoreHost.Platform?.Jobs.Remove(id); } catch { } }
    }

    // ============================================================== Power actions
    public static class PowerActions
    {
        public static void Run(PostAction a)
        {
            if (a == PostAction.None) return;
            DownloadManager.Ui(() =>
            {
                if (DownloadManager.Instance != null && !DownloadManager.Instance.IsIdle) return;
                Log.Info("After-download action: " + a);
                if (a == PostAction.Exit) { CoreHost.ExitApp(); return; }
                if (CoreHost.PowerCountdownHandler != null) CoreHost.PowerCountdownHandler(a);
                else Execute(a);
            });
        }

        /// <summary>Actions this system can do (the after-download menus only offer these).</summary>
        public static bool Supported(PostAction a) => a switch
        {
            PostAction.Shutdown => CoreHost.Platform?.Power.Supports(PowerKind.Shutdown) ?? false,
            PostAction.LogOff => CoreHost.Platform?.Power.Supports(PowerKind.LogOff) ?? false,
            PostAction.Sleep => CoreHost.Platform?.Power.Supports(PowerKind.Sleep) ?? false,
            PostAction.Hibernate => CoreHost.Platform?.Power.Supports(PowerKind.Hibernate) ?? false,
            _ => true
        };

        public static void Execute(PostAction a)
        {
            try
            {
                DownloadManager.Instance?.Save();
                var p = CoreHost.Platform?.Power;
                switch (a)
                {
                    case PostAction.Shutdown: p?.Run(PowerKind.Shutdown); break;
                    case PostAction.LogOff: p?.Run(PowerKind.LogOff); break;
                    case PostAction.Sleep: p?.Run(PowerKind.Sleep); break;
                    case PostAction.Hibernate: p?.Run(PowerKind.Hibernate); break;
                    case PostAction.Exit: CoreHost.ExitApp(); break;
                }
            }
            catch (Exception ex) { Log.Error("After-download action " + a, ex); }
        }
    }

    // ============================================================== Antivirus
    public static class AntivirusScanner
    {
        /// <summary>The system's own scanner: Windows Defender (MpCmdRun) or clamscan on Linux / macOS.</summary>
        public static string DefenderPath() => CoreHost.Platform?.Antivirus.DefaultScanner();

        public static async Task<(bool clean, string msg)> ScanAsync(string file)
        {
            var s = CoreHost.Settings;
            var av = CoreHost.Platform?.Antivirus;
            string exe, args;
            bool builtIn = s.UseDefender || string.IsNullOrWhiteSpace(s.AntivirusPath);
            if (builtIn)
            {
                exe = av?.DefaultScanner();
                args = av?.DefaultArgs(file);
            }
            else
            {
                exe = s.AntivirusPath;
                args = (s.AntivirusArgs ?? "\"[FILE]\"").Replace("[FILE]", file);
            }
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return (true, Loc.T("AvFail"));
            try
            {
                var psi = new ProcessStartInfo(exe, args ?? "") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi);
                var outTask = p.StandardOutput.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                await p.WaitForExitAsync(cts.Token);
                var output = await outTask;
                // MpCmdRun: 0 = no threat, 2 = threat found; clamscan: 0 = clean, 1 = virus found
                int threat = builtIn ? av?.ThreatExitCode ?? 2 : 2;
                if (p.ExitCode == threat || output.Contains("found", StringComparison.OrdinalIgnoreCase) && output.Contains("threat", StringComparison.OrdinalIgnoreCase) && !output.Contains("no threats", StringComparison.OrdinalIgnoreCase))
                    return (false, Loc.T("AvThreat"));
                return (true, Loc.T("AvClean"));
            }
            catch (Exception ex) { return (true, Loc.T("AvFail") + ": " + ex.Message); }
        }
    }

    // ============================================================== Updater
    public class UpdateInfo
    {
        public string version { get; set; } public string url { get; set; } public string notes { get; set; } public string sha256 { get; set; }
        /// <summary>Optional: release page shown on systems that cannot install the Windows update in place (Linux, macOS).</summary>
        public string page { get; set; }
    }

    public static class Updater
    {
        /// <summary>The app\'s version (QDM.exe / QDM.Desktop), not this library\'s.</summary>
        public static Version Current => (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(Updater).Assembly).GetName().Version;

        public static async Task<UpdateInfo> CheckAsync()
        {
            var client = Net.Client(CoreHost.Settings);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var json = await client.GetStringAsync(CoreHost.Settings.UpdateUrl, cts.Token);
            var info = JsonSerializer.Deserialize<UpdateInfo>(json);
            CoreHost.Settings.LastUpdateCheck = DateTime.Now;
            if (info != null && Version.TryParse(info.version, out var v) && v > Current) return info;
            return null;
        }

        /// <summary>Downloads the new installer through QDM itself and runs it silently.</summary>
        public static void Install(UpdateInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.url) || !info.url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(info.sha256) || info.sha256.Trim().Length != 64)
            {
                Log.Warn("Update refused: feed has no https url or no SHA-256");
                CoreHost.Notify(Loc.T("UpdateFail").Replace("{0}", ""), Loc.T("UpdateBadHash"), true);
                return;
            }
            var up = CoreHost.Platform?.Updates;
            if (up == null || !up.CanSelfInstall)
            {
                // Linux / macOS: the feed's file is the Windows installer. Point to the release page instead.
                if (!string.IsNullOrWhiteSpace(info.page) && info.page.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) CoreHost.Platform?.Shell.Open(info.page);
                else CoreHost.Notify(Loc.F("UpdateAvailable", info.version), info.notes ?? "");
                return;
            }
            var item = new DownloadItem
            {
                Url = info.url,
                FileName = up.FileName(info.version),
                SaveFolder = Util.TempDir,
                Category = "Programs",
                Overwrite = true,
                Description = "QDM update"
            };
            void Done(DownloadItem d)
            {
                if (d != item) return;
                DownloadManager.Instance.ItemCompleted -= Done;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    bool ok = false;
                    try { ok = DownloadManager.VerifyHash(d.FullPath, info.sha256) && up.VerifySignature(d.FullPath); } catch (Exception ex) { Log.Error("Update verify", ex); }
                    DownloadManager.Ui(() =>
                    {
                        if (!ok)
                        {
                            try { File.Delete(d.FullPath); } catch { }
                            Log.Warn("Update file failed SHA-256/signature check and was deleted");
                            CoreHost.Notify(Loc.T("UpdateFail").Replace("{0}", ""), Loc.T("UpdateBadHash"), true);
                            return;
                        }
                        Log.Info("Installing update " + info.version);
                        up.Launch(d.FullPath);
                        CoreHost.ExitApp();
                    });
                });
            }
            DownloadManager.Instance.ItemCompleted += Done;
            DownloadManager.Instance.Add(item, true);
        }

        public static async Task AutoCheckAsync()
        {
            if (!CoreHost.Settings.AutoCheckUpdates || (DateTime.Now - CoreHost.Settings.LastUpdateCheck).TotalHours < 24) return;
            try
            {
                await Task.Delay(15000);
                var u = await CheckAsync();
                if (u != null)
                    DownloadManager.Ui(async () =>
                    {
                        if (await CoreHost.ConfirmAsync(Loc.F("UpdateAvailable", u.version) + (string.IsNullOrEmpty(u.notes) ? "" : "\n\n" + u.notes)))
                            Install(u);
                    });
            }
            catch { }
        }
    }

    // ============================================================== Start with the system
    public static class Autostart
    {
        public static void Apply(bool on)
        {
            try { CoreHost.Platform?.Autostart.Apply(on, CoreHost.ExePath, "/tray"); }
            catch (Exception ex) { Log.Warn("Autostart: " + ex.Message); }
        }
    }
}
