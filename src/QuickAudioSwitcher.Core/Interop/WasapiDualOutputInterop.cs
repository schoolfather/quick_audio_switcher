using System;
using System.Runtime.InteropServices;

namespace QuickAudioSwitcher.Core.Interop
{
    /// <summary>
    /// Internal WASAPI COM interfaces, wave format structs, constants, and MMCSS P/Invokes
    /// for shared-mode loopback dual-output rendering.
    /// Reuses IMMDeviceEnumerator / IMMDevice / PropertyKeys from <see cref="WasapiInterfaces"/>.
    /// </summary>
    internal static class WasapiDualOutputInterop
    {
        public const int AUDCLNT_SHAREMODE_SHARED = 0;

        public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        public const uint AUDCLNT_STREAMFLAGS_NOPERSIST = 0x00080000;
        public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
        public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;

        public const uint AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY = 0x1;
        public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        public const uint AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR = 0x4;

        public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        public const int AUDCLNT_E_BUFFER_TOO_LARGE = unchecked((int)0x88890006);
        public const int AUDCLNT_E_BUFFER_SIZE_ERROR = unchecked((int)0x88890016);
        public const int AUDCLNT_E_RESOURCES_INVALIDATED = unchecked((int)0x88890026);

        public const ushort WAVE_FORMAT_PCM = 1;
        public const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
        public const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

        public static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00AA00389B71");
        public static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");

        public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        public static readonly Guid IID_IAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
        public static readonly Guid IID_IAudioClock = new("CD63314F-3FBA-4a1b-812C-EF96358728E7");

        [DllImport("avrt.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

        [DllImport("avrt.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

        public static IntPtr TryEnableProAudioPriority(out uint taskIndex)
        {
            taskIndex = 0;
            try
            {
                return AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static void RevertMmThreadPriority(IntPtr avrtHandle)
        {
            if (avrtHandle == IntPtr.Zero) return;
            try
            {
                AvRevertMmThreadCharacteristics(avrtHandle);
            }
            catch
            {
                // Best effort thread priority cleanup.
            }
        }

        public static bool IsDeviceInvalidated(int hr) =>
            hr == AUDCLNT_E_DEVICE_INVALIDATED ||
            hr == AUDCLNT_E_RESOURCES_INVALIDATED ||
            AudioHResults.IsDeviceInvalidated(hr);

        public static bool TryClassifyFormat(IntPtr fmtPtr, out WAVEFORMATEX fmt, out DualOutputSampleFormat sampleFormat)
        {
            fmt = default;
            sampleFormat = DualOutputSampleFormat.Unsupported;
            if (fmtPtr == IntPtr.Zero) return false;

            fmt = Marshal.PtrToStructure<WAVEFORMATEX>(fmtPtr);
            if (fmt.nChannels == 0 || fmt.nSamplesPerSec == 0 || fmt.nBlockAlign == 0)
            {
                return false;
            }

            if (fmt.wFormatTag == WAVE_FORMAT_IEEE_FLOAT && fmt.wBitsPerSample == 32)
            {
                sampleFormat = DualOutputSampleFormat.Float32;
                return true;
            }

            if (fmt.wFormatTag == WAVE_FORMAT_PCM)
            {
                sampleFormat = fmt.wBitsPerSample switch
                {
                    16 => DualOutputSampleFormat.Int16,
                    24 => DualOutputSampleFormat.Int24,
                    32 => DualOutputSampleFormat.Int32,
                    _ => DualOutputSampleFormat.Unsupported
                };
                return sampleFormat != DualOutputSampleFormat.Unsupported;
            }

            if (fmt.wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt.cbSize >= 22)
            {
                var ext = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(fmtPtr);
                if (ext.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT && fmt.wBitsPerSample == 32)
                {
                    sampleFormat = DualOutputSampleFormat.Float32;
                    return true;
                }
                if (ext.SubFormat == KSDATAFORMAT_SUBTYPE_PCM)
                {
                    sampleFormat = fmt.wBitsPerSample switch
                    {
                        16 => DualOutputSampleFormat.Int16,
                        24 => DualOutputSampleFormat.Int24,
                        32 => DualOutputSampleFormat.Int32,
                        _ => DualOutputSampleFormat.Unsupported
                    };
                    return sampleFormat != DualOutputSampleFormat.Unsupported;
                }
            }

            return false;
        }
    }

    internal enum DualOutputSampleFormat
    {
        Unsupported = 0,
        Float32 = 1,
        Int16 = 2,
        Int24 = 3,
        Int32 = 4
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            int shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint pNumBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long phnsLatency);

        [PreserveSig]
        int GetCurrentPadding(out uint pNumPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr ppData,
            out uint pNumFramesToRead,
            out uint pdwFlags,
            out ulong pu64DevicePosition,
            out ulong pu64QPCPosition);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport]
    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig]
        int GetBuffer(uint numFramesRequested, out IntPtr ppData);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesWritten, uint dwFlags);
    }

    [ComImport]
    [Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClock
    {
        [PreserveSig]
        int GetFrequency(out ulong pu64Frequency);

        [PreserveSig]
        int GetPosition(out ulong pu64Position, out ulong pu64QPCPosition);

        [PreserveSig]
        int GetCharacteristics(out uint pdwCharacteristics);
    }
}
