using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinPulse.Core.Input;

public sealed class UserClickTracker : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const uint WM_QUIT = 0x0012;
    private const uint GA_ROOT = 2;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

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
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    private readonly LowLevelMouseProc _hookProc;
    private readonly Queue<DateTime> _recentClicks = new();
    private readonly object _stateLock = new();

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle = IntPtr.Zero;
    private DateTime _lastAlertTime = DateTime.MinValue;

    private volatile int _targetPid;
    private volatile bool _isTargetFrozen;
    private int _clicksDuringFreeze;
    private IntPtr _targetHwnd = IntPtr.Zero;

    public bool IsHookActive => _hookHandle != IntPtr.Zero;
    public int LastHookError { get; private set; }

    public event Action<int, bool>? OnRageClickDetected;

    public UserClickTracker()
    {
        _hookProc = HookCallback;
    }

    public void Start(int targetPid, IntPtr targetHwnd)
    {
        UpdateTarget(targetPid, targetHwnd);

        lock (_stateLock)
        {
            if (_hookThread != null && _hookThread.IsAlive && _hookHandle != IntPtr.Zero) return;

            var ready = new ManualResetEventSlim(false);
            _hookThread = new Thread(() => HookThreadLoop(ready))
            {
                IsBackground = true,
                Name = "WinPulse-MouseHook"
            };
            _hookThread.Start();
            ready.Wait(1500);
        }
    }

    public void UpdateTarget(int targetPid, IntPtr targetHwnd)
    {
        _targetPid = targetPid;
        _targetHwnd = targetHwnd;
        _isTargetFrozen = false;
        Interlocked.Exchange(ref _clicksDuringFreeze, 0);
        lock (_recentClicks) _recentClicks.Clear();
    }

    public void UpdateTargetWindow(IntPtr hWnd)
    {
        if (hWnd != IntPtr.Zero)
            _targetHwnd = hWnd;
    }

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

        lock (_stateLock)
        {
            if (_hookThreadId != 0)
                PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            if (_hookThread != null && _hookThread.IsAlive)
                _hookThread.Join(500);

            _hookThread = null;
            _hookThreadId = 0;
        }
    }

    private void HookThreadLoop(ManualResetEventSlim ready)
    {
        _hookThreadId = GetCurrentThreadId();
        IntPtr hMod = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, hMod, 0);
        LastHookError = _hookHandle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        ready.Set();

        if (_hookHandle == IntPtr.Zero) return;

        try
        {
            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        int pid = _targetPid;
        if (nCode >= 0 && pid > 0 && (wParam == (IntPtr)WM_LBUTTONDOWN || wParam == (IntPtr)WM_RBUTTONDOWN))
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            // GetCursorPos يعيد إحداثيات بنفس نظام DPI الخاص بـ WindowFromPoint و GetWindowRect
            POINT checkPt = GetCursorPos(out POINT logicalPt) ? logicalPt : data.pt;

            if (IsClickOnTarget(checkPt, pid))
            {
                DateTime now = DateTime.Now;
                bool frozen = _isTargetFrozen;

                if (frozen)
                    Interlocked.Increment(ref _clicksDuringFreeze);

                int triggerCount = 0;
                lock (_recentClicks)
                {
                    _recentClicks.Enqueue(now);
                    while (_recentClicks.Count > 0 && (now - _recentClicks.Peek()).TotalSeconds > 2.5)
                        _recentClicks.Dequeue();

                    int threshold = frozen ? 3 : 6;
                    if (_recentClicks.Count >= threshold && (now - _lastAlertTime).TotalSeconds >= 4.0)
                    {
                        _lastAlertTime = now;
                        triggerCount = _recentClicks.Count;
                    }
                }

                if (triggerCount > 0)
                {
                    int captured = triggerCount;
                    Task.Run(() => OnRageClickDetected?.Invoke(captured, frozen));
                }
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private bool IsClickOnTarget(POINT pt, int targetPid)
    {
        IntPtr hWndUnder = WindowFromPoint(pt);
        if (hWndUnder != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hWndUnder, out uint pid);
            if (pid == (uint)targetPid)
            {
                if (_targetHwnd == IntPtr.Zero)
                {
                    IntPtr r = GetAncestor(hWndUnder, GA_ROOT);
                    _targetHwnd = r != IntPtr.Zero ? r : hWndUnder;
                }
                return true;
            }

            IntPtr root = GetAncestor(hWndUnder, GA_ROOT);
            if (root != IntPtr.Zero)
            {
                GetWindowThreadProcessId(root, out uint rootPid);
                if (rootPid == (uint)targetPid)
                {
                    if (_targetHwnd == IntPtr.Zero) _targetHwnd = root;
                    return true;
                }

                // أثناء التجمد ينشئ ويندوز نافذة Ghost فوق النافذة المجمدة
                var cls = new StringBuilder(32);
                if (GetClassName(root, cls, cls.Capacity) > 0 && cls.ToString() == "Ghost")
                {
                    IntPtr targetHwnd = _targetHwnd;
                    if (targetHwnd != IntPtr.Zero && GetWindowRect(targetHwnd, out RECT ghostRect))
                    {
                        if (pt.X >= ghostRect.Left && pt.X <= ghostRect.Right && pt.Y >= ghostRect.Top && pt.Y <= ghostRect.Bottom)
                            return true;
                    }
                }
            }
        }

        if (_isTargetFrozen)
        {
            IntPtr targetHwnd = _targetHwnd;
            if (targetHwnd != IntPtr.Zero && GetWindowRect(targetHwnd, out RECT rect))
            {
                if (pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= rect.Bottom)
                    return true;
            }
        }

        return false;
    }

    public void Dispose() => Stop();
}
