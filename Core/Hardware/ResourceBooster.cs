using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinPulse.Core.Hardware;

public class ResourceBooster
{
    private readonly Dictionary<int, ProcessPriorityClass> _originalPriorities = new();
    private ProcessPriorityClass? _originalPriority;
    private int? _boostedPid;
    private string? _gpuPrefExePath;
    private string? _originalGpuPrefValue;
    private bool _gpuPrefModified;
    private readonly PowerPlanManager _powerPlan = new();

    public string LastPowerPlanStatus { get; private set; } = "Default";
    public string LastBoostSummary { get; private set; } = "";
    public string? ActiveUltimatePlanGuid => _powerPlan.PersistedPlanGuid;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_PRIORITY_INFORMATION
    {
        public uint MemoryPriority;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    private const int ProcessMemoryPriority = 0;
    private const int ProcessPowerThrottling = 4;
    private const int ProcessIoPriority = 33;

    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    private const uint MEMORY_PRIORITY_NORMAL = 5;
    private const int IoPriorityNormal = 2;
    private const int IoPriorityHigh = 3;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const string GpuPrefSubKey = @"Software\Microsoft\DirectX\UserGpuPreferences";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr Information, uint BufferLength, out uint ReturnedLength, IntPtr Process, uint Flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(
        IntPtr Process, uint[]? CpuSetIds, uint CpuSetIdCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, int ProcessInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int ProcessInformationClass, ref MEMORY_PRIORITY_INFORMATION ProcessInformation, int ProcessInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessPriorityBoost(
        IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] bool bDisablePriorityBoost);

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(
        IntPtr ProcessHandle, int ProcessInformationClass, ref int ProcessInformation, int ProcessInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static bool TryEnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static List<(uint Id, byte EfficiencyClass)> GetAllCpuSets()
    {
        var cores = new List<(uint Id, byte EfficiencyClass)>();
        GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint requiredLength, IntPtr.Zero, 0);
        if (requiredLength == 0) return cores;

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
                        byte efficiencyClass = Marshal.ReadByte(buffer, offset + 18);
                        cores.Add((id, efficiencyClass));
                    }
                    offset += (int)size;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return cores;
    }

    public static uint[] GetPerformanceCoreCpuSetIds()
    {
        var cores = GetAllCpuSets();
        if (cores.Count == 0) return Array.Empty<uint>();
        byte maxEfficiency = cores.Max(c => c.EfficiencyClass);
        return cores.Where(c => c.EfficiencyClass == maxEfficiency).Select(c => c.Id).ToArray();
    }

    public static string GetCoreTopologySummary()
    {
        var cores = GetAllCpuSets();
        if (cores.Count == 0) return $"{Environment.ProcessorCount} Logical Cores";

        var distinctClasses = cores.Select(c => c.EfficiencyClass).Distinct().OrderByDescending(x => x).ToList();
        if (distinctClasses.Count <= 1)
            return $"{cores.Count} Logical Cores (Uniform)";

        byte maxClass = distinctClasses.First();
        int pCount = cores.Count(c => c.EfficiencyClass == maxClass);
        int eCount = cores.Count - pCount;
        return $"{cores.Count} Logical Cores (Hybrid: {pCount} P-Threads, {eCount} E-Threads)";
    }

    public bool ApplyBoost(
        int pid,
        bool pinToPerformanceCores = true,
        bool enableUltimatePowerPlan = true,
        string? savedPowerPlanGuid = null,
        bool enableGpuPreference = true)
    {
        using var proc = Process.GetProcessById(pid);
        if (_boostedPid != pid)
            _originalPriority = proc.PriorityClass;
        _boostedPid = pid;

        TryEnablePrivilege("SeIncreaseBasePriorityPrivilege");
        var (ioLabel, memOk) = EnforceOnProcess(proc, pinToPerformanceCores);

        string gpuLabel = "Default";
        if (enableGpuPreference)
            gpuLabel = TryApplyHighPerfGpuPreference(proc) ? "HighPerf" : "Unchanged";

        if (enableUltimatePowerPlan)
            LastPowerPlanStatus = _powerPlan.ActivateUltimatePerformance(savedPowerPlanGuid);

        var parts = new List<string> { "High", "P-Cores", "Anti-EcoQoS", $"IO:{ioLabel}" };
        if (memOk) parts.Add("MemPrio:5");
        if (enableGpuPreference && gpuLabel == "HighPerf") parts.Add("GPU:HighPerf");
        if (enableUltimatePowerPlan) parts.Add($"Power:{LastPowerPlanStatus}");

        LastBoostSummary = string.Join(" + ", parts);
        return true;
    }

    /// <summary>
    /// يعيد فرض تعطيل وضع الكفاءة والأولوية العالية وأولوية الذاكرة والقرص لمنع ويندوز من خفضها تلقائياً
    /// </summary>
    public void EnforceAntiEfficiencyMode(int pid, bool pinToPerformanceCores = true)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            EnforceOnProcess(proc, pinToPerformanceCores);
        }
        catch { }
    }

    private static (string IoLabel, bool MemOk) EnforceOnProcess(Process proc, bool pinToPerformanceCores)
    {
        if (proc.PriorityClass != ProcessPriorityClass.High)
            proc.PriorityClass = ProcessPriorityClass.High;

        // 1. تفعيل دفعة استجابة الواجهة (Dynamic Priority Boost)
        SetProcessPriorityBoost(proc.Handle, false);

        // 2. تعطيل وضع الكفاءة (EcoQoS / Efficiency Mode)
        var ecoOff = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = 0
        };
        SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref ecoOff, Marshal.SizeOf(ecoOff));

        // 3. منع ويندوز 11 من تبطيء دقة المؤقتات (Timer Resolution Throttling)
        var timerOff = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = 0
        };
        SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref timerOff, Marshal.SizeOf(timerOff));

        // 4. حماية الرام من التفريغ للقرص (Memory Priority = 5)
        var memPrio = new MEMORY_PRIORITY_INFORMATION { MemoryPriority = MEMORY_PRIORITY_NORMAL };
        bool memOk = SetProcessInformation(proc.Handle, ProcessMemoryPriority, ref memPrio, Marshal.SizeOf(memPrio));

        // 5. رفع أولوية القرص (I/O Priority = High، مع تراجع آمن إلى Normal)
        int ioPrio = IoPriorityHigh;
        string ioLabel = "Normal";
        if (NtSetInformationProcess(proc.Handle, ProcessIoPriority, ref ioPrio, sizeof(int)) == 0)
        {
            ioLabel = "High";
        }
        else
        {
            int ioNorm = IoPriorityNormal;
            NtSetInformationProcess(proc.Handle, ProcessIoPriority, ref ioNorm, sizeof(int));
        }

        // 6. توجيه العملية لأنوية الأداء العالي (P-Cores)
        if (pinToPerformanceCores)
        {
            uint[] pCores = GetPerformanceCoreCpuSetIds();
            if (pCores.Length > 0)
                SetProcessDefaultCpuSets(proc.Handle, pCores, (uint)pCores.Length);
        }

        return (ioLabel, memOk);
    }

    private bool TryApplyHighPerfGpuPreference(Process proc)
    {
        try
        {
            string? exePath = proc.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            using var key = Registry.CurrentUser.CreateSubKey(GpuPrefSubKey);
            if (key == null) return false;

            if (!_gpuPrefModified || !string.Equals(_gpuPrefExePath, exePath, StringComparison.OrdinalIgnoreCase))
            {
                _gpuPrefExePath = exePath;
                _originalGpuPrefValue = key.GetValue(exePath)?.ToString();
                _gpuPrefModified = true;
            }

            key.SetValue(exePath, "GpuPreference=2;", RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RevertGpuPreference()
    {
        if (!_gpuPrefModified || string.IsNullOrWhiteSpace(_gpuPrefExePath)) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GpuPrefSubKey, writable: true);
            if (key != null)
            {
                if (_originalGpuPrefValue == null)
                    key.DeleteValue(_gpuPrefExePath, throwOnMissingValue: false);
                else
                    key.SetValue(_gpuPrefExePath, _originalGpuPrefValue, RegistryValueKind.String);
            }
        }
        catch { }
        finally
        {
            _gpuPrefModified = false;
            _gpuPrefExePath = null;
            _originalGpuPrefValue = null;
        }
    }

    public bool ApplyBoostToTree(
        int rootPid,
        bool pinToPerformanceCores = true,
        bool enableUltimatePowerPlan = true,
        string? savedPowerPlanGuid = null,
        bool enableGpuPreference = true)
    {
        bool ok = ApplyBoost(rootPid, pinToPerformanceCores, enableUltimatePowerPlan, savedPowerPlanGuid, enableGpuPreference);
        var pids = ProcessTreeHelper.GetProcessTreePids(rootPid);
        int boostedCount = 1;

        foreach (int pid in pids)
        {
            if (pid == rootPid) continue;
            try
            {
                using var child = Process.GetProcessById(pid);
                if (!_originalPriorities.ContainsKey(pid))
                    _originalPriorities[pid] = child.PriorityClass;
                EnforceOnProcess(child, pinToPerformanceCores);
                boostedCount++;
            }
            catch { }
        }

        if (boostedCount > 1)
            LastBoostSummary = $"{LastBoostSummary} + Tree:{boostedCount} procs";

        return ok;
    }

    public int EnforceAntiEfficiencyModeOnTree(int rootPid, bool pinToPerformanceCores = true)
    {
        var pids = ProcessTreeHelper.GetProcessTreePids(rootPid);
        int count = 0;
        foreach (int pid in pids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (pid != rootPid && !_originalPriorities.ContainsKey(pid))
                    _originalPriorities[pid] = proc.PriorityClass;
                EnforceOnProcess(proc, pinToPerformanceCores);
                count++;
            }
            catch { }
        }
        return count;
    }

    public void RevertBoost()
    {
        _powerPlan.Revert();
        RevertGpuPreference();
        LastPowerPlanStatus = "Restored";
        LastBoostSummary = "Reverted";

        if (_boostedPid == null) return;
        try
        {
            using var proc = Process.GetProcessById(_boostedPid.Value);
            if (_originalPriority.HasValue)
                proc.PriorityClass = _originalPriority.Value;

            SetProcessDefaultCpuSets(proc.Handle, null, 0);

            int ioNorm = IoPriorityNormal;
            NtSetInformationProcess(proc.Handle, ProcessIoPriority, ref ioNorm, sizeof(int));

            var throttling = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = 0,
                StateMask = 0
            };
            SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref throttling, Marshal.SizeOf(throttling));
        }
        catch (ArgumentException) { }
        finally
        {
            foreach (var kvp in _originalPriorities)
            {
                try
                {
                    using var child = Process.GetProcessById(kvp.Key);
                    child.PriorityClass = kvp.Value;
                    SetProcessDefaultCpuSets(child.Handle, null, 0);
                    int ioNorm = IoPriorityNormal;
                    NtSetInformationProcess(child.Handle, ProcessIoPriority, ref ioNorm, sizeof(int));
                    var th = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION, ControlMask = 0, StateMask = 0 };
                    SetProcessInformation(child.Handle, ProcessPowerThrottling, ref th, Marshal.SizeOf(th));
                }
                catch { }
            }
            _originalPriorities.Clear();
            _boostedPid = null;
            _originalPriority = null;
        }
    }
}

