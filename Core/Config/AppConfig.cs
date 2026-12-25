using System.Text.Json;

namespace WinPulse.Core.Config;

public class AppConfig
{
    public string ClientId { get; set; } = "";
    public string TargetProcessName { get; set; } = "";
    public string TargetAppLogPath { get; set; } = "";
    public string CustomLogDirectory { get; set; } = "";
    public string SupportEmail { get; set; } = "support@company.com";
    public string WebhookUrl { get; set; } = "";
    public string SigningSecret { get; set; } = "WinPulse-Default-Integrity-Key-Change-In-Production";
    public string UltimatePowerPlanGuid { get; set; } = "";
    public bool BoostEnabled { get; set; } = false;
    public bool TurboBoostEnabled { get; set; } = false;
    public bool AutoReattach { get; set; } = true;
    public bool AutoStartOnLaunch { get; set; } = true;
    public bool AlertsEnabled { get; set; } = true;
    public bool AlwaysOnTopHud { get; set; } = false;
    public int EthernetPingWarnMs { get; set; } = 10;
    public int WifiPingWarnMs { get; set; } = 25;
    public int ServerPingWarnMs { get; set; } = 120;
    public bool CrashDumpEnabled { get; set; } = false;
    public int CrashDumpType { get; set; } = 2;
    public int CrashDumpCount { get; set; } = 5;
    public string CrashDumpDirectory { get; set; } = "";
    public int SlowLoadWarnSeconds { get; set; } = 4;

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "winpulse_config.json");

    public string EffectiveClientId => string.IsNullOrWhiteSpace(ClientId) ? Environment.MachineName : ClientId;

    public string EffectiveLogsDirectory => string.IsNullOrWhiteSpace(CustomLogDirectory)
        ? Path.Combine(AppContext.BaseDirectory, "Logs")
        : CustomLogDirectory;

    public string EffectiveCrashDumpDirectory => string.IsNullOrWhiteSpace(CrashDumpDirectory)
        ? Path.Combine(EffectiveLogsDirectory, "CrashDumps")
        : CrashDumpDirectory;

    public static AppConfig Load(string? path = null)
    {
        string p = path ?? DefaultPath;
        if (!File.Exists(p))
        {
            var def = new AppConfig();
            def.Save(p);
            return def;
        }
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(p)) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }

    public void Save(string? path = null)
    {
        try
        {
            string p = path ?? DefaultPath;
            File.WriteAllText(p, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}




