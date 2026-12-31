using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed record ControllerSnapshot(
        bool IsConnected,
        int UserIndex,
        string Name,
        int? BatteryPercent,
        float LeftX,
        float LeftY,
        float RightX,
        float RightY,
        float LeftTrigger,
        float RightTrigger,
        ushort Buttons);

    public sealed record DriftCheckReport(
        int SampleCount,
        float LeftOffsetPercent,
        float RightOffsetPercent,
        float LeftJitterPercent,
        float RightJitterPercent,
        int RecommendedLeftDeadzonePercent,
        int RecommendedRightDeadzonePercent,
        bool IsHealthy);

    public enum GamepadChordAction
    {
        VolumeUp,
        VolumeDown,
        ToggleMicMute,
        CycleOutput
    }

    /// <summary>
    /// Zero-driver XInput controller diagnostics service (live L/R analog stick position, battery,
    /// 3-second hands-off drift check, and optional Pro chord shortcuts). Uses 0% CPU when idle.
    /// </summary>
    public sealed class ControllerDiagnosticsService : IDisposable
    {
        private const int ERROR_SUCCESS = 0;
        private const ushort XINPUT_GAMEPAD_DPAD_UP = 0x0001;
        private const ushort XINPUT_GAMEPAD_DPAD_DOWN = 0x0002;
        private const ushort XINPUT_GAMEPAD_BACK = 0x0020;
        private const ushort XINPUT_GAMEPAD_X = 0x4000;
        private const ushort XINPUT_GAMEPAD_Y = 0x8000;

        private const byte BATTERY_DEVTYPE_GAMEPAD = 0x00;
        private const byte BATTERY_LEVEL_EMPTY = 0;
        private const byte BATTERY_LEVEL_LOW = 1;
        private const byte BATTERY_LEVEL_MEDIUM = 2;
        private const byte BATTERY_LEVEL_FULL = 3;

        private readonly object _lock = new();
        private Timer? _chordTimer;
        private ushort _lastButtons;
        private bool _disposed;

        public event EventHandler<GamepadChordAction>? ChordTriggered;

        public static DriftCheckReport AnalyzeStickDriftSamples(IReadOnlyList<(float LX, float LY, float RX, float RY)> samples)
        {
            if (samples == null || samples.Count == 0)
            {
                return new DriftCheckReport(0, 0f, 0f, 0f, 0f, 5, 5, true);
            }

            double sumLx = 0, sumLy = 0, sumRx = 0, sumRy = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                sumLx += samples[i].LX;
                sumLy += samples[i].LY;
                sumRx += samples[i].RX;
                sumRy += samples[i].RY;
            }

            double meanLx = sumLx / samples.Count;
            double meanLy = sumLy / samples.Count;
            double meanRx = sumRx / samples.Count;
            double meanRy = sumRy / samples.Count;

            double leftOffset = Math.Sqrt(meanLx * meanLx + meanLy * meanLy) * 100.0;
            double rightOffset = Math.Sqrt(meanRx * meanRx + meanRy * meanRy) * 100.0;

            double maxLeftJitter = 0, maxRightJitter = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                double lj = Math.Sqrt(Math.Pow(samples[i].LX - meanLx, 2) + Math.Pow(samples[i].LY - meanLy, 2)) * 100.0;
                double rj = Math.Sqrt(Math.Pow(samples[i].RX - meanRx, 2) + Math.Pow(samples[i].RY - meanRy, 2)) * 100.0;
                if (lj > maxLeftJitter) maxLeftJitter = lj;
                if (rj > maxRightJitter) maxRightJitter = rj;
            }

            int recLeft = Math.Clamp((int)Math.Ceiling(leftOffset + maxLeftJitter + 3.0), 4, 30);
            int recRight = Math.Clamp((int)Math.Ceiling(rightOffset + maxRightJitter + 3.0), 4, 30);
            bool healthy = leftOffset < 4.0 && rightOffset < 4.0;

            return new DriftCheckReport(
                samples.Count,
                (float)Math.Round(leftOffset, 2),
                (float)Math.Round(rightOffset, 2),
                (float)Math.Round(maxLeftJitter, 2),
                (float)Math.Round(maxRightJitter, 2),
                recLeft,
                recRight,
                healthy);
        }

        public ControllerSnapshot GetSnapshot()
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (XInputGetState(i, out var state) == ERROR_SUCCESS)
                    {
                        int? battery = TryReadBatteryPercent(i);
                        return new ControllerSnapshot(
                            IsConnected: true,
                            UserIndex: i,
                            Name: $"Xbox / XInput Controller #{i + 1}",
                            BatteryPercent: battery,
                            LeftX: NormalizeThumb(state.Gamepad.sThumbLX),
                            LeftY: -NormalizeThumb(state.Gamepad.sThumbLY),
                            RightX: NormalizeThumb(state.Gamepad.sThumbRX),
                            RightY: -NormalizeThumb(state.Gamepad.sThumbRY),
                            LeftTrigger: state.Gamepad.bLeftTrigger / 255f,
                            RightTrigger: state.Gamepad.bRightTrigger / 255f,
                            Buttons: state.Gamepad.wButtons);
                    }
                }
                catch (DllNotFoundException)
                {
                    break;
                }
                catch
                {
                    // Continue scanning next slot.
                }
            }

            return new ControllerSnapshot(false, -1, "", null, 0f, 0f, 0f, 0f, 0f, 0f, 0);
        }

        public async Task<DriftCheckReport?> RunDriftCheckAsync(int durationMs = 1500, CancellationToken ct = default)
        {
            int clampedMs = Math.Clamp(durationMs, 300, 5000);
            var samples = new List<(float, float, float, float)>(clampedMs / 16);
            var started = Environment.TickCount64;

            while (Environment.TickCount64 - started < clampedMs)
            {
                ct.ThrowIfCancellationRequested();
                var snap = GetSnapshot();
                if (!snap.IsConnected)
                {
                    return null;
                }
                samples.Add((snap.LeftX, snap.LeftY, snap.RightX, snap.RightY));
                await Task.Delay(16, ct).ConfigureAwait(false);
            }

            return AnalyzeStickDriftSamples(samples);
        }

        public void SetChordMonitoringEnabled(bool enabled)
        {
            lock (_lock)
            {
                if (_disposed) return;
                if (enabled && _chordTimer == null)
                {
                    _lastButtons = 0;
                    _chordTimer = new Timer(_ => PollChords(), null, 50, 50);
                }
                else if (!enabled && _chordTimer != null)
                {
                    _chordTimer.Dispose();
                    _chordTimer = null;
                    _lastButtons = 0;
                }
            }
        }

        private void PollChords()
        {
            var snap = GetSnapshot();
            if (!snap.IsConnected)
            {
                _lastButtons = 0;
                return;
            }

            ushort b = snap.Buttons;
            ushort rising = (ushort)(b & ~_lastButtons);
            _lastButtons = b;

            if ((b & XINPUT_GAMEPAD_BACK) == 0 || rising == 0) return;

            if ((rising & XINPUT_GAMEPAD_DPAD_UP) != 0) ChordTriggered?.Invoke(this, GamepadChordAction.VolumeUp);
            else if ((rising & XINPUT_GAMEPAD_DPAD_DOWN) != 0) ChordTriggered?.Invoke(this, GamepadChordAction.VolumeDown);
            else if ((rising & XINPUT_GAMEPAD_X) != 0) ChordTriggered?.Invoke(this, GamepadChordAction.ToggleMicMute);
            else if ((rising & XINPUT_GAMEPAD_Y) != 0) ChordTriggered?.Invoke(this, GamepadChordAction.CycleOutput);
        }

        private static float NormalizeThumb(short value) =>
            Math.Clamp(value / 32767f, -1f, 1f);

        private static int? TryReadBatteryPercent(int userIndex)
        {
            try
            {
                if (XInputGetBatteryInformation(userIndex, BATTERY_DEVTYPE_GAMEPAD, out var info) == ERROR_SUCCESS)
                {
                    return info.BatteryLevel switch
                    {
                        BATTERY_LEVEL_EMPTY => 10,
                        BATTERY_LEVEL_LOW => 30,
                        BATTERY_LEVEL_MEDIUM => 65,
                        BATTERY_LEVEL_FULL => 95,
                        _ => null
                    };
                }
            }
            catch
            {
                // Optional API.
            }
            return null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _chordTimer?.Dispose();
                _chordTimer = null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_GAMEPAD
        {
            public ushort wButtons;
            public byte bLeftTrigger;
            public byte bRightTrigger;
            public short sThumbLX;
            public short sThumbLY;
            public short sThumbRX;
            public short sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public XINPUT_GAMEPAD Gamepad;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_BATTERY_INFORMATION
        {
            public byte BatteryType;
            public byte BatteryLevel;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
        private static extern int XInputGetBatteryInformation(int dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInformation);
    }
}
