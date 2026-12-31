using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed partial class AudioDeviceService
    {
        /// <summary>Ref-counted peak monitoring: wakes BackgroundPeakLoop when count > 0 and releases COM meters when count == 0 (C-1/H-2).</summary>
        public void StartEndpointPeakMonitoring(string deviceId)
        {
            if (_disposed || string.IsNullOrEmpty(deviceId)) return;
            int deviceCount = _peakConsumerCounts.AddOrUpdate(deviceId, 1, (_, c) => c + 1);
            int total = Interlocked.Increment(ref _totalPeakConsumers);
            if (total > 0)
            {
                _peakActiveSignal.Set();
            }
            if (deviceCount == 1 && !_endpointMeters.ContainsKey(deviceId))
            {
                _readChannel.Writer.TryWrite((() => EnsureMeterRegistered(deviceId), null));
            }
        }

        public void StopEndpointPeakMonitoring(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            bool decremented = false;
            int remaining = _peakConsumerCounts.AddOrUpdate(
                deviceId,
                0,
                (_, c) =>
                {
                    if (c > 0)
                    {
                        decremented = true;
                        return c - 1;
                    }
                    return 0;
                });
            if (remaining <= 0)
            {
                _peakConsumerCounts.TryRemove(deviceId, out _);
                _peakCache.TryRemove(deviceId, out _);
                if (_endpointMeters.TryRemove(deviceId, out var meter))
                {
                    Interlocked.Increment(ref _metersVersion);
                    _commandChannel.Writer.TryWrite(() => ComHelper.SafeRelease(meter));
                }
            }

            if (decremented && Interlocked.Decrement(ref _totalPeakConsumers) <= 0)
            {
                Interlocked.Exchange(ref _totalPeakConsumers, 0);
                try { _peakActiveSignal.Reset(); } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Zero-alloc batch read of cached endpoint peak levels matching <paramref name="deviceIds"/> into <paramref name="peaks"/>.</summary>
        public int CopyPeakSnapshot(IReadOnlyList<string> deviceIds, Span<float> peaks)
        {
            if (deviceIds == null || peaks.IsEmpty) return 0;
            int count = Math.Min(deviceIds.Count, peaks.Length);
            for (int i = 0; i < count; i++)
            {
                string id = deviceIds[i];
                peaks[i] = !string.IsNullOrEmpty(id) && _peakCache.TryGetValue(id, out float peak) ? peak : 0f;
            }
            return count;
        }


        /// <summary>
        /// Live peak level (0..1) of an endpoint from its IAudioMeterInformation. Reads on STA return cached value
        /// instantly (O(1)) without blocking the UI thread on COM calls.
        /// </summary>
        public float GetDevicePeak(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return 0f;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                if (_totalPeakConsumers > 0 && !_endpointMeters.ContainsKey(deviceId))
                {
                    _readChannel.Writer.TryWrite((() => EnsureMeterRegistered(deviceId), null));
                }
                return _peakCache.TryGetValue(deviceId, out var peak) ? peak : 0f;
            }
            return GetDevicePeakDirect(deviceId);
        }

        private float GetDevicePeakDirect(string deviceId)
        {
            try
            {
                if (!_endpointMeters.TryGetValue(deviceId, out var meter))
                {
                    var enumerator = EnsureEnumerator();
                    if (enumerator == null || enumerator.GetDevice(deviceId, out var device) != 0 || device == null) return 0f;
                    try
                    {
                        Guid iid = typeof(IAudioMeterInformation).GUID;
                        int hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object meterObj);
                        if (!AudioHResults.IsSuccess(hr) || meterObj is not IAudioMeterInformation activated) return 0f;
                        if (_endpointMeters.TryAdd(deviceId, activated))
                        {
                            Interlocked.Increment(ref _metersVersion);
                            meter = activated;
                        }
                        else
                        {
                            // Race loss: release the duplicate COM RCW immediately (H-2)
                            ComHelper.SafeRelease(activated);
                            if (!_endpointMeters.TryGetValue(deviceId, out meter)) return 0f;
                        }
                    }
                    finally
                    {
                        ComHelper.SafeRelease(device);
                    }
                }

                return meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0f;
            }
            catch (Exception ex)
            {
                if (_endpointMeters.TryRemove(deviceId, out var stale))
                {
                    Interlocked.Increment(ref _metersVersion);
                    ComHelper.SafeRelease(stale);
                }
                _peakCache.TryRemove(deviceId, out _);
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return 0f;
            }
        }

        private void EnsureMeterRegistered(string deviceId)
        {
            if (_disposed || string.IsNullOrEmpty(deviceId) || _endpointMeters.ContainsKey(deviceId)) return;
            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator == null || enumerator.GetDevice(deviceId, out var device) != 0 || device == null) return;
                try
                {
                    Guid iid = typeof(IAudioMeterInformation).GUID;
                    int hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object meterObj);
                    if (AudioHResults.IsSuccess(hr) && meterObj is IAudioMeterInformation activated)
                    {
                        if (_endpointMeters.TryAdd(deviceId, activated))
                        {
                            Interlocked.Increment(ref _metersVersion);
                        }
                        else
                        {
                            ComHelper.SafeRelease(activated);
                        }
                    }
                }
                finally
                {
                    ComHelper.SafeRelease(device);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private async Task BackgroundPeakLoop()
        {
            var ct = _globalCts.Token;
            var meterSnapshot = new List<KeyValuePair<string, IAudioMeterInformation>>(8);
            int seenMetersVersion = -1;

            while (!ct.IsCancellationRequested && !_disposed)
            {
                try
                {
                    // Sleep with 0% CPU when no UI/service has active peak monitoring (C-1)
                    _peakActiveSignal.Wait(ct);

                    await Task.Delay(33, ct).ConfigureAwait(false); // ~30fps only while active
                    if (ct.IsCancellationRequested || _disposed || Volatile.Read(ref _totalPeakConsumers) <= 0)
                        continue;

                    int currentVersion = Volatile.Read(ref _metersVersion);
                    if (currentVersion != seenMetersVersion)
                    {
                        meterSnapshot.Clear();
                        foreach (var entry in _endpointMeters)
                        {
                            meterSnapshot.Add(entry);
                        }
                        seenMetersVersion = currentVersion;
                    }

                    for (int i = 0; i < meterSnapshot.Count; i++)
                    {
                        if (ct.IsCancellationRequested || _disposed) break;
                        var kvp = meterSnapshot[i];
                        try
                        {
                            if (kvp.Value.GetPeakValue(out float peak) == 0)
                                _peakCache[kvp.Key] = Math.Clamp(peak, 0f, 1f);
                        }
                        catch
                        {
                            _peakCache.TryRemove(kvp.Key, out _);
                            if (_endpointMeters.TryRemove(kvp.Key, out var stale))
                            {
                                Interlocked.Increment(ref _metersVersion);
                                ComHelper.SafeRelease(stale);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private async Task BackgroundCommandLoop()
        {
            var ct = _globalCts.Token;
            try
            {
                while (await _commandChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_commandChannel.Reader.TryRead(out var work))
                    {
                        if (ct.IsCancellationRequested) return;
                        try
                        {
                            work();
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private async Task BackgroundReadLoop()
        {
            var ct = _globalCts.Token;
            try
            {
                while (await _readChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_readChannel.Reader.TryRead(out var item))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            item.OnDropped?.Invoke();
                            return;
                        }
                        try
                        {
                            item.Work();
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

    }
}
