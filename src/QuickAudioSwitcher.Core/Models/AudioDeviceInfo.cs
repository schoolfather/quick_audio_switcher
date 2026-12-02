using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Models
{
    public record AudioDeviceInfo(
        string Id,
        string Name,
        string DisplayName,
        EDataFlow DataFlow,
        DeviceState State,
        bool IsDefaultConsole,
        bool IsDefaultCommunications,
        float MasterVolume,
        bool IsMuted,
        bool IsHidden,
        string? CustomAlias,
        string? CustomIcon,
        bool IsBluetooth = false,
        string? InstanceId = null,
        int? BatteryLevelPercent = null,
        string? InterfaceName = null,
        string? DeviceDescription = null
    );
}
