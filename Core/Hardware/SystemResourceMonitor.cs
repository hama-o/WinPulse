using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WinPulse.Core.Hardware;

public record SystemResourceSnapshot(
    double SystemCpuPercent,
    double TotalRamGb,
    double AvailableRamGb,
    uint RamLoadPercent
)
{
    public bool IsRamCritical => RamLoadPercent >= 88 || AvailableRamGb < 1.0;
    public bool IsCpuSaturated => SystemCpuPercent >= 90.0;
    public string ToShortString() => $"SysCPU:{SystemCpuPercent:F0}% | AvailRAM:{AvailableRamGb:F1}/{TotalRamGb:F1}GB ({RamLoadPercent}% used)";
}

public static class SystemResourceMonitor
{
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public uint PropertyId;
        public uint QueryType;
        public uint AdditionalParameters;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        ref STORAGE_PROPERTY_QUERY lpInBuffer, int nInBufferSize,
        byte[] lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

    public static SystemResourceSnapshot CaptureSnapshot(int sampleWindowMs = 250)
    {
        double cpuPercent = 0;
        if (GetSystemTimes(out ulong idle1, out ulong kernel1, out ulong user1))
        {
            Thread.Sleep(sampleWindowMs);
            if (GetSystemTimes(out ulong idle2, out ulong kernel2, out ulong user2))
            {
                ulong idleDelta = idle2 - idle1;
                ulong totalDelta = (kernel2 - kernel1) + (user2 - user1);
                if (totalDelta > 0)
                    cpuPercent = Math.Clamp((1.0 - (double)idleDelta / totalDelta) * 100.0, 0, 100);
            }
        }

        var mem = new MEMORYSTATUSEX();
        double totalGb = 0, availGb = 0;
        uint loadPct = 0;
        if (GlobalMemoryStatusEx(mem))
        {
            totalGb = Math.Round(mem.ullTotalPhys / 1024.0 / 1024.0 / 1024.0, 1);
            availGb = Math.Round(mem.ullAvailPhys / 1024.0 / 1024.0 / 1024.0, 1);
            loadPct = mem.dwMemoryLoad;
        }

        return new SystemResourceSnapshot(Math.Round(cpuPercent, 1), totalGb, availGb, loadPct);
    }

    public static string DetectDriveType(string driveLetter = "C")
    {
        try
        {
            using var handle = CreateFile($@"\\.\{driveLetter.TrimEnd(':')}:", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return "Unknown Disk";

            // 1. Check BusType (17 = NVMe, 11 = SATA, 7 = USB)
            var busQuery = new STORAGE_PROPERTY_QUERY { PropertyId = 0, QueryType = 0 };
            byte[] busOut = new byte[512];
            byte busType = 0;
            if (DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, ref busQuery, Marshal.SizeOf(busQuery), busOut, busOut.Length, out int br, IntPtr.Zero) && br >= 32)
            {
                busType = busOut[28];
                if (busType == 17) return "NVMe SSD";
            }

            // 2. Check Seek Penalty (PropertyId = 7)
            var seekQuery = new STORAGE_PROPERTY_QUERY { PropertyId = 7, QueryType = 0 };
            byte[] seekOut = new byte[16];
            if (DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, ref seekQuery, Marshal.SizeOf(seekQuery), seekOut, seekOut.Length, out int sr, IntPtr.Zero) && sr >= 12)
            {
                bool incursSeekPenalty = seekOut[8] != 0;
                if (!incursSeekPenalty) return busType == 11 ? "SATA SSD" : "SSD";
                return "HDD (Mechanical)";
            }
        }
        catch { }
        return "SSD/Virtual Disk";
    }

    public static string GetEnvironmentHeader(Process targetProc)
    {
        string cpuName = "Unknown CPU";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpuName = key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? cpuName;
        }
        catch { }

        var mem = new MEMORYSTATUSEX();
        double totalRamGb = GlobalMemoryStatusEx(mem) ? Math.Round(mem.ullTotalPhys / 1024.0 / 1024.0 / 1024.0, 1) : 0;

        string appPath = "Access Denied / N/A";
        string appVersion = "N/A";
        string driveLetter = "C";
        try
        {
            appPath = targetProc.MainModule?.FileName ?? appPath;
            appVersion = targetProc.MainModule?.FileVersionInfo.FileVersion ?? appVersion;
            if (appPath.Length >= 2 && appPath[1] == ':') driveLetter = appPath[..1];
        }
        catch { }

        string diskType = DetectDriveType(driveLetter);
        return $"=== ENVIRONMENT | Host: {Environment.MachineName} | User: {Environment.UserName} | " +
               $"OS: {Environment.OSVersion.VersionString} ({RuntimeInformation.OSArchitecture}) | " +
               $"CPU: {cpuName} [{ResourceBooster.GetCoreTopologySummary()}] | RAM: {totalRamGb}GB | " +
               $"Disk({driveLetter}:): {diskType} | Target: {targetProc.ProcessName} v{appVersion} ({appPath}) ===";
    }
}
