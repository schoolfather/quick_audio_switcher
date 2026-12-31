using System;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    public enum StartupActivationState
    {
        Disabled,
        Enabled,
        DisabledByUser,
        DisabledByPolicy,
        EnabledByPolicy
    }

    public interface IStartupService
    {
        bool IsStartWithWindowsEnabled();
        void SetStartWithWindows(bool enable);
        Task<StartupActivationState> GetStateAsync() =>
            Task.FromResult(IsStartWithWindowsEnabled() ? StartupActivationState.Enabled : StartupActivationState.Disabled);
        Task<StartupActivationState> RequestEnableAsync()
        {
            SetStartWithWindows(true);
            return Task.FromResult(IsStartWithWindowsEnabled() ? StartupActivationState.Enabled : StartupActivationState.Disabled);
        }
        Task DisableAsync()
        {
            SetStartWithWindows(false);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// MSIX-aware Start-with-Windows service (H-11, L-4). Packaged (Store) builds use the manifest StartupTask only;
    /// unpackaged developer builds fall back to HKCU\...\Run.
    /// </summary>
    public class MsixAwareStartupService : IStartupService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "QuickAudioSwitcher";
        private const string StartupTaskId = "QuickAudioSwitcherStartup";

        public async Task<StartupActivationState> GetStateAsync()
        {
            try
            {
                if (StoreLicenseService.IsRunningPackaged())
                {
                    var task = await global::Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId);
                    return MapState(task.State);
                }

                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(AppName) != null ? StartupActivationState.Enabled : StartupActivationState.Disabled;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] GetStateAsync failed", ex);
                return StartupActivationState.Disabled;
            }
        }

        public async Task<StartupActivationState> RequestEnableAsync()
        {
            try
            {
                if (StoreLicenseService.IsRunningPackaged())
                {
                    var task = await global::Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId);
                    if (task.State == global::Windows.ApplicationModel.StartupTaskState.Disabled)
                    {
                        var next = await task.RequestEnableAsync();
                        DiagnosticLogger.Instance.LogInfo($"[Startup] RequestEnableAsync -> {next}");
                        return MapState(next);
                    }
                    return MapState(task.State);
                }

                SetRunKey(true);
                return StartupActivationState.Enabled;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] RequestEnableAsync failed", ex);
                return StartupActivationState.Disabled;
            }
        }

        public async Task DisableAsync()
        {
            try
            {
                if (StoreLicenseService.IsRunningPackaged())
                {
                    var task = await global::Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId);
                    if (task.State == global::Windows.ApplicationModel.StartupTaskState.Enabled)
                    {
                        task.Disable();
                    }
                    return;
                }

                SetRunKey(false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] DisableAsync failed", ex);
            }
        }

        public bool IsStartWithWindowsEnabled()
        {
            try
            {
                if (StoreLicenseService.IsRunningPackaged())
                {
                    var task = global::Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId).AsTask().GetAwaiter().GetResult();
                    return task.State is global::Windows.ApplicationModel.StartupTaskState.Enabled
                                      or global::Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
                }

                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(AppName) != null;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] IsStartWithWindowsEnabled failed", ex);
                return false;
            }
        }

        public void SetStartWithWindows(bool enable)
        {
            if (StoreLicenseService.IsRunningPackaged())
            {
                _ = enable ? (Task)RequestEnableAsync() : DisableAsync();
                return;
            }

            SetRunKey(enable);
        }

        private static void SetRunKey(bool enable)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key == null) return;
                if (enable)
                {
                    key.SetValue(AppName, $"\"{Environment.ProcessPath ?? ""}\" --minimized");
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] Run key update failed", ex);
            }
        }

        private static StartupActivationState MapState(global::Windows.ApplicationModel.StartupTaskState state) => state switch
        {
            global::Windows.ApplicationModel.StartupTaskState.Enabled => StartupActivationState.Enabled,
            global::Windows.ApplicationModel.StartupTaskState.EnabledByPolicy => StartupActivationState.EnabledByPolicy,
            global::Windows.ApplicationModel.StartupTaskState.DisabledByUser => StartupActivationState.DisabledByUser,
            global::Windows.ApplicationModel.StartupTaskState.DisabledByPolicy => StartupActivationState.DisabledByPolicy,
            _ => StartupActivationState.Disabled,
        };
    }
}
