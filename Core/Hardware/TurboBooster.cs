using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Hardware;

public class TurboBooster
{
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression",
        "smss", "csrss", "wininit", "services", "lsass", "svchost", "winlogon",
        "dwm", "explorer", "audiodg", "fontdrvhost", "sihost", "ctfmon", "taskmgr",
        "conhost", "wudfhost", "spoolsv", "MsMpEng", "NisSrv", "SecurityHealthService",
        "WinPulse", "sqlservr", "mysqld", "postgres", "mongod", "redis-server"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryTimerResolution(
        out uint MinimumResolution, out uint MaximumResolution, out uint CurrentResolution);

    [DllImport("ntdll.dll")]
    private static extern int NtSetTimerResolution(
        uint DesiredResolution, bool SetResolution, out uint CurrentResolution);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr Information, uint BufferLength, out uint ReturnedLength, IntPtr Process, uint Flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(
        IntPtr Process, uint[]? CpuSetIds, uint CpuSetIdCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, int ProcessInformationSize);

    private readonly Dictionary<int, ProcessPriorityClass> _throttledNeighbors = new();
    private bool _timerActive;
    private uint _requestedTimer100Ns;

    public bool IsActive { get; private set; }
    public double AppliedTimerMs { get; private set; }
    public int ThrottledNeighborCount => _throttledNeighbors.Count;
    public string LastTurboSummary { get; private set; } = "Inactive";

    public static uint[] GetEfficiencyCoreCpuSetIds()
    {
        var cores = new List<(uint Id, byte EfficiencyClass)>();
        GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint requiredLength, IntPtr.Zero, 0);
        if (requiredLength == 0) return Array.Empty<uint>();

        IntPtr buffer = Marshal.AllocHGlobal((int)requiredLength);
        try
        {
            if (GetSystemCpuSetInformation(buffer, requiredLength, out _, IntPtr.Zero, 0))
            {
                int offset = 0;
                while (offset < requiredLength)
                {
                    uint size = (uint)Marshal.ReadInt32(buffer, offset);
                    uint type = (uint)Marshal.ReadInt32(buffer, offset + 4);
                    if (type == 0)
                    {
                        uint id = (uint)Marshal.ReadInt32(buffer, offset + 8);
                        byte eff = Marshal.ReadByte(buffer, offset + 18);
                        cores.Add((id, eff));
                    }
                    offset += (int)size;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (cores.Count == 0) return Array.Empty<uint>();
        byte maxEff = cores.Max(c => c.EfficiencyClass);
        return cores.Where(c => c.EfficiencyClass < maxEff).Select(c => c.Id).ToArray();
    }

    public string Activate(int targetRootPid, bool isolateBackgroundApps = true)
    {
        var parts = new List<string>();

        // 1. كسر دقة مؤقت النواة إلى 0.5ms (5000 * 100ns)
        if (!_timerActive)
        {
            uint desired = 5000;
            if (NtQueryTimerResolution(out _, out uint maxRes, out _) == 0 && maxRes > 0)
                desired = Math.Max(5000u, maxRes);

            if (NtSetTimerResolution(desired, true, out uint current) == 0)
            {
                _timerActive = true;
                _requestedTimer100Ns = desired;
                AppliedTimerMs = Math.Round(current / 10000.0, 2);
                parts.Add($"Timer:{AppliedTimerMs}ms");
            }
        }
        else
        {
            parts.Add($"Timer:{AppliedTimerMs}ms");
        }

        // 2. خنق الجيران في الجلسة الحالية (Reverse EcoQoS + E-Cores)
        if (isolateBackgroundApps)
        {
            int count = IsolateBackgroundApps(targetRootPid);
            uint[] eCores = GetEfficiencyCoreCpuSetIds();
            string coreNote = eCores.Length > 0 ? "+E-Cores" : "";
            parts.Add($"Isolated:{count} BG apps (EcoQoS+BelowNormal{coreNote})");
        }

        IsActive = true;
        LastTurboSummary = string.Join(" | ", parts);
        return LastTurboSummary;
    }

    public int IsolateBackgroundApps(int targetRootPid)
    {
        int selfPid = Environment.ProcessId;
        int currentSessionId;
        using (var self = Process.GetCurrentProcess())
            currentSessionId = self.SessionId;

        var excludedPids = new HashSet<int>(ProcessTreeHelper.GetProcessTreePids(targetRootPid)) { selfPid };
        uint[] eCores = GetEfficiencyCoreCpuSetIds();

        var ecoOn = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED
        };

        int newlyOrActiveThrottled = 0;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (excludedPids.Contains(proc.Id)) continue;
                if (proc.SessionId != currentSessionId) continue;
                if (ProtectedProcessNames.Contains(proc.ProcessName)) continue;

                // لا نلمس العمليات ذات الأولوية العالية أصلاً أو المنخفضة أصلاً
                if (!_throttledNeighbors.ContainsKey(proc.Id))
                {
                    var curPrio = proc.PriorityClass;
                    if (curPrio != ProcessPriorityClass.Normal && curPrio != ProcessPriorityClass.AboveNormal)
                        continue;
                    _throttledNeighbors[proc.Id] = curPrio;
                }

                if (proc.PriorityClass != ProcessPriorityClass.BelowNormal)
                    proc.PriorityClass = ProcessPriorityClass.BelowNormal;

                SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref ecoOn, Marshal.SizeOf(ecoOn));

                if (eCores.Length > 0)
                    SetProcessDefaultCpuSets(proc.Handle, eCores, (uint)eCores.Length);

                newlyOrActiveThrottled++;
            }
            catch { }
            finally { proc.Dispose(); }
        }

        return newlyOrActiveThrottled;
    }

    public void Revert()
    {
        if (_timerActive)
        {
            try { NtSetTimerResolution(_requestedTimer100Ns, false, out _); } catch { }
            _timerActive = false;
            AppliedTimerMs = 0;
        }

        var ecoReset = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = 0,
            StateMask = 0
        };

        foreach (var kvp in _throttledNeighbors)
        {
            try
            {
                using var proc = Process.GetProcessById(kvp.Key);
                proc.PriorityClass = kvp.Value;
                SetProcessDefaultCpuSets(proc.Handle, null, 0);
                SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref ecoReset, Marshal.SizeOf(ecoReset));
            }
            catch { }
        }

        _throttledNeighbors.Clear();
        IsActive = false;
        LastTurboSummary = "Reverted";
    }
}
