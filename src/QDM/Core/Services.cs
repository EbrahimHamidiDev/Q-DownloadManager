using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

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
                        App.Notify(Loc.T("Scheduler"), Loc.T("StartQueue") + ": " + q.Name);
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
                            App.Notify(Loc.T("Scheduler"), Loc.T("StopQueue") + ": " + q.Name);
                        }
                        m.NotifyQueues();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Mirrors each scheduled queue into Windows Task Scheduler (current user, no admin) so the queue still starts
    /// when QDM is closed: the task runs "QDM.exe /tray /startqueue:ID". Registered with an XML definition so dates
    /// and times do not depend on the Windows locale.
    /// </summary>
    public static class WinTasks
    {
        const string Folder = @"QDM\";
        static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "QDM.exe");

        public static void Sync(System.Collections.Generic.IEnumerable<DownloadQueue> queues)
        {
            var list = queues.ToList();
            _ = Task.Run(() =>
            {
                foreach (var q in list)
                {
                    try
                    {
                        if (q.ScheduleEnabled && q.RunWhenClosed && !(q.Once && q.OnceDate.Date + q.StartTime < DateTime.Now)) Register(q);
                        else Remove(q.Id);
                    }
                    catch (Exception ex) { Log.Error("Task Scheduler sync " + q.Name, ex); }
                }
            });
        }

        public static void RemoveNow(string id) => Run($"/Delete /TN \"{Folder}Queue-{id}\" /F", quiet: true);
        public static void Remove(string id) => Run($"/Delete /TN \"{Folder}Queue-{id}\" /F", quiet: true);

        static void Register(DownloadQueue q)
        {
            var start = (q.Once ? q.OnceDate.Date : DateTime.Today) + q.StartTime;
            string trigger;
            if (q.Once) trigger = $"<TimeTrigger><StartBoundary>{start:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Enabled>true</Enabled></TimeTrigger>";
            else
            {
                var days = string.Concat(q.EffectiveDays.Distinct().Select(d => $"<{d} />"));
                if (days.Length == 0) { Remove(q.Id); return; }
                trigger = $"<CalendarTrigger><StartBoundary>{start:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><DaysOfWeek>{days}</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger>";
            }
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>QDM: start queue {System.Security.SecurityElement.Escape(q.Name)}</Description></RegistrationInfo>
  <Triggers>{trigger}</Triggers>
  <Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>
  <Actions Context=""Author""><Exec><Command>{System.Security.SecurityElement.Escape(Exe)}</Command><Arguments>/tray /startqueue:{q.Id}</Arguments></Exec></Actions>
</Task>";
            var tmp = Path.Combine(Util.TempDir, $"task-{q.Id}.xml");
            Directory.CreateDirectory(Util.TempDir);
            File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
            try { Run($"/Create /TN \"{Folder}Queue-{q.Id}\" /XML \"{tmp}\" /F"); }
            finally { try { File.Delete(tmp); } catch { } }
        }

        static void Run(string args, bool quiet = false)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi);
            var err = p.StandardError.ReadToEnd(); p.WaitForExit(15000);
            if (p.ExitCode != 0 && !quiet) Log.Warn("schtasks " + args.Split(' ')[0] + " failed: " + err.Trim());
        }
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
                if (a == PostAction.Exit) { App.ExitApp(); return; }
                var dlg = new Views.CountdownWindow(a);
                dlg.Show();
            });
        }

        public static void Execute(PostAction a)
        {
            try
            {
                DownloadManager.Instance?.Save();
                switch (a)
                {
                    case PostAction.Shutdown: Process.Start(new ProcessStartInfo("shutdown", "/s /f /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
                    case PostAction.LogOff: Process.Start(new ProcessStartInfo("shutdown", "/l /f") { CreateNoWindow = true, UseShellExecute = false }); break;
                    case PostAction.Sleep: System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false); break;
                    case PostAction.Hibernate: System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Hibernate, false, false); break;
                    case PostAction.Exit: App.ExitApp(); break;
                }
            }
            catch { }
        }
    }

    // ============================================================== Antivirus
    public static class AntivirusScanner
    {
        public static string DefenderPath()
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

        public static async Task<(bool clean, string msg)> ScanAsync(string file)
        {
            var s = App.Settings;
            string exe, args;
            if (s.UseDefender || string.IsNullOrWhiteSpace(s.AntivirusPath))
            {
                exe = DefenderPath();
                args = $"-Scan -ScanType 3 -File \"{file}\" -DisableRemediation";
            }
            else
            {
                exe = s.AntivirusPath;
                args = (s.AntivirusArgs ?? "\"[FILE]\"").Replace("[FILE]", file);
            }
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return (true, Loc.T("AvFail"));
            try
            {
                var psi = new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi);
                var outTask = p.StandardOutput.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                await p.WaitForExitAsync(cts.Token);
                var output = await outTask;
                // MpCmdRun: 0 = no threat, 2 = threat found
                if (p.ExitCode == 2 || output.Contains("found", StringComparison.OrdinalIgnoreCase) && output.Contains("threat", StringComparison.OrdinalIgnoreCase) && !output.Contains("no threats", StringComparison.OrdinalIgnoreCase))
                    return (false, Loc.T("AvThreat"));
                return (true, Loc.T("AvClean"));
            }
            catch (Exception ex) { return (true, Loc.T("AvFail") + ": " + ex.Message); }
        }
    }

    // ============================================================== Updater
    public class UpdateInfo { public string version { get; set; } public string url { get; set; } public string notes { get; set; } public string sha256 { get; set; } }

    public static class Updater
    {
        public static Version Current => typeof(Updater).Assembly.GetName().Version;

        public static async Task<UpdateInfo> CheckAsync()
        {
            var client = Net.Client(App.Settings);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var json = await client.GetStringAsync(App.Settings.UpdateUrl, cts.Token);
            var info = JsonSerializer.Deserialize<UpdateInfo>(json);
            App.Settings.LastUpdateCheck = DateTime.Now;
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
                App.Notify(Loc.T("UpdateFail").Replace("{0}", ""), Loc.T("UpdateBadHash"), true);
                return;
            }
            var item = new DownloadItem
            {
                Url = info.url,
                FileName = $"QDM-Setup-{info.version}.exe",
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
                    try { ok = DownloadManager.VerifyHash(d.FullPath, info.sha256) && SignatureOk(d.FullPath); } catch (Exception ex) { Log.Error("Update verify", ex); }
                    DownloadManager.Ui(() =>
                    {
                        if (!ok)
                        {
                            try { File.Delete(d.FullPath); } catch { }
                            Log.Warn("Update file failed SHA-256/signature check and was deleted");
                            App.Notify(Loc.T("UpdateFail").Replace("{0}", ""), Loc.T("UpdateBadHash"), true);
                            return;
                        }
                        Log.Info("Installing update " + info.version);
                        Util.OpenShell(d.FullPath, "/S /UPDATE");
                        App.ExitApp();
                    });
                });
            }
            DownloadManager.Instance.ItemCompleted += Done;
            DownloadManager.Instance.Add(item, true);
        }

        /// <summary>If the installer carries an Authenticode signature it must chain to a trusted root;
        /// an unsigned installer is accepted on the strength of the SHA-256 from the HTTPS feed.</summary>
        static bool SignatureOk(string file)
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            try { cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file)); }
            catch { return true; } // not signed
            using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
            chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.Online;
            return chain.Build(cert);
        }

        public static async Task AutoCheckAsync()
        {
            if (!App.Settings.AutoCheckUpdates || (DateTime.Now - App.Settings.LastUpdateCheck).TotalHours < 24) return;
            try
            {
                await Task.Delay(15000);
                var u = await CheckAsync();
                if (u != null)
                    DownloadManager.Ui(() =>
                    {
                        if (Views.Dialog.Confirm(Loc.F("UpdateAvailable", u.version) + (string.IsNullOrEmpty(u.notes) ? "" : "\n\n" + u.notes)))
                            Install(u);
                    });
            }
            catch { }
        }
    }

    // ============================================================== Startup registration
    public static class StartupReg
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static void Apply(bool on)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key, true);
                if (on) k?.SetValue("QDM", $"\"{Environment.ProcessPath}\" /tray");
                else k?.DeleteValue("QDM", false);
            }
            catch { }
        }
    }
}
