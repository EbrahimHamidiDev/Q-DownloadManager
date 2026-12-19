using System;
using System.IO;
using System.Threading;
using QDM.Core;

// Headless engine test: settings in a temp folder, a real download, exit code 0 on success.
var url = args.Length > 0 ? args[0] : "https://proof.ovh.net/files/1Mb.dat";
var dir = Path.Combine(Path.GetTempPath(), "qdm-smoke-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(dir);
if (!OperatingSystem.IsWindows()) CoreHost.Platform = QDM.Platform.Unix.UnixPlatform.Create(dir, Console.WriteLine);
CoreHost.Settings = new AppSettings { DefaultFolder = dir, DefaultConnections = 4, BrowserIntegration = false, ShowCompleteDialog = false };
CoreHost.Settings.Categories = AppSettings.CategoryDefaults();
var done = new ManualResetEventSlim();
var m = new DownloadManager();
DownloadItem item = null;
m.ItemCompleted += i => { if (i == item) done.Set(); };
m.ItemFailed += i => { if (i == item) { Console.WriteLine("FAILED: " + i.Error); done.Set(); } };
item = m.Add(new DownloadItem { Url = url, SaveFolder = dir }, true);
Console.WriteLine($"Platform: {CoreHost.Platform?.Id ?? "none"}  Data: {Util.DataDir}");
var t0 = DateTime.Now;
while (!done.Wait(1000))
{
    Console.WriteLine($"  {item.Status} {item.Progress:0.0}% {Util.FormatSize(item.Speed)}/s conns={item.ActiveConnections}");
    if ((DateTime.Now - t0).TotalSeconds > 120) { Console.WriteLine("TIMEOUT"); return 2; }
}
var ok = item.Status == DownloadStatus.Completed && File.Exists(item.FullPath) && (item.TotalSize <= 0 || new FileInfo(item.FullPath).Length == item.TotalSize);
var (_, _, sha) = DownloadManager.ComputeHashes(item.FullPath);
Console.WriteLine($"{(ok ? "OK" : "BAD")}: {item.FileName} {new FileInfo(item.FullPath).Length} bytes sha256={sha}");
m.Shutdown();
try { Directory.Delete(dir, true); } catch { }
return ok ? 0 : 1;
