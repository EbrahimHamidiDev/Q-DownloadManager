using System;
using Avalonia;
using Avalonia.Media;

namespace QDM.Desktop
{
    static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // a second launch (browser "qdm:" link, autostart, scheduled queue) hands its arguments to the running copy
            // --selftest: start normally, check the main window is up, then exit 0 (CI checks every package this way)
            if (Array.Exists(args, a => a == "--selftest"))
            {
                args = Array.FindAll(args, a => a != "--selftest");
                new System.Threading.Thread(() =>
                {
                    System.Threading.Thread.Sleep(12000);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        bool ok = App.MainWin != null;
                        Console.WriteLine(ok ? "QDM selftest OK" : "QDM selftest FAILED: no main window");
                        Environment.Exit(ok ? 0 : 2);
                    });
                }) { IsBackground = true }.Start();
                try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown); }
                catch (Exception ex) { Console.WriteLine("QDM selftest FAILED: " + ex); return 1; }
            }
            if (!SingleInstance.TryBecomeFirst(args)) return 0;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }

        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace()
            // Inter for Latin text and digits, Vazirmatn for Persian, everywhere (popups and tray menus included), like the Windows app
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "avares://QDM/Assets/Fonts#Inter",
                FontFallbacks = new[] { new FontFallback { FontFamily = new Avalonia.Media.FontFamily("avares://QDM/Assets/Fonts#Vazirmatn") } }
            });
    }
}
