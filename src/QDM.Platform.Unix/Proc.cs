using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace QDM.Platform.Unix
{
    /// <summary>Runs a system program with arguments passed one by one (no shell, no quoting problems).</summary>
    static class Proc
    {
        public static (int code, string output) Run(string exe, IEnumerable<string> args, string stdin = null, int timeoutMs = 15000)
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin != null };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (stdin != null) { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
                var o = p.StandardOutput.ReadToEndAsync();
                var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, ""); }
                return (p.ExitCode, o.Result + e.Result);
            }
            catch (Exception ex) { return (-1, ex.Message); }
        }

        /// <summary>Starts a program and does not wait (opening files, folders, web pages).</summary>
        public static void Start(string exe, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
            }
            catch { }
        }

        public static string Which(string name)
        {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = Path.Combine(d, name);
                if (File.Exists(f)) return f;
            }
            foreach (var d in new[] { "/usr/bin", "/bin", "/usr/local/bin", "/opt/homebrew/bin", "/usr/sbin" })
            {
                var f = Path.Combine(d, name);
                if (File.Exists(f)) return f;
            }
            return null;
        }

        public static void ChmodX(string file)
        {
            try { File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute); } catch { }
        }
    }
}
