using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Hardware;

public class ResourceBooster
{
    private ProcessPriorityClass? _originalPriority;
    private int? _boostedPid;
    private readonly PowerPlanManager _powerPlan = new();

    public string LastPowerPlanStatus { get; private set; } = "Default";
    public string? ActiveUltimatePlanGuid => _powerPlan.PersistedPlanGuid;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr Information, uint BufferLength, out uint ReturnedLength, IntPtr Process, uint Flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(
        IntPtr Process, uint[]? CpuSetIds, uint CpuSetIdCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, int ProcessInformationSize);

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

    public bool ApplyBoost(int pid, bool pinToPerformanceCores = true, bool enableUltimatePowerPlan = true, string? savedPowerPlanGuid = null)
    {
        using var proc = Process.GetProcessById(pid);
        if (_boostedPid != pid)
            _originalPriority = proc.PriorityClass;
        _boostedPid = pid;

        EnforceOnProcess(proc, pinToPerformanceCores);

        if (enableUltimatePowerPlan)
            LastPowerPlanStatus = _powerPlan.ActivateUltimatePerformance(savedPowerPlanGuid);

        return true;
    }

    /// <summary>
    /// يعيد فرض تعطيل وضع الكفاءة (EcoQoS / Effizienzmodus) والأولوية العالية لمنع ويندوز من خفضها تلقائياً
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

    private static void EnforceOnProcess(Process proc, bool pinToPerformanceCores)
    {
        if (proc.PriorityClass != ProcessPriorityClass.High)
            proc.PriorityClass = ProcessPriorityClass.High;

        // 1. تعطيل وضع الكفاءة (EcoQoS / Efficiency Mode)
        var ecoOff = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = 0
        };
        SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref ecoOff, Marshal.SizeOf(ecoOff));

        // 2. منع ويندوز 11 من تبطيء دقة المؤقتات (Timer Resolution Throttling)
        var timerOff = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = 0
        };
        SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref timerOff, Marshal.SizeOf(timerOff));

        // 3. توجيه العملية لأنوية الأداء العالي (P-Cores)
        if (pinToPerformanceCores)
        {
            uint[] pCores = GetPerformanceCoreCpuSetIds();
            if (pCores.Length > 0)
                SetProcessDefaultCpuSets(proc.Handle, pCores, (uint)pCores.Length);
        }
    }

    public void RevertBoost()
    {
        _powerPlan.Revert();
        LastPowerPlanStatus = "Restored";

        if (_boostedPid == null) return;
        try
        {
            using var proc = Process.GetProcessById(_boostedPid.Value);
            if (_originalPriority.HasValue)
                proc.PriorityClass = _originalPriority.Value;

            SetProcessDefaultCpuSets(proc.Handle, null, 0);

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
            _boostedPid = null;
            _originalPriority = null;
        }
    }
}
