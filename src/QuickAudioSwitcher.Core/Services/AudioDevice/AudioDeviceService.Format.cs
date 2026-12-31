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
        /// <summary>Lazy read of PKEY_AudioEngine_DeviceFormat (WAVEFORMATEX/EXTENSIBLE) via _readChannel, cached per device (F-3).</summary>
        public async Task<AudioFormatInfo?> GetDeviceFormatAsync(string deviceId, CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrWhiteSpace(deviceId))
                return null;

            if (_formatCache.TryGetValue(deviceId, out var cached))
                return cached;

            var tcs = new TaskCompletionSource<AudioFormatInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            CancellationTokenRegistration disposeReg = default;
            try
            {
                disposeReg = _globalCts.Token.Register(() => tcs.TrySetResult(null));
            }
            catch (ObjectDisposedException)
            {
                return null;
            }

            using (disposeReg)
            {
                bool written = _readChannel.Writer.TryWrite((() =>
                {
                    if (ct.IsCancellationRequested || _disposed)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }

                    try
                    {
                        var parsed = ReadDeviceFormatDirect(deviceId);
                        _formatCache[deviceId] = parsed;
                        tcs.TrySetResult(parsed);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                        tcs.TrySetResult(null);
                    }
                }, () => tcs.TrySetResult(null)));

                if (!written)
                    return null;

                return await tcs.Task.ConfigureAwait(false);
            }
        }

        private AudioFormatInfo? ReadDeviceFormatDirect(string deviceId)
        {
            var enumerator = EnsureEnumerator();
            if (enumerator == null) return null;

            IMMDevice? device = null;
            IPropertyStore? store = null;
            try
            {
                if (enumerator.GetDevice(deviceId, out device) != 0 || device == null) return null;
                if (device.OpenPropertyStore(StorageAccessMode.STGM_READ, out store) != 0 || store == null) return null;

                PROPERTYKEY key = PropertyKeys.PKEY_AudioEngine_DeviceFormat;
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    try
                    {
                        byte[]? blob = pv.GetBlob();
                        if (blob != null)
                        {
                            return AudioFormatParser.ParseWaveFormatEx(blob);
                        }
                    }
                    finally
                    {
                        Ole32.PropVariantClear(ref pv);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            finally
            {
                ComHelper.SafeRelease(ref store);
                ComHelper.SafeRelease(ref device);
            }

            return null;
        }
    }
}
