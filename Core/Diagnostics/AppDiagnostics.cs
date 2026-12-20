using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Diagnostics;

public class AppHealthSnapshot
{
    public double PrivateMemoryMb { get; set; }
    public uint HandleCount { get; set; }
    public uint GdiObjects { get; set; }
    public uint UserObjects { get; set; }
    public bool IsUiHung { get; set; }
    public int ThreadCount { get; set; }
}

public static class AppDiagnostics
{
    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessHandleCount(IntPtr hProcess, out uint pdwHandleCount);

    public static AppHealthSnapshot InspectProcess(int pid)
    {
        using var proc = Process.GetProcessById(pid);
        proc.Refresh();

        GetProcessHandleCount(proc.Handle, out uint handles);
        uint gdi = GetGuiResources(proc.Handle, 0);
        uint user = GetGuiResources(proc.Handle, 1);
        bool hung = proc.MainWindowHandle != IntPtr.Zero && IsHungAppWindow(proc.MainWindowHandle);

        return new AppHealthSnapshot
        {
            PrivateMemoryMb = Math.Round(proc.PrivateMemorySize64 / 1024.0 / 1024.0, 2),
            HandleCount = handles,
            GdiObjects = gdi,
            UserObjects = user,
            IsUiHung = hung,
            ThreadCount = proc.Threads.Count
        };
    }
}
