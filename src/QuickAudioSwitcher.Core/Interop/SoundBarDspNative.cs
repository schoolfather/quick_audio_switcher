using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace QuickAudioSwitcher.Core.Interop
{
    /// <summary>
    /// Low-level P/Invoke bindings to the zero-GC Rust native DSP library (<c>soundbar_dsp.dll</c>).
    /// Exports 10-band RBJ biquad EQ + FxSound macro controls and pure-Rust nnnoiseless (RNNoise) denoising.
    /// </summary>
    public static class SoundBarDspNative
    {
        public const int EqBandCount = 10;
        public const int DenoiseFrameSize = 480;
        public const string DllName = "soundbar_dsp";

        private static bool _resolverRegistered;
        private static readonly object ResolverLock = new();
        private static bool? _isAvailable;

        public static bool IsNativeAvailable
        {
            get
            {
                if (_isAvailable.HasValue) return _isAvailable.Value;
                EnsureResolver();
                try
                {
                    IntPtr ptr = sb_eq_create(48000, 2);
                    if (ptr != IntPtr.Zero)
                    {
                        sb_eq_destroy(ptr);
                        _isAvailable = true;
                        return true;
                    }
                }
                catch
                {
                    _isAvailable = false;
                }
                return false;
            }
        }

        public static void EnsureResolver()
        {
            lock (ResolverLock)
            {
                if (_resolverRegistered) return;
                _resolverRegistered = true;
                try
                {
                    NativeLibrary.SetDllImportResolver(typeof(SoundBarDspNative).Assembly, ResolveLibrary);
                }
                catch
                {
                    // Resolver already registered by host.
                }
            }
        }

        private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
                return IntPtr.Zero;

            string baseDir = AppContext.BaseDirectory;
            string direct = Path.Combine(baseDir, "soundbar_dsp.dll");
            if (File.Exists(direct) && NativeLibrary.TryLoad(direct, out IntPtr handle))
                return handle;

            // Walk upward during local unit testing / dev runs to locate native Cargo build output.
            string? dir = baseDir;
            for (int i = 0; i < 8 && dir != null; i++)
            {
                string[] candidates =
                [
                    Path.Combine(dir, "native", "soundbar_dsp", "target", "x86_64-pc-windows-msvc", "release", "soundbar_dsp.dll"),
                    Path.Combine(dir, "native", "soundbar_dsp", "target", "release", "soundbar_dsp.dll"),
                    Path.Combine(dir, "native", "soundbar_dsp", "target", "debug", "soundbar_dsp.dll")
                ];
                foreach (var candidate in candidates)
                {
                    if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out handle))
                        return handle;
                }
                dir = Path.GetDirectoryName(dir);
            }

            return IntPtr.Zero;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr sb_eq_create(uint sampleRate, uint channels);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void sb_eq_update_params(
            IntPtr state,
            [In] float[] bandsDb,
            float footstep,
            float clarity,
            float bass,
            float dynamicBoost,
            float preampDb);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void sb_eq_process_interleaved(
            IntPtr state,
            [In, Out] float[] buffer,
            nuint frames);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void sb_eq_destroy(IntPtr state);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr sb_denoise_create();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern float sb_denoise_process_frame_48k(
            IntPtr state,
            [In, Out] float[] frame480,
            float gateThreshold,
            out float vadProbOut);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void sb_denoise_destroy(IntPtr state);
    }
}
