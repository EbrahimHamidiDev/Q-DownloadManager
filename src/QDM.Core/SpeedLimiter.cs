using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace QDM.Core
{
    /// <summary>Token-bucket rate limiter, thread-safe, shared by many connections.</summary>
    public class SpeedLimiter
    {
        private readonly object _lock = new();
        private double _tokens;
        private long _lastTicks = Stopwatch.GetTimestamp();
        public long BytesPerSecond { get; set; } // 0 = unlimited

        public async Task WaitAsync(int bytes, CancellationToken ct)
        {
            while (true)
            {
                long bps = BytesPerSecond;
                if (bps <= 0) return;
                int delayMs;
                lock (_lock)
                {
                    long now = Stopwatch.GetTimestamp();
                    double elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
                    _lastTicks = now;
                    _tokens = Math.Min(bps, _tokens + elapsed * bps); // burst up to 1 second
                    if (_tokens >= bytes || _tokens >= bps) { _tokens -= bytes; return; }
                    double need = bytes - _tokens;
                    delayMs = (int)Math.Clamp(need * 1000.0 / bps, 5, 500);
                }
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Limits the total amount downloaded in a rolling window (e.g. 2 GB every 24 hours).</summary>
    public static class QuotaManager
    {
        private static readonly object L = new();
        public static AppSettings S => CoreHost.Settings;

        public static void RollWindow()
        {
            lock (L)
            {
                if (DateTime.Now - S.QuotaWindowStart >= TimeSpan.FromHours(Math.Max(1, S.QuotaHours)))
                {
                    S.QuotaWindowStart = DateTime.Now;
                    S.QuotaUsedBytes = 0;
                }
            }
        }

        public static void Add(long bytes) { lock (L) S.QuotaUsedBytes += bytes; }

        public static bool Exceeded
        {
            get
            {
                if (!S.QuotaEnabled) return false;
                RollWindow();
                return S.QuotaUsedBytes >= S.QuotaMB * 1024L * 1024L;
            }
        }

        public static void Reset() { lock (L) { S.QuotaUsedBytes = 0; S.QuotaWindowStart = DateTime.Now; } }
    }
}
