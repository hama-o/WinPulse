using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Hardware;

public record AppLoadSnapshot(
    int ProcessCount,
    double AppCpuPercent,
    double AppIoKbPerSec,
    double TotalTreeRamMb,
    string BusiestProcessLabel
)
{
    public string IoFormatted => AppIoKbPerSec >= 1024
        ? $"{AppIoKbPerSec / 1024.0:F1}MB/s"
        : $"{AppIoKbPerSec:F0}KB/s";

    public string ToShortString() =>
        $"AppCPU:{AppCpuPercent:F0}% AppIO:{IoFormatted} TreeRAM:{TotalTreeRamMb:F0}MB Procs:{ProcessCount}";
}

public static class ProcessTreeHelper
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    /// <summary>
    /// يعيد معرّف العملية الرئيسية + جميع عملياتها الفرعية (Subprocesses) في الشجرة
    /// </summary>
    public static List<int> GetProcessTreePids(int rootPid)
    {
        var result = new List<int> { rootPid };
        var childrenMap = new Dictionary<int, List<int>>();

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE) return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    int ppid = (int)entry.th32ParentProcessID;
                    if (!childrenMap.TryGetValue(ppid, out var list))
                    {
                        list = new List<int>();
                        childrenMap[ppid] = list;
                    }
                    list.Add(pid);
                } while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        var visited = new HashSet<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            if (childrenMap.TryGetValue(current, out var kids))
            {
                foreach (int kid in kids)
                {
                    if (visited.Add(kid))
                    {
                        result.Add(kid);
                        queue.Enqueue(kid);
                    }
                }
            }
        }

        return result;
    }

    public static ulong GetProcessTotalIoBytes(Process proc)
    {
        try
        {
            if (GetProcessIoCounters(proc.Handle, out IO_COUNTERS counters))
                return counters.ReadTransferCount + counters.WriteTransferCount;
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// يحسب استهلاك المعالج والقرص والرام لمجموع الشجرة بالكامل ويحدد أكثر عملية فرعية ضغطاً
    /// </summary>
    public static AppLoadSnapshot CaptureTreeLoadSnapshot(
        int rootPid,
        Dictionary<int, (TimeSpan Cpu, ulong IoBytes)> prevState,
        double elapsedSeconds)
    {
        var pids = GetProcessTreePids(rootPid);
        var activeSet = new HashSet<int>(pids);

        double totalCpuMsDelta = 0;
        ulong totalIoBytesDelta = 0;
        double totalRamMb = 0;
        int aliveCount = 0;

        string busiestLabel = "None";
        double maxProcessScore = 0;

        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                aliveCount++;
                totalRamMb += p.PrivateMemorySize64 / 1024.0 / 1024.0;

                TimeSpan curCpu = p.TotalProcessorTime;
                ulong curIo = GetProcessTotalIoBytes(p);

                double procCpuPct = 0;
                double procIoKbSec = 0;

                if (prevState.TryGetValue(pid, out var prev) && elapsedSeconds > 0.05)
                {
                    double cpuDeltaMs = Math.Max(0, (curCpu - prev.Cpu).TotalMilliseconds);
                    ulong ioDeltaBytes = curIo >= prev.IoBytes ? curIo - prev.IoBytes : 0;

                    totalCpuMsDelta += cpuDeltaMs;
                    totalIoBytesDelta += ioDeltaBytes;

                    procCpuPct = Math.Min(100.0, (cpuDeltaMs / (elapsedSeconds * 1000.0 * Environment.ProcessorCount)) * 100.0);
                    procIoKbSec = (ioDeltaBytes / 1024.0) / elapsedSeconds;

                    double score = procCpuPct * 2.0 + (procIoKbSec / 512.0);
                    if (score > maxProcessScore)
                    {
                        maxProcessScore = score;
                        busiestLabel = $"{p.ProcessName}(PID {pid}: CPU {procCpuPct:F0}%, IO {procIoKbSec:F0}KB/s)";
                    }
                }

                prevState[pid] = (curCpu, curIo);
            }
            catch { }
        }

        // تنظيف العمليات المنتهية من القاموس
        foreach (int stalePid in prevState.Keys.Where(k => !activeSet.Contains(k)).ToList())
            prevState.Remove(stalePid);

        double totalCpuPct = elapsedSeconds > 0.05
            ? Math.Min(100.0, (totalCpuMsDelta / (elapsedSeconds * 1000.0 * Environment.ProcessorCount)) * 100.0)
            : 0;
        double totalIoKbSec = elapsedSeconds > 0.05
            ? (totalIoBytesDelta / 1024.0) / elapsedSeconds
            : 0;

        return new AppLoadSnapshot(
            aliveCount,
            Math.Round(totalCpuPct, 1),
            Math.Round(totalIoKbSec, 1),
            Math.Round(totalRamMb, 1),
            busiestLabel
        );
    }
}
