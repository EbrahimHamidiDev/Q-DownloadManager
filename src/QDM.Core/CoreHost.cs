using System;
using System.Threading.Tasks;
using QDM.Platform;

namespace QDM.Core
{
    /// <summary>Order of UI work, highest first (maps to WPF / Avalonia dispatcher priorities).</summary>
    public enum UiPriority { Normal, DataBind, Idle }

    /// <summary>How the engine reaches the UI thread. WPF and Avalonia each supply one.</summary>
    public interface IUiDispatcher
    {
        bool CheckAccess();
        /// <summary>Runs on the UI thread later.</summary>
        void Post(Action a, UiPriority priority = UiPriority.Normal);
        /// <summary>Repeating timer on the UI thread at background priority. Dispose to stop.</summary>
        IDisposable StartTimer(TimeSpan interval, Action tick);
    }

    /// <summary>
    /// The connection between the shared engine and the app that hosts it. The app fills these in at startup,
    /// before creating the DownloadManager. Everything has a safe default so the engine also runs headless (tests).
    /// </summary>
    public static class CoreHost
    {
        public static AppSettings Settings { get; set; } = new AppSettings();
        public static IPlatform Platform { get; set; }
        public static IUiDispatcher Ui { get; set; } = new ImmediateDispatcher();

        /// <summary>Show a notification (toast / system notification). title, message, isError, onClick, item.</summary>
        public static Action<string, string, bool, Action, DownloadItem> NotifyHandler { get; set; }
        public static Action ExitHandler { get; set; }
        public static Action ShowMainHandler { get; set; }
        /// <summary>Yes / No question on the UI thread.</summary>
        public static Func<string, string, Task<bool>> ConfirmHandler { get; set; }
        /// <summary>Show the "shutting down in 60 s" countdown for an after-download action; the UI then calls PowerActions.Execute.</summary>
        public static Action<PostAction> PowerCountdownHandler { get; set; }
        /// <summary>The UI's brush (or colour) for a file category; used by list templates.</summary>
        public static Func<string, object> CategoryBrush { get; set; }

        public static void Notify(string title, string msg, bool error = false, Action onClick = null, DownloadItem item = null)
        {
            var h = NotifyHandler;
            if (h == null) { Log.Info("Notify: " + title + " - " + msg); return; }
            h(title, msg, error, onClick, item);
        }

        public static void ExitApp() => ExitHandler?.Invoke();
        public static void ShowMain() => ShowMainHandler?.Invoke();
        public static Task<bool> ConfirmAsync(string msg, string title = null) => ConfirmHandler?.Invoke(msg, title) ?? Task.FromResult(false);

        /// <summary>The running program, used for autostart and scheduled queue starts.</summary>
        public static string ExePath => Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "QDM.exe" : "QDM");

        sealed class ImmediateDispatcher : IUiDispatcher
        {
            public bool CheckAccess() => true;
            public void Post(Action a, UiPriority priority = UiPriority.Normal) => a();
            public IDisposable StartTimer(TimeSpan interval, Action tick) => new System.Threading.Timer(_ => tick(), null, interval, interval);
        }
    }
}
