using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// 1-click Bluetooth headset Connect / Disconnect via Windows <c>IKsControl</c> (<c>KSPROPSETID_BtAudio</c>)
    /// plus 1-click Hands-Free (HFP) to Stereo A2DP HD switch delegation.
    /// Degrades gracefully when an adapter does not expose the one-shot property.
    /// </summary>
    public sealed class BluetoothConnectionService
    {
        private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
        private const uint KSPROPERTY_ONESHOT_RECONNECT = 1;
        private const uint KSPROPERTY_ONESHOT_DISCONNECT = 2;
        private const uint KSPROPERTY_TYPE_GET = 0x00000001;
        private const uint CLSCTX_ALL = 0x17;

        public Task<bool> ConnectAsync(string deviceId) =>
            Task.Run(() => InvokeOneShotProperty(deviceId, KSPROPERTY_ONESHOT_RECONNECT));

        public Task<bool> DisconnectAsync(string deviceId) =>
            Task.Run(() => InvokeOneShotProperty(deviceId, KSPROPERTY_ONESHOT_DISCONNECT));

        public bool TrySwitchToStereoA2dp(IAudioDoctorService? doctor)
        {
            if (doctor == null) return false;
            try
            {
                var report = doctor.Scan();
                var btIssue = report.Issues.FirstOrDefault(i => i.Kind == AudioDoctorIssueKind.BluetoothHandsFreeMuffled);
                if (btIssue != null)
                {
                    return doctor.FixIssue(btIssue).Fixed;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return false;
        }

        private static bool InvokeOneShotProperty(string deviceId, uint propertyId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;

            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            object? topoObj = null;
            IConnector? connector = null;
            IConnector? connectedTo = null;
            IPart? part = null;
            IDeviceTopology? remoteTopo = null;
            IMMDevice? filterDevice = null;
            IKsControl? ksControl = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDevice(deviceId, out device) != 0 || device == null)
                    return false;

                Guid topoIid = typeof(IDeviceTopology).GUID;
                if (device.Activate(ref topoIid, CLSCTX_ALL, IntPtr.Zero, out topoObj) != 0 || topoObj is not IDeviceTopology topology)
                    return false;

                if (topology.GetConnector(0, out connector) != 0 || connector == null)
                    return false;

                if (connector.GetConnectedTo(out connectedTo) != 0 || connectedTo == null)
                    return false;

                part = connectedTo as IPart;
                if (part == null || part.GetTopologyObject(out remoteTopo) != 0 || remoteTopo == null)
                    return false;

                if (remoteTopo.GetDeviceId(out string filterId) != 0 || string.IsNullOrWhiteSpace(filterId))
                    return false;

                if (enumerator.GetDevice(filterId, out filterDevice) != 0 || filterDevice == null)
                    return false;

                Guid ksIid = typeof(IKsControl).GUID;
                if (filterDevice.Activate(ref ksIid, CLSCTX_ALL, IntPtr.Zero, out object ksObj) != 0 || ksObj is not IKsControl ks)
                    return false;
                ksControl = ks;

                var prop = new KSPROPERTY
                {
                    Set = KSPROPSETID_BtAudio,
                    Id = propertyId,
                    Flags = KSPROPERTY_TYPE_GET
                };

                int hr = ksControl.KsProperty(ref prop, (uint)Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _);
                return hr == 0;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
            finally
            {
                ComHelper.SafeRelease(ksControl);
                ComHelper.SafeRelease(filterDevice);
                ComHelper.SafeRelease(remoteTopo);
                ComHelper.SafeRelease(connectedTo);
                ComHelper.SafeRelease(connector);
                ComHelper.SafeRelease(topoObj);
                ComHelper.SafeRelease(device);
                ComHelper.SafeRelease(enumerator);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KSPROPERTY
        {
            public Guid Set;
            public uint Id;
            public uint Flags;
        }

        [ComImport]
        [Guid("28F54685-06FD-11D2-B27A-00A0C9223196")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsControl
        {
            [PreserveSig]
            int KsProperty(ref KSPROPERTY Property, uint PropertyLength, IntPtr PropertyData, uint DataLength, out uint BytesReturned);
        }

        [ComImport]
        [Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint pCount);
            [PreserveSig] int GetConnector(uint nIndex, out IConnector ppConnector);
            [PreserveSig] int GetSubunitCount(out uint pCount);
            [PreserveSig] int GetSubunit(uint nIndex, [MarshalAs(UnmanagedType.IUnknown)] out object ppSubunit);
            [PreserveSig] int GetPartById(uint nId, out IPart ppPart);
            [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
        }

        [ComImport]
        [Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            [PreserveSig] int GetType(out int pType);
            [PreserveSig] int GetDataFlow(out int pFlow);
            [PreserveSig] int ConnectTo(IConnector pConnectTo);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected(out bool pbConnected);
            [PreserveSig] int GetConnectedTo(out IConnector ppConTo);
        }

        [ComImport]
        [Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPart
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrName);
            [PreserveSig] int GetLocalId(out uint pnId);
            [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrGlobalId);
            [PreserveSig] int GetPartType(out int pPartType);
            [PreserveSig] int GetSubType(out Guid pSubType);
            [PreserveSig] int GetControlInterfaceCount(out uint pCount);
            [PreserveSig] int GetControlInterface(uint nIndex, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterfaceDesc);
            [PreserveSig] int EnumPartsIncoming([MarshalAs(UnmanagedType.IUnknown)] out object ppParts);
            [PreserveSig] int EnumPartsOutgoing([MarshalAs(UnmanagedType.IUnknown)] out object ppParts);
            [PreserveSig] int GetTopologyObject(out IDeviceTopology ppTopology);
        }
    }
}
