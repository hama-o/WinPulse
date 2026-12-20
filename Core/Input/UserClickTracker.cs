using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulse.Core.Input;

public sealed class UserClickTracker : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    private readonly LowLevelMouseProc _hookProc;
    private IntPtr _hookHandle = IntPtr.Zero;
    private readonly Queue<DateTime> _recentClicks = new();
    private DateTime _lastAlertTime = DateTime.MinValue;

    private volatile int _targetPid;
    private volatile bool _isTargetFrozen;
    private int _clicksDuringFreeze;
    private IntPtr _targetHwnd = IntPtr.Zero;

    public event Action<int, bool>? OnRageClickDetected;

    public UserClickTracker()
    {
        _hookProc = HookCallback;
    }

    public void Start(int targetPid, IntPtr targetHwnd)
    {
        _targetPid = targetPid;
        _targetHwnd = targetHwnd;
        _isTargetFrozen = false;
        _clicksDuringFreeze = 0;
        _recentClicks.Clear();

        if (_hookHandle == IntPtr.Zero)
        {
            using var curProc = Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(curMod?.ModuleName), 0);
        }
    }

    public void UpdateTargetWindow(IntPtr hWnd) => _targetHwnd = hWnd;

    public void SetFreezeState(bool isFrozen)
    {
        if (isFrozen && !_isTargetFrozen)
            Interlocked.Exchange(ref _clicksDuringFreeze, 0);
        _isTargetFrozen = isFrozen;
    }

    public int ConsumeFreezeClickCount() => Interlocked.Exchange(ref _clicksDuringFreeze, 0);

    public void Stop()
    {
        _targetPid = 0;
        _targetHwnd = IntPtr.Zero;
        _isTargetFrozen = false;

        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _targetPid > 0 && (wParam == (IntPtr)WM_LBUTTONDOWN || wParam == (IntPtr)WM_RBUTTONDOWN))
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (IsClickOnTarget(data.pt))
            {
                DateTime now = DateTime.Now;
                bool frozen = _isTargetFrozen;

                if (frozen)
                    Interlocked.Increment(ref _clicksDuringFreeze);

                _recentClicks.Enqueue(now);
                while (_recentClicks.Count > 0 && (now - _recentClicks.Peek()).TotalSeconds > 2.5)
                    _recentClicks.Dequeue();

                int threshold = frozen ? 3 : 6;
                if (_recentClicks.Count >= threshold && (now - _lastAlertTime).TotalSeconds >= 4.0)
                {
                    _lastAlertTime = now;
                    int count = _recentClicks.Count;
                    Task.Run(() => OnRageClickDetected?.Invoke(count, frozen));
                }
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private bool IsClickOnTarget(POINT pt)
    {
        IntPtr hWndUnder = WindowFromPoint(pt);
        if (hWndUnder != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hWndUnder, out uint pid);
            if (pid == (uint)_targetPid) return true;
        }

        // أثناء التجمد ينشئ ويندوز Ghost Window تابعة لـ dwm/csrss فوق نفس الإحداثيات
        if (_isTargetFrozen && _targetHwnd != IntPtr.Zero && GetWindowRect(_targetHwnd, out RECT rect))
        {
            if (pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= rect.Bottom)
                return true;
        }

        return false;
    }

    public void Dispose() => Stop();
}
