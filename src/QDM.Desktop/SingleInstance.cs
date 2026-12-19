using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Desktop
{
    /// <summary>One QDM per user. Same scheme as Windows (mutex + pipe); on Linux / macOS .NET backs the pipe with a Unix socket.</summary>
    static class SingleInstance
    {
        const string PipeName = "QDM_SingleInstance_Pipe";
        static Mutex _mutex;
        static FileStream _lock;

        public static bool TryBecomeFirst(string[] args)
        {
            bool first;
            try
            {
                // a lock file works across processes on every Unix; the named mutex is only process-wide there
                var dir = QDM.Core.Util.DataDir; Directory.CreateDirectory(dir);
                _lock = new FileStream(Path.Combine(dir, ".instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                first = true;
            }
            catch (IOException) { first = false; }
            catch { _mutex = new Mutex(true, "QDM_SingleInstance_Mutex", out first); }
            if (first) return true;
            return !Send(args);
        }

        static bool Send(string[] args)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                c.Connect(2000);
                var data = Encoding.UTF8.GetBytes(string.Join("\n", args.Length == 0 ? new[] { "/show" } : args));
                c.Write(data, 0, data.Length);
                return true;
            }
            catch { return false; }
        }

        public static void Listen(Action<string[]> onArgs, Func<bool> exiting)
        {
            Task.Run(async () =>
            {
                while (!exiting())
                {
                    try
                    {
                        using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await s.WaitForConnectionAsync();
                        using var r = new StreamReader(s, Encoding.UTF8);
                        var a = (await r.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                        onArgs(a);
                    }
                    catch { await Task.Delay(500); }
                }
            });
        }
    }
}
