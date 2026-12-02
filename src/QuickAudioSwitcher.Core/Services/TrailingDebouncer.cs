using System;
using System.Threading;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Coalesces rapid bursts of events with a quiet period AND a guaranteed max-latency ceiling
    /// so continuous event storms still flush periodically and always fire one final trailing invocation.
    /// </summary>
    public sealed class TrailingDebouncer : IDisposable
    {
        private readonly Action _callback;
        private readonly int _quietPeriodMs;
        private readonly int _maxLatencyMs;
        private readonly object _lock = new();
        private readonly Timer _timer;
        private long _firstPendingTick;
        private bool _pending;
        private bool _disposed;

        public TrailingDebouncer(Action callback, int quietPeriodMs = 150, int maxLatencyMs = 400)
        {
            _callback = callback ?? throw new ArgumentNullException(nameof(callback));
            _quietPeriodMs = Math.Max(1, quietPeriodMs);
            _maxLatencyMs = Math.Max(_quietPeriodMs, maxLatencyMs);
            _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Trigger()
        {
            lock (_lock)
            {
                if (_disposed) return;

                long now = Environment.TickCount64;
                if (!_pending)
                {
                    _pending = true;
                    _firstPendingTick = now;
                    _timer.Change(_quietPeriodMs, Timeout.Infinite);
                }
                else
                {
                    long elapsed = now - _firstPendingTick;
                    long remainingMax = _maxLatencyMs - elapsed;
                    int delay = remainingMax <= 0 ? 0 : (int)Math.Min(_quietPeriodMs, remainingMax);
                    _timer.Change(delay, Timeout.Infinite);
                }
            }
        }

        public void Cancel()
        {
            lock (_lock)
            {
                _pending = false;
                if (!_disposed)
                {
                    _timer.Change(Timeout.Infinite, Timeout.Infinite);
                }
            }
        }

        private void OnTimer(object? state)
        {
            lock (_lock)
            {
                if (_disposed || !_pending) return;
                _pending = false;
            }

            try
            {
                _callback();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[TrailingDebouncer] Callback failed", ex);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _pending = false;
            }
            _timer.Dispose();
        }
    }
}
