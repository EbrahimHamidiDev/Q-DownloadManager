using System;
using Avalonia.Threading;
using QDM.Core;

namespace QDM.Desktop
{
    /// <summary>QDM.Core's way onto the Avalonia UI thread.</summary>
    sealed class AvaloniaDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

        public void Post(Action a, UiPriority priority = UiPriority.Normal)
        {
            var p = priority switch { UiPriority.Idle => DispatcherPriority.ApplicationIdle, UiPriority.DataBind => DispatcherPriority.Default, _ => DispatcherPriority.Normal };
            Dispatcher.UIThread.Post(a, p);
        }

        public IDisposable StartTimer(TimeSpan interval, Action tick)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            t.Tick += (_, _) => tick();
            t.Start();
            return new Stopper(t);
        }

        sealed class Stopper : IDisposable
        {
            readonly DispatcherTimer _t;
            public Stopper(DispatcherTimer t) => _t = t;
            public void Dispose() => _t.Stop();
        }
    }
}
