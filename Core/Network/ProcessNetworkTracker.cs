using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Network;

public record EndpointProbeResult(
    string IpAddress,
    int Port,
    long? IcmpPingMs,
    long? TcpConnectMs,
    bool IsReachable
);

public static class ProcessNetworkTracker
{
    private const int AF_INET = 2;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved = 0);

    public static List<(string Ip, int Port)> GetActiveRemoteEndpoints(int targetPid)
    {
        var endpoints = new HashSet<(string Ip, int Port)>();
        int bufferSize = 0;

        GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, true, AF_INET, TCP_TABLE_OWNER_PID_ALL);
        if (bufferSize == 0) return endpoints.ToList();

        IntPtr tcpTablePtr = Marshal.AllocHGlobal(bufferSize);
        try
        {
            uint ret = GetExtendedTcpTable(tcpTablePtr, ref bufferSize, true, AF_INET, TCP_TABLE_OWNER_PID_ALL);
            if (ret != 0) return endpoints.ToList();

            int rowCount = Marshal.ReadInt32(tcpTablePtr);
            IntPtr rowPtr = IntPtr.Add(tcpTablePtr, 4);
            int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();

            for (int i = 0; i < rowCount; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                if (row.OwningPid == targetPid && (row.State == 5 || row.State == 2))
                {
                    var remoteIp = new IPAddress(row.RemoteAddr);
                    if (IPAddress.IsLoopback(remoteIp) || remoteIp.Equals(IPAddress.Any))
                        continue;

                    int remotePort = (int)(((row.RemotePort & 0xFF) << 8) | ((row.RemotePort >> 8) & 0xFF));
                    endpoints.Add((remoteIp.ToString(), remotePort));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(tcpTablePtr);
        }

        return endpoints.ToList();
    }

    public static async Task<EndpointProbeResult> ProbeEndpointAsync(string ip, int port, int timeoutMs = 1500)
    {
        long? icmpMs = null;
        long? tcpMs = null;

        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, timeoutMs);
            if (reply.Status == IPStatus.Success)
                icmpMs = reply.RoundtripTime;
        }
        catch { }

        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            var sw = Stopwatch.StartNew();
            await client.ConnectAsync(ip, port, cts.Token);
            sw.Stop();
            tcpMs = sw.ElapsedMilliseconds;
        }
        catch { }

        return new EndpointProbeResult(ip, port, icmpMs, tcpMs, icmpMs.HasValue || tcpMs.HasValue);
    }

    public static string? GetDefaultGatewayIp()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?
            .ToString();
    }
}
