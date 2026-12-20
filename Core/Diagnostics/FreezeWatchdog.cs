using System.Diagnostics;
using System.Runtime.InteropServices;
using WinPulse.Core.Hardware;

namespace WinPulse.Core.Diagnostics;

public record FreezeEvent(
    DateTime StartTime,
    DateTime? EndTime,
    double DurationSeconds,
    string LikelyCause,
    double AppRamMb,
    uint GdiObjects,
    SystemResourceSnapshot SystemState
);

public class FreezeWatchdog
{
    private const uint WM_NULL = 0x0000;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    public event Action<FreezeEvent>? OnFreezeStarted;
    public event Action<FreezeEvent>? OnFreezeEnded;

    public async Task RunAsync(int pid, CancellationToken ct)
    {
        bool isFrozen = false;
        DateTime freezeStart = DateTime.MinValue;
        string lastCause = "";

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                proc.Refresh();

                IntPtr hWnd = proc.MainWindowHandle;
                if (hWnd != IntPtr.Zero)
                {
                    IntPtr res = SendMessageTimeout(
                        hWnd, WM_NULL, UIntPtr.Zero, IntPtr.Zero,
                        SMTO_ABORTIFHUNG, 2000, out _);

                    bool hungNow = (res == IntPtr.Zero);

                    if (hungNow && !isFrozen)
                    {
                        isFrozen = true;
                        freezeStart = DateTime.Now;
                        var sysState = SystemResourceMonitor.CaptureSnapshot(200);
                        lastCause = DiagnoseFreezeCause(proc, sysState);
                        var snap = AppDiagnostics.InspectProcess(pid);

                        OnFreezeStarted?.Invoke(new FreezeEvent(
                            freezeStart, null, 2.0, lastCause, snap.PrivateMemoryMb, snap.GdiObjects, sysState));
                    }
                    else if (!hungNow && isFrozen)
                    {
                        isFrozen = false;
                        DateTime end = DateTime.Now;
                        double duration = Math.Round((end - freezeStart).TotalSeconds, 1);
                        var sysState = SystemResourceMonitor.CaptureSnapshot(150);
                        var snap = AppDiagnostics.InspectProcess(pid);

                        OnFreezeEnded?.Invoke(new FreezeEvent(
                            freezeStart, end, duration, lastCause, snap.PrivateMemoryMb, snap.GdiObjects, sysState));
                    }
                }
            }
            catch (ArgumentException)
            {
                if (isFrozen)
                {
                    double duration = Math.Round((DateTime.Now - freezeStart).TotalSeconds, 1);
                    var sysState = SystemResourceMonitor.CaptureSnapshot(100);
                    OnFreezeEnded?.Invoke(new FreezeEvent(
                        freezeStart, DateTime.Now, duration, $"{lastCause} (Process terminated while frozen)", 0, 0, sysState));
                }
                break;
            }
            catch { }

            try { await Task.Delay(1000, ct); }
            catch (TaskCanceledException) { break; }
        }
    }

    private static string DiagnoseFreezeCause(Process proc, SystemResourceSnapshot sysState)
    {
        if (sysState.IsRamCritical)
            return $"PC Memory Exhausted ({sysState.RamLoadPercent}% RAM used, only {sysState.AvailableRamGb}GB free)";
        if (sysState.IsCpuSaturated)
            return $"PC CPU Saturated ({sysState.SystemCpuPercent}% total CPU load)";

        int runningThreads = 0;
        var waitReasons = new Dictionary<string, int>();

        TimeSpan cpuBefore = TimeSpan.Zero;
        try { cpuBefore = proc.TotalProcessorTime; } catch { }
        Thread.Sleep(250);
        proc.Refresh();
        TimeSpan cpuAfter = TimeSpan.Zero;
        try { cpuAfter = proc.TotalProcessorTime; } catch { }

        double cpuUsedMs = (cpuAfter - cpuBefore).TotalMilliseconds;

        foreach (ProcessThread t in proc.Threads)
        {
            try
            {
                if (t.ThreadState == System.Diagnostics.ThreadState.Running)
                    runningThreads++;
                else if (t.ThreadState == System.Diagnostics.ThreadState.Wait)
                {
                    string reason = t.WaitReason.ToString();
                    waitReasons[reason] = waitReasons.GetValueOrDefault(reason) + 1;
                }
            }
            catch { }
        }

        if (cpuUsedMs > 180)
            return $"App Single-Core/UI CPU Spin ({cpuUsedMs:F0}ms/250ms while PC CPU={sysState.SystemCpuPercent:F0}%)";

        string topWait = waitReasons.Count > 0
            ? waitReasons.OrderByDescending(kv => kv.Value).First().Key
            : "Unknown";

        return topWait switch
        {
            "ExecutionDelay" => "App UI Blocked on Sleep/Delay (ExecutionDelay)",
            "UserRequest" => "App UI Blocked Waiting on Lock / I/O / Network (UserRequest)",
            "Executive" => "App UI Blocked on Kernel/Disk I/O (Executive)",
            "LpcReceive" or "LpcReply" => "App UI Blocked Waiting on IPC/RPC Service",
            _ => $"App UI Blocked (WaitReason: {topWait}, RunningThreads: {runningThreads})"
        };
    }
}
