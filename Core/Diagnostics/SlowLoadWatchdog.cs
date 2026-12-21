using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using WinPulse.Core.Config;
using WinPulse.Core.Hardware;
using WinPulse.Core.Network;

namespace WinPulse.Core.Diagnostics;

public record SlowLoadEvent(
    DateTime Timestamp,
    double DurationSeconds,
    string TriggerType,
    string RootCause,
    string ForensicSummary,
    AppLoadSnapshot PeakLoad,
    SystemResourceSnapshot SystemState,
    long? GatewayPingMs,
    string ServerProbeSummary
);

public class SlowLoadWatchdog
{
    private const int IDC_WAIT = 32514;
    private const int IDC_APPSTARTING = 32650;
    private const uint CURSOR_SHOWING = 0x00000001;
    private const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static readonly IntPtr WaitCursorHandle = LoadCursor(IntPtr.Zero, IDC_WAIT);
    private static readonly IntPtr AppStartingCursorHandle = LoadCursor(IntPtr.Zero, IDC_APPSTARTING);

    public event Action<SlowLoadEvent>? OnSlowLoadDetected;

    private static bool IsWaitCursorOverProcessTree(HashSet<int> treePids)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0)
            return false;

        if (ci.hCursor != WaitCursorHandle && ci.hCursor != AppStartingCursorHandle)
            return false;

        IntPtr hWnd = WindowFromPoint(ci.ptScreenPos);
        if (hWnd == IntPtr.Zero) return false;

        GetWindowThreadProcessId(hWnd, out uint pid);
        if (treePids.Contains((int)pid)) return true;

        IntPtr root = GetAncestor(hWnd, GA_ROOT);
        if (root != IntPtr.Zero)
        {
            GetWindowThreadProcessId(root, out uint rootPid);
            if (treePids.Contains((int)rootPid)) return true;
        }

        return false;
    }

    public async Task RunAsync(int rootPid, AppConfig config, CancellationToken ct)
    {
        var prevState = new Dictionary<int, (TimeSpan Cpu, ulong IoBytes)>();
        var sw = Stopwatch.StartNew();
        int warnSeconds = Math.Max(2, config.SlowLoadWarnSeconds);
        string? gatewayIp = ProcessNetworkTracker.GetDefaultGatewayIp();

        // تهيئة أولية للقراءات
        ProcessTreeHelper.CaptureTreeLoadSnapshot(rootPid, prevState, 0);

        bool inEpisode = false;
        DateTime episodeStart = DateTime.MinValue;
        string episodeTrigger = "";
        AppLoadSnapshot? peakLoad = null;
        double peakCpu = 0;
        double peakIo = 0;
        DateTime lastReportTime = DateTime.MinValue;

        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(500, ct); }
            catch (TaskCanceledException) { break; }

            double elapsed = sw.Elapsed.TotalSeconds;
            sw.Restart();

            var treePids = new HashSet<int>(ProcessTreeHelper.GetProcessTreePids(rootPid));
            var load = ProcessTreeHelper.CaptureTreeLoadSnapshot(rootPid, prevState, elapsed);

            bool waitCursor = IsWaitCursorOverProcessTree(treePids);
            bool heavyLoad = load.AppCpuPercent >= 25.0 || load.AppIoKbPerSec >= 2048.0;
            bool isBusy = waitCursor || heavyLoad;

            if (isBusy)
            {
                if (!inEpisode)
                {
                    inEpisode = true;
                    episodeStart = DateTime.Now;
                    episodeTrigger = waitCursor ? "WaitCursor" : (load.AppCpuPercent >= 25.0 ? "HighAppCPU" : "HighAppIO");
                    peakLoad = load;
                    peakCpu = load.AppCpuPercent;
                    peakIo = load.AppIoKbPerSec;
                }
                else
                {
                    if (waitCursor && !episodeTrigger.Contains("WaitCursor"))
                        episodeTrigger = "WaitCursor+" + episodeTrigger;

                    if (load.AppCpuPercent > peakCpu || load.AppIoKbPerSec > peakIo)
                    {
                        peakCpu = Math.Max(peakCpu, load.AppCpuPercent);
                        peakIo = Math.Max(peakIo, load.AppIoKbPerSec);
                        peakLoad = load with { AppCpuPercent = peakCpu, AppIoKbPerSec = peakIo };
                    }
                }
            }
            else if (inEpisode)
            {
                double duration = Math.Round((DateTime.Now - episodeStart).TotalSeconds, 1);
                inEpisode = false;

                if (duration >= warnSeconds && (DateTime.Now - lastReportTime).TotalSeconds >= 3.0)
                {
                    lastReportTime = DateTime.Now;
                    var capturedPeak = peakLoad ?? load;
                    var capturedTrigger = episodeTrigger;
                    var capturedPids = treePids.ToList();

                    _ = Task.Run(() => DiagnoseAndReportAsync(capturedPids, duration, capturedTrigger, capturedPeak, gatewayIp, config));
                }
            }
        }
    }

    private async Task DiagnoseAndReportAsync(
        List<int> treePids,
        double durationSeconds,
        string triggerType,
        AppLoadSnapshot peakLoad,
        string? gatewayIp,
        AppConfig config)
    {
        try
        {
            var sys = SystemResourceMonitor.CaptureSnapshot(150);
            var net = NetworkHealthMonitor.CheckActiveLink();
            int pingThreshold = net.InterfaceType == "Wi-Fi" ? config.WifiPingWarnMs : config.EthernetPingWarnMs;

            long? gwPing = null;
            if (gatewayIp != null)
            {
                try
                {
                    using var p = new Ping();
                    var r = await p.SendPingAsync(gatewayIp, 1000);
                    if (r.Status == IPStatus.Success) gwPing = r.RoundtripTime;
                }
                catch { }
            }

            // فحص سيرفرات الشبكة وقاعدة البيانات لجميع العمليات في الشجرة
            var endpoints = new List<(string Ip, int Port)>();
            foreach (int pid in treePids)
            {
                foreach (var ep in ProcessNetworkTracker.GetActiveRemoteEndpoints(pid))
                {
                    if (!endpoints.Contains(ep)) endpoints.Add(ep);
                    if (endpoints.Count >= 3) break;
                }
                if (endpoints.Count >= 3) break;
            }

            bool anyServerSlowOrFailed = false;
            var srvParts = new List<string>();
            foreach (var (ip, port) in endpoints)
            {
                var probe = await ProcessNetworkTracker.ProbeEndpointAsync(ip, port);
                long? latency = probe.IcmpPingMs ?? probe.TcpConnectMs;
                srvParts.Add($"{ip}:{port}={(latency.HasValue ? $"{latency}ms" : "FAIL")}");
                if (!probe.IsReachable || latency > config.ServerPingWarnMs)
                    anyServerSlowOrFailed = true;
            }

            string srvSummary = srvParts.Count > 0 ? string.Join(", ", srvParts) : "No remote TCP";
            bool gwBad = gwPing == null || gwPing > pingThreshold;

            // تصنيف السبب الجذري بدقة
            string rootCause;
            string detail;

            if (sys.IsRamCritical)
            {
                rootCause = "PC HARDWARE BOTTLENECK (RAM EXHAUSTED)";
                detail = $"Only {sys.AvailableRamGb}GB RAM free ({sys.RamLoadPercent}% used) — Windows is paging to disk.";
            }
            else if (sys.IsCpuSaturated && peakLoad.AppCpuPercent < 35.0)
            {
                rootCause = "PC HARDWARE BOTTLENECK (OTHER APPS SATURATING CPU)";
                detail = $"System CPU at {sys.SystemCpuPercent:F0}% while target app used only {peakLoad.AppCpuPercent:F0}%.";
            }
            else if (net.IsDegraded || gwBad)
            {
                rootCause = "LOCAL NETWORK / WI-FI DEGRADED";
                detail = net.IsDegraded
                    ? net.WarningReason
                    : $"Router ({gatewayIp}) ping is {(gwPing.HasValue ? $"{gwPing}ms (>{pingThreshold}ms)" : "Unreachable")}.";
            }
            else if (anyServerSlowOrFailed)
            {
                rootCause = "REMOTE SERVER / DB LATENCY";
                detail = $"Local network is healthy (GW:{gwPing}ms), but remote endpoint is slow/unreachable [{srvSummary}].";
            }
            else if (peakLoad.AppCpuPercent >= 35.0)
            {
                rootCause = "APP LOCAL CPU COMPUTE";
                detail = $"App tree burned {peakLoad.AppCpuPercent:F0}% CPU across {peakLoad.ProcessCount} procs. Top: {peakLoad.BusiestProcessLabel}";
            }
            else if (peakLoad.AppIoKbPerSec >= 5120.0)
            {
                rootCause = "APP HEAVY DISK / I/O";
                detail = $"App tree transferred {peakLoad.IoFormatted}. Top: {peakLoad.BusiestProcessLabel}";
            }
            else
            {
                rootCause = "SLOW DATABASE QUERY / BACKEND WAIT";
                detail = $"PC ({sys.SystemCpuPercent:F0}% CPU, {sys.AvailableRamGb}GB free), App ({peakLoad.AppCpuPercent:F0}% CPU), and Network (GW:{gwPing}ms, {srvSummary}) are all healthy — backend/DB took {durationSeconds}s to respond.";
            }

            OnSlowLoadDetected?.Invoke(new SlowLoadEvent(
                DateTime.Now,
                durationSeconds,
                triggerType,
                rootCause,
                detail,
                peakLoad,
                sys,
                gwPing,
                srvSummary
            ));
        }
        catch { }
    }
}
