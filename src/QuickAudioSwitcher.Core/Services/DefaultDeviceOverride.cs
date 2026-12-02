using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services;

public sealed class DefaultDeviceOverride(IAudioDeviceService devices)
{
    private readonly Dictionary<(EDataFlow Flow, ERole Role), (string Before, string After)> _endpoints = [];

    public static string Resolve(IAudioDeviceService service, EDataFlow flow, string primary, string fallback)
    {
        if (string.IsNullOrWhiteSpace(fallback)) return primary;
        var active = service.GetActiveDevices(flow);
        if (active.Any(device => SameDevice(device.Id, primary))) return primary;
        return active.Any(device => SameDevice(device.Id, fallback)) ? fallback : primary;
    }

    public bool HasChanges => _endpoints.Values.Any(saved => !SameDevice(saved.Before, saved.After));

    public void Apply(EDataFlow flow, string target, bool includeCommunications, bool includeMultimedia = true)
    {
        if (string.IsNullOrWhiteSpace(target) || !IsAvailable(flow, target)) return;

        var roles = !includeMultimedia
            ? new[] { ERole.eConsole, ERole.eCommunications }
            : includeCommunications
            ? new[] { ERole.eMultimedia, ERole.eConsole, ERole.eCommunications }
            : new[] { ERole.eMultimedia, ERole.eConsole };

        foreach (var role in roles)
        {
            var previous = devices.GetDefaultDevice(flow, role)?.Id;
            if (previous != null) _endpoints[(flow, role)] = (previous, target);
        }

        if (flow == EDataFlow.eRender && includeMultimedia)
        {
            DeviceSwitch.SetOutput(devices, target, includeCommunications);
        }
        else if (flow == EDataFlow.eCapture && includeCommunications)
        {
            DeviceSwitch.SetInput(devices, target);
        }
        else
        {
            DeviceSwitch.SetRoleDirect(devices, target, includeMultimedia ? ERole.eMultimedia : ERole.eConsole);
            if (includeCommunications) DeviceSwitch.SetRoleDirect(devices, target, ERole.eCommunications);
        }
    }

    public void Restore(bool requireAllChanges = false)
    {
        if (requireAllChanges && _endpoints.Any(entry =>
            !SameDevice(entry.Value.Before, entry.Value.After) &&
            !CanRestore(entry.Key.Flow, entry.Key.Role, out _))) return;

        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            var console = devices.GetDefaultDevice(flow, ERole.eConsole)?.Id;
            if (CanRestore(flow, ERole.eMultimedia, out var media) && console != null &&
                IsAvailable(flow, console))
            {
                var keepConsole = CanRestore(flow, ERole.eConsole, out var oldConsole) ? oldConsole : console;
                DeviceSwitch.SetRoleDirect(devices, media, ERole.eMultimedia);
                if (!SameDevice(media, keepConsole)) DeviceSwitch.SetRoleDirect(devices, keepConsole, ERole.eConsole);
            }
            else if (CanRestore(flow, ERole.eConsole, out var oldConsole))
            {
                DeviceSwitch.SetRoleDirect(devices, oldConsole, ERole.eConsole);
            }

            if (CanRestore(flow, ERole.eCommunications, out var comms))
                DeviceSwitch.SetRoleDirect(devices, comms, ERole.eCommunications);
        }

        _endpoints.Clear();
    }

    private bool CanRestore(EDataFlow flow, ERole role, out string previous)
    {
        previous = string.Empty;
        if (!_endpoints.TryGetValue((flow, role), out var saved) || SameDevice(saved.Before, saved.After) ||
            !SameDevice(devices.GetDefaultDevice(flow, role)?.Id, saved.After) || !IsAvailable(flow, saved.Before))
            return false;

        previous = saved.Before;
        return true;
    }

    private bool IsAvailable(EDataFlow flow, string id) =>
        devices.GetActiveDevices(flow).Any(device => SameDevice(device.Id, id));

    private static bool SameDevice(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

}
