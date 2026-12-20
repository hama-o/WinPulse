using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Network;

public record NetworkLinkHealth(
    string InterfaceType,
    string LinkSpeedText,
    int? WifiSignalPercent,
    bool IsDegraded,
    string WarningReason
)
{
    public string ToShortString() => WifiSignalPercent.HasValue
        ? $"Wi-Fi:{WifiSignalPercent}% ({LinkSpeedText})"
        : $"{InterfaceType}:{LinkSpeedText}";
}

public static class NetworkHealthMonitor
{
    private const int WlanIntfOpcodeCurrentConnection = 7;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] dot11Bssid;
        public int dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_ATTRIBUTES
    {
        public int isState;
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strProfileName;
        public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int OpCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, out int pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    public static NetworkLinkHealth CheckActiveLink()
    {
        var activeNic = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .OrderByDescending(n => n.Speed)
            .FirstOrDefault();

        if (activeNic == null)
            return new NetworkLinkHealth("Offline", "0Mbps", null, true, "No active network adapter");

        string typeName = activeNic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
        double mbps = activeNic.Speed / 1_000_000.0;
        string speedText = mbps >= 1000 ? $"{mbps / 1000.0:F1}Gbps" : $"{mbps:F0}Mbps";

        int? wifiSignal = typeName == "Wi-Fi" ? GetWifiSignalQuality() : null;

        bool degraded = false;
        string reason = "";

        if (wifiSignal.HasValue && wifiSignal.Value < 50)
        {
            degraded = true;
            reason = $"Weak Wi-Fi signal ({wifiSignal.Value}%)";
        }
        else if (typeName == "Ethernet" && mbps > 0 && mbps < 100)
        {
            degraded = true;
            reason = $"Degraded Ethernet cable/link ({speedText})";
        }

        return new NetworkLinkHealth(typeName, speedText, wifiSignal, degraded, reason);
    }

    private static int? GetWifiSignalQuality()
    {
        IntPtr handle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return null;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr) != 0) return null;

            int count = Marshal.ReadInt32(listPtr);
            IntPtr itemPtr = IntPtr.Add(listPtr, 8);
            int itemSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                itemPtr = IntPtr.Add(itemPtr, itemSize);

                if (info.isState == 1) // wlan_interface_state_connected
                {
                    var guid = info.InterfaceGuid;
                    if (WlanQueryInterface(handle, ref guid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero, out _, out IntPtr dataPtr, out _) == 0)
                    {
                        try
                        {
                            var conn = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(dataPtr);
                            return (int)conn.wlanAssociationAttributes.wlanSignalQuality;
                        }
                        finally { WlanFreeMemory(dataPtr); }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
        return null;
    }
}
