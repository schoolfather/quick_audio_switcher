using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Shared debounced/coalesced background writer: rapid updates for the same key overwrite earlier
    /// values and flush on a single background timer so slider drags never flood COM or disk.
    /// </summary>
    public sealed class CoalescedBackgroundWriter<TKey, TValue> : IDisposable where TKey : notnull
    {
        private readonly Action<TKey, TValue> _writer;
        private readonly int _debounceMs;
        private readonly ConcurrentDictionary<TKey, TValue> _pending;
        private readonly Timer _timer;
        private readonly object _flushLock = new();
        private int _scheduled;
        private bool _disposed;

        public CoalescedBackgroundWriter(Action<TKey, TValue> writer, int debounceMs = 16, IEqualityComparer<TKey>? comparer = null)
        {
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            _debounceMs = Math.Max(1, debounceMs);
            _pending = comparer != null
                ? new ConcurrentDictionary<TKey, TValue>(comparer)
                : new ConcurrentDictionary<TKey, TValue>();
            _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Enqueue(TKey key, TValue value)
        {
            if (_disposed) return;
            _pending[key] = value;
            if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            {
                try
                {
                    _timer.Change(_debounceMs, Timeout.Infinite);
                }
                catch (ObjectDisposedException) { }
            }
        }

        public void Flush()
        {
            Interlocked.Exchange(ref _scheduled, 0);
            if (_disposed && _pending.IsEmpty) return;

            lock (_flushLock)
            {
                foreach (var key in _pending.Keys)
                {
                    if (_pending.TryRemove(key, out var value))
                    {
                        try
                        {
                            _writer(key, value);
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.Instance.LogSwallowed(ex);
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            Flush();
            _timer.Dispose();
        }
    }
}
