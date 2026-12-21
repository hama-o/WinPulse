using WinPulse.Core.Diagnostics;
using WinPulse.Core.Hardware;
using Xunit;

namespace WinPulse.Tests;

public class HardwareAndDiagnosticsTests
{
    [Fact]
    public void ResourceBooster_DetectsCpuSetsAndTopology()
    {
        uint[] pCores = ResourceBooster.GetPerformanceCoreCpuSetIds();
        string topology = ResourceBooster.GetCoreTopologySummary();

        Assert.NotEmpty(pCores);
        Assert.Contains("Logical Cores", topology);
    }

    [Fact]
    public void ResourceBooster_AppliesKernelBoostAndRevertsCleanly()
    {
        var booster = new ResourceBooster();
        try
        {
            bool ok = booster.ApplyBoost(
                Environment.ProcessId,
                pinToPerformanceCores: true,
                enableUltimatePowerPlan: false,
                enableGpuPreference: false);

            Assert.True(ok);
            Assert.Contains("Anti-EcoQoS", booster.LastBoostSummary);
            Assert.Contains("IO:", booster.LastBoostSummary);
        }
        finally
        {
            booster.RevertBoost();
        }
    }

    [Fact]
    public void PowerPlanManager_ReadsActivePowerSchemeGuid()
    {
        Guid? activeScheme = PowerPlanManager.GetActivePowerSchemeGuid();

        Assert.True(activeScheme.HasValue);
        Assert.NotEqual(Guid.Empty, activeScheme.Value);
    }

    [Fact]
    public void SystemResourceMonitor_CapturesValidSystemMetrics()
    {
        var snap = SystemResourceMonitor.CaptureSnapshot(50);

        Assert.InRange(snap.SystemCpuPercent, 0, 100);
        Assert.True(snap.TotalRamGb > 0);
        Assert.True(snap.AvailableRamGb >= 0);
        Assert.InRange(snap.RamLoadPercent, 0u, 100u);
    }

    [Fact]
    public void SystemResourceMonitor_DetectsDiskType()
    {
        string disk = SystemResourceMonitor.DetectDriveType("C");
        Assert.False(string.IsNullOrWhiteSpace(disk));
    }

    [Fact]
    public void AppDiagnostics_InspectsCurrentProcessSuccessfully()
    {
        var snap = AppDiagnostics.InspectProcess(Environment.ProcessId);

        Assert.True(snap.PrivateMemoryMb > 0);
        Assert.True(snap.HandleCount > 0);
        Assert.True(snap.ThreadCount > 0);
    }
}


