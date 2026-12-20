using WinPulse.Core.Config;
using Xunit;

namespace WinPulse.Tests;

public class AppConfigTests : IDisposable
{
    private readonly string _tempDir;

    public AppConfigTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinPulse_CfgTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void SaveAndLoad_PreservesAllCustomSettings()
    {
        string cfgPath = Path.Combine(_tempDir, "winpulse_config.json");
        var original = new AppConfig
        {
            ClientId = "CUST-402",
            TargetProcessName = "ClientApp",
            TargetAppLogPath = @"C:\Apps\ClientApp\app.log",
            CustomLogDirectory = @"D:\CustomLogs",
            SupportEmail = "support@example.com",
            BoostEnabled = true,
            AlertsEnabled = false,
            EthernetPingWarnMs = 8,
            WifiPingWarnMs = 20,
            ServerPingWarnMs = 95
        };

        original.Save(cfgPath);
        var loaded = AppConfig.Load(cfgPath);

        Assert.Equal("CUST-402", loaded.ClientId);
        Assert.Equal("CUST-402", loaded.EffectiveClientId);
        Assert.Equal("ClientApp", loaded.TargetProcessName);
        Assert.Equal(@"C:\Apps\ClientApp\app.log", loaded.TargetAppLogPath);
        Assert.Equal(@"D:\CustomLogs", loaded.CustomLogDirectory);
        Assert.Equal(@"D:\CustomLogs", loaded.EffectiveLogsDirectory);
        Assert.Equal("support@example.com", loaded.SupportEmail);
        Assert.True(loaded.BoostEnabled);
        Assert.False(loaded.AlertsEnabled);
        Assert.Equal(8, loaded.EthernetPingWarnMs);
        Assert.Equal(20, loaded.WifiPingWarnMs);
        Assert.Equal(95, loaded.ServerPingWarnMs);
    }

    [Fact]
    public void Load_CorruptedJson_FallsBackToSafeDefaults()
    {
        string cfgPath = Path.Combine(_tempDir, "broken.json");
        File.WriteAllText(cfgPath, "{ invalid json !!!");

        var loaded = AppConfig.Load(cfgPath);

        Assert.Equal(10, loaded.EthernetPingWarnMs);
        Assert.Equal(25, loaded.WifiPingWarnMs);
        Assert.True(loaded.AutoReattach);
        Assert.Equal(Environment.MachineName, loaded.EffectiveClientId);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
