using System.Runtime.InteropServices;

namespace WinPulse.Core.Hardware;

public class PowerPlanManager
{
    private static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid BestPerformanceOverlayGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerDuplicateScheme(IntPtr RootPowerKey, ref Guid SourceSchemeGuid, ref IntPtr DestinationSchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActualOverlayScheme(out Guid ActualOverlayGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid OverlaySchemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private Guid? _originalScheme;
    private Guid? _originalOverlay;
    private bool _isActive;

    public string ActiveModeDescription { get; private set; } = "Default";
    public string? PersistedPlanGuid { get; private set; }

    public static Guid? GetActivePowerSchemeGuid()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }
        return null;
    }

    public string ActivateUltimatePerformance(string? savedPlanGuid = null)
    {
        if (!_isActive)
            _originalScheme = GetActivePowerSchemeGuid();

        var appliedModes = new List<string>();
        bool schemeSet = false;

        // 1. إعادة استخدام الخطة المحفوظة سابقاً إن وجدت (تمنع تكرار الخطط في ويندوز)
        if (!string.IsNullOrWhiteSpace(savedPlanGuid) && Guid.TryParse(savedPlanGuid, out Guid savedGuid))
        {
            if (PowerSetActiveScheme(IntPtr.Zero, ref savedGuid) == 0)
            {
                PersistedPlanGuid = savedGuid.ToString();
                appliedModes.Add("Ultimate Performance");
                schemeSet = true;
            }
        }

        // 2. محاولة تفعيل Ultimate Performance المدمجة مباشرة
        if (!schemeSet)
        {
            Guid ultimate = UltimatePerformanceGuid;
            if (PowerSetActiveScheme(IntPtr.Zero, ref ultimate) == 0)
            {
                PersistedPlanGuid = ultimate.ToString();
                appliedModes.Add("Ultimate Performance");
                schemeSet = true;
            }
            else
            {
                // 3. استنساخ وتفعيل خطة Ultimate Performance مرة واحدة وحفظ معرّفها
                IntPtr dupPtr = IntPtr.Zero;
                if (PowerDuplicateScheme(IntPtr.Zero, ref ultimate, ref dupPtr) == 0 && dupPtr != IntPtr.Zero)
                {
                    try
                    {
                        Guid dupGuid = Marshal.PtrToStructure<Guid>(dupPtr);
                        if (PowerSetActiveScheme(IntPtr.Zero, ref dupGuid) == 0)
                        {
                            PersistedPlanGuid = dupGuid.ToString();
                            appliedModes.Add("Ultimate Performance");
                            schemeSet = true;
                        }
                    }
                    finally { LocalFree(dupPtr); }
                }
            }
        }

        // 4. خطة بديلة: High Performance
        if (!schemeSet)
        {
            Guid high = HighPerformanceGuid;
            if (PowerSetActiveScheme(IntPtr.Zero, ref high) == 0)
                appliedModes.Add("High Performance");
        }

        // 5. تفعيل Best Performance Overlay لأجهزة Modern Standby
        try
        {
            if (!_isActive && PowerGetActualOverlayScheme(out Guid curOverlay) == 0)
                _originalOverlay = curOverlay;

            if (PowerSetActiveOverlayScheme(BestPerformanceOverlayGuid) == 0)
                appliedModes.Add("Best Performance Overlay");
        }
        catch { }

        _isActive = appliedModes.Count > 0;
        ActiveModeDescription = _isActive ? string.Join(" + ", appliedModes) : "Unchanged (OS Restricted)";
        return ActiveModeDescription;
    }

    public void Revert()
    {
        if (!_isActive) return;

        try
        {
            if (_originalScheme.HasValue)
            {
                Guid orig = _originalScheme.Value;
                PowerSetActiveScheme(IntPtr.Zero, ref orig);
            }

            if (_originalOverlay.HasValue)
            {
                try { PowerSetActiveOverlayScheme(_originalOverlay.Value); } catch { }
            }
        }
        finally
        {
            _originalScheme = null;
            _originalOverlay = null;
            _isActive = false;
            ActiveModeDescription = "Default";
        }
    }
}
