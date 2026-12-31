using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed record MousePollingStats(int CurrentHz, int PeakHz, double AverageIntervalMs);

    public sealed record MouseSystemSnapshot(int Win32Speed1To20, int Notch1To11, bool EnhancePointerPrecision);

    /// <summary>
    /// Zero-driver Windows mouse configuration &amp; polling-rate estimator:
    /// - Reads/writes Windows Pointer Speed (1..20, notch 6/11 == 10 is 1:1 FPS standard)
    /// - Reads/writes Enhance Pointer Precision (Windows mouse acceleration)
    /// - Pure QPC polling-rate estimator (Hz) fed by WM_INPUT only while the Mouse/Home page is visible
    /// </summary>
    public sealed class MouseConfigService
    {
        private const uint SPI_GETMOUSE = 0x0003;
        private const uint SPI_SETMOUSE = 0x0004;
        private const uint SPI_GETMOUSESPEED = 0x0070;
        private const uint SPI_SETMOUSESPEED = 0x0071;
        private const uint SPIF_SENDCHANGE = 0x0002;

        // Standard Windows Control Panel 11-notch speed table (index 0 = 1/11, index 5 = 6/11 == 10)
        private static readonly int[] NotchTable = [1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20];

        private readonly long[] _ring = new long[128];
        private int _ringIndex;
        private int _ringCount;
        private int _peakHz;

        public static int Notch1To11ToWin32Speed(int notch)
        {
            int idx = Math.Clamp(notch, 1, 11) - 1;
            return NotchTable[idx];
        }

        public static int Win32SpeedToNotch1To11(int win32Speed)
        {
            int clamped = Math.Clamp(win32Speed, 1, 20);
            int bestNotch = 6;
            int bestDist = int.MaxValue;
            for (int i = 0; i < NotchTable.Length; i++)
            {
                int dist = Math.Abs(NotchTable[i] - clamped);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestNotch = i + 1;
                }
            }
            return bestNotch;
        }

        public static MousePollingStats EstimatePollingRateHz(ReadOnlySpan<long> qpcTimestamps, long qpcFrequency)
        {
            if (qpcTimestamps.Length < 2 || qpcFrequency <= 0)
            {
                return new MousePollingStats(0, 0, 0.0);
            }

            double totalMs = 0.0;
            int validIntervals = 0;
            int peakHz = 0;

            for (int i = 1; i < qpcTimestamps.Length; i++)
            {
                long delta = qpcTimestamps[i] - qpcTimestamps[i - 1];
                if (delta <= 0) continue;
                double ms = delta * 1000.0 / qpcFrequency;
                // Ignore idle gaps > 100 ms when the mouse paused moving
                if (ms > 100.0 || ms < 0.05) continue;

                totalMs += ms;
                validIntervals++;
                int instHz = (int)Math.Round(1000.0 / ms);
                if (instHz > peakHz) peakHz = instHz;
            }

            if (validIntervals == 0)
            {
                return new MousePollingStats(0, 0, 0.0);
            }

            double avgMs = totalMs / validIntervals;
            int avgHz = avgMs > 0 ? (int)Math.Round(1000.0 / avgMs) : 0;
            return new MousePollingStats(avgHz, Math.Max(avgHz, peakHz), Math.Round(avgMs, 2));
        }

        public void RecordInputTimestamp(long? timestamp = null)
        {
            long ts = timestamp ?? Stopwatch.GetTimestamp();
            _ring[_ringIndex] = ts;
            _ringIndex = (_ringIndex + 1) % _ring.Length;
            if (_ringCount < _ring.Length) _ringCount++;
        }

        public void ResetPollingStats()
        {
            _ringIndex = 0;
            _ringCount = 0;
            _peakHz = 0;
        }

        public MousePollingStats GetCurrentPollingStats()
        {
            if (_ringCount < 2) return new MousePollingStats(0, _peakHz, 0.0);
            Span<long> ordered = stackalloc long[_ringCount];
            int start = (_ringIndex - _ringCount + _ring.Length) % _ring.Length;
            for (int i = 0; i < _ringCount; i++)
            {
                ordered[i] = _ring[(start + i) % _ring.Length];
            }
            var stats = EstimatePollingRateHz(ordered, Stopwatch.Frequency);
            if (stats.PeakHz > _peakHz) _peakHz = stats.PeakHz;
            return stats with { PeakHz = _peakHz };
        }

        public MouseSystemSnapshot ReadSystemMouseSettings()
        {
            int speed = 10;
            bool epp = false;
            try
            {
                int currentSpeed = 0;
                if (SystemParametersInfoInt(SPI_GETMOUSESPEED, 0, ref currentSpeed, 0) && currentSpeed is >= 1 and <= 20)
                {
                    speed = currentSpeed;
                }

                int[] mouseParams = new int[3];
                if (SystemParametersInfoArr(SPI_GETMOUSE, 0, mouseParams, 0))
                {
                    epp = mouseParams[2] != 0;
                }
            }
            catch
            {
                // Non-interactive fallback.
            }

            return new MouseSystemSnapshot(speed, Win32SpeedToNotch1To11(speed), epp);
        }

        public bool SetWindowsPointerSpeed(int win32Speed1To20)
        {
            int clamped = Math.Clamp(win32Speed1To20, 1, 20);
            try
            {
                return SystemParametersInfoPtr(SPI_SETMOUSESPEED, 0, new IntPtr(clamped), SPIF_SENDCHANGE);
            }
            catch
            {
                return false;
            }
        }

        public bool SetEnhancePointerPrecision(bool enable)
        {
            try
            {
                int[] mouseParams = new int[3];
                if (!SystemParametersInfoArr(SPI_GETMOUSE, 0, mouseParams, 0))
                {
                    mouseParams = [6, 10, 1];
                }
                mouseParams[2] = enable ? 1 : 0;
                return SystemParametersInfoArr(SPI_SETMOUSE, 0, mouseParams, SPIF_SENDCHANGE);
            }
            catch
            {
                return false;
            }
        }

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        private static extern bool SystemParametersInfoInt(uint uiAction, uint uiParam, ref int pvParam, uint fWinIni);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        private static extern bool SystemParametersInfoPtr(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        private static extern bool SystemParametersInfoArr(uint uiAction, uint uiParam, [In, Out] int[] pvParam, uint fWinIni);
    }
}
