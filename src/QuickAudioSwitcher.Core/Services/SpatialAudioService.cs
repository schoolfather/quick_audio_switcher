using System;
using System.Diagnostics;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    public interface ISpatialAudioService
    {
        bool IsSpatialAudioEnabled { get; }
        string CurrentFormatName { get; }
        bool ToggleSpatialAudio(string? deviceId = null);
        void SetSpatialAudioState(bool enabled, string? formatName = null);
        event EventHandler<bool>? SpatialAudioChanged;
    }

    public class SpatialAudioService : ISpatialAudioService
    {
        private const string SpatialRegistryRoot = @"Software\Microsoft\Multimedia\Audio\SpatialAudio";
        private bool _isSpatialAudioEnabled;
        private string _currentFormatName = "Windows Sonic for Headphones";
        private readonly object _lock = new();

        public event EventHandler<bool>? SpatialAudioChanged;

        public bool IsSpatialAudioEnabled
        {
            get
            {
                lock (_lock)
                {
                    return _isSpatialAudioEnabled;
                }
            }
        }

        public string CurrentFormatName
        {
            get
            {
                lock (_lock)
                {
                    return _currentFormatName;
                }
            }
        }

        public SpatialAudioService()
        {
            RefreshFromRegistry();
        }

        public bool ToggleSpatialAudio(string? deviceId = null)
        {
            bool newState;
            lock (_lock)
            {
                _isSpatialAudioEnabled = !_isSpatialAudioEnabled;
                newState = _isSpatialAudioEnabled;
            }

            try
            {
                SpatialAudioChanged?.Invoke(this, newState);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SpatialAudioService] SpatialAudioChanged subscriber error: {ex.Message}");
            }
            return newState;
        }

        public void SetSpatialAudioState(bool enabled, string? formatName = null)
        {
            lock (_lock)
            {
                if (_isSpatialAudioEnabled == enabled && (formatName == null || _currentFormatName == formatName))
                {
                    return;
                }

                _isSpatialAudioEnabled = enabled;
                if (!string.IsNullOrWhiteSpace(formatName))
                {
                    _currentFormatName = formatName;
                }
            }

            try
            {
                SpatialAudioChanged?.Invoke(this, enabled);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SpatialAudioService] SpatialAudioChanged subscriber error: {ex.Message}");
            }
        }

        private void RefreshFromRegistry()
        {
            try
            {
                // Read-only status query: never mutates HKCU\...\SpatialAudio (which is registry-virtualized in MSIX).
                using var key = Registry.CurrentUser.OpenSubKey(SpatialRegistryRoot, writable: false);
                if (key != null)
                {
                    object? val = key.GetValue("Enabled");
                    if (val is int intVal)
                    {
                        _isSpatialAudioEnabled = (intVal == 1);
                    }

                    object? fmt = key.GetValue("FormatName");
                    if (fmt is string strFmt && !string.IsNullOrWhiteSpace(strFmt))
                    {
                        _currentFormatName = strFmt;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SpatialAudioService] RefreshFromRegistry: {ex.Message}");
            }
        }
    }
}
