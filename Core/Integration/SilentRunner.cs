using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using WinPulse.Core.Config;
using WinPulse.Core.Diagnostics;
using WinPulse.Core.Hardware;
using WinPulse.Core.Network;
using WinPulse.Core.Storage;

namespace WinPulse.Core.Integration;

public static class WebhookClient
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task PostEventAsync(string? webhookUrl, object payload)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl)) return;
        try { await _http.PostAsJsonAsync(webhookUrl, payload); }
        catch { /* Never interrupt monitoring if webhook is unreachable */ }
    }
}

public static class SilentRunner
{
    public static async Task RunAsync(AppConfig cfg)
    {
        string? customDir = string.IsNullOrWhiteSpace(cfg.CustomLogDirectory) ? null : cfg.CustomLogDirectory;
        using var log = new DailyLogWriter(customDir);
        var booster = new ResourceBooster();
        var turbo = new TurboBooster();
        using var cts = new CancellationTokenSource();

        string clientId = cfg.EffectiveClientId;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SILENT AGENT] ClientId:{clientId} | Target:'{cfg.TargetProcessName}' | LogDir:{log.LogsDirectory} | Webhook:{(string.IsNullOrWhiteSpace(cfg.WebhookUrl) ? "OFF" : "ON")}");

        if (!string.IsNullOrWhiteSpace(cfg.TargetAppLogPath))
        {
            var tailer = new ExternalLogTailer();
            tailer.OnNewLogLine += line => log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [TARGET LOG] {line}");
            _ = Task.Run(() => tailer.RunAsync(cfg.TargetAppLogPath, cts.Token));
        }

        while (!cts.Token.IsCancellationRequested)
        {
            var proc = Process.GetProcessesByName(cfg.TargetProcessName).FirstOrDefault();
            if (proc == null)
            {
                try { await Task.Delay(2000, cts.Token); } catch { break; }
                continue;
            }

            using (proc)
            {
                using var instanceCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                log.WriteLine(SystemResourceMonitor.GetEnvironmentHeader(proc));
                if (cfg.CrashDumpEnabled) { var (_, dMsg) = CrashDumpManager.EnableForExecutable(proc.ProcessName, cfg.EffectiveCrashDumpDirectory, cfg.CrashDumpType, cfg.CrashDumpCount); log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] {dMsg}"); }
                log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [ATTACHED] ClientId:{clientId} | Tracking {proc.ProcessName} (PID {proc.Id})");

                if (cfg.BoostEnabled)
                {
                    try { booster.ApplyBoostToTree(proc.Id, true, true, cfg.UltimatePowerPlanGuid); } catch { }
                }

                var freeze = new FreezeWatchdog();
                freeze.OnFreezeStarted += ev =>
                {
                    log.WriteLine($"[{ev.StartTime:dd-MM-yyyy HH:mm:ss}] [UI FREEZE STARTED] {proc.ProcessName} | Cause: {ev.LikelyCause} | {ev.SystemState.ToShortString()}");
                    _ = WebhookClient.PostEventAsync(cfg.WebhookUrl, new
                    {
                        EventType = "UI_FREEZE",
                        ClientId = clientId,
                        Host = Environment.MachineName,
                        Process = proc.ProcessName,
                        TimestampUtc = DateTime.UtcNow,
                        ev.LikelyCause,
                        ev.SystemState.SystemCpuPercent,
                        ev.SystemState.AvailableRamGb,
                        ev.AppRamMb,
                        ev.GdiObjects
                    });
                };
                _ = Task.Run(() => freeze.RunAsync(proc.Id, instanceCts.Token));
                var slowLoad = new SlowLoadWatchdog();
                slowLoad.OnSlowLoadDetected += ev => { log.WriteLine($"[{ev.Timestamp:dd-MM-yyyy HH:mm:ss}] [SLOW LOAD {ev.DurationSeconds}s] {proc.ProcessName} --> CAUSE: {ev.RootCause} | {ev.ForensicSummary}"); _ = WebhookClient.PostEventAsync(cfg.WebhookUrl, new { EventType = "SLOW_LOAD", ClientId = clientId, Host = Environment.MachineName, Process = proc.ProcessName, ev.DurationSeconds, ev.RootCause, ev.ForensicSummary, ev.PeakLoad }); };
                _ = Task.Run(() => slowLoad.RunAsync(proc.Id, cfg, instanceCts.Token));

                var crashDone = new TaskCompletionSource<bool>();
                var crash = new CrashMonitor();
                crash.Attach(proc);
                crash.OnProcessTerminated += report =>
                {
                    log.WriteLine($"[{report.Timestamp:dd-MM-yyyy HH:mm:ss}] [TERMINATED] {report.ProcessName} (PID {report.Pid}) | {report.ExitClassification} | {report.QuickSummary}");
                    if (report.ExitCode != 0)
                    {
                        _ = WebhookClient.PostEventAsync(cfg.WebhookUrl, new
                        {
                            EventType = "APP_CRASH",
                            ClientId = clientId,
                            Host = Environment.MachineName,
                            TimestampUtc = DateTime.UtcNow,
                            report.ProcessName,
                            report.Pid,
                            report.ExitCode,
                            report.ExitClassification,
                            report.QuickSummary,
                            report.SystemAtCrash,
                            report.CleanDeveloperDetails
                        });
                    }
                    instanceCts.Cancel();
                    crashDone.TrySetResult(true);
                };

                string? gw = ProcessNetworkTracker.GetDefaultGatewayIp();
                try
                {
                    while (!instanceCts.Token.IsCancellationRequested)
                    {
                        var sys = SystemResourceMonitor.CaptureSnapshot(250);
                        var net = NetworkHealthMonitor.CheckActiveLink();
                        int pingThreshold = net.InterfaceType == "Wi-Fi" ? cfg.WifiPingWarnMs : cfg.EthernetPingWarnMs;

                        long? gwPing = null;
                        if (gw != null)
                        {
                            try { using var p = new Ping(); var r = await p.SendPingAsync(gw, 1000); if (r.Status == IPStatus.Success) gwPing = r.RoundtripTime; } catch { }
                        }

                        if (cfg.BoostEnabled) booster.EnforceAntiEfficiencyModeOnTree(proc.Id, true);
                        if (cfg.TurboBoostEnabled) turbo.Activate(proc.Id, true);
                        var health = AppDiagnostics.InspectProcess(proc.Id);

                        string status = "OK";
                        if (sys.IsRamCritical) status = "PC_RAM_EXHAUSTED";
                        else if (sys.IsCpuSaturated) status = "PC_CPU_SATURATED";
                        else if (health.IsUiHung) status = "APP_UI_FROZEN";
                        else if (health.GdiObjects > 7000) status = "GDI_LEAK_WARNING";
                        else if (net.IsDegraded || gwPing == null || gwPing > pingThreshold) status = "NETWORK_DEGRADED";

                        log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [{clientId}] {sys.ToShortString()} | Net:{net.ToShortString()} GW:{gwPing?.ToString() ?? "ERR"}ms | AppRAM:{health.PrivateMemoryMb}MB GDI:{health.GdiObjects} --> [{status}]");

                        _ = WebhookClient.PostEventAsync(cfg.WebhookUrl, new
                        {
                            EventType = "HEARTBEAT",
                            ClientId = clientId,
                            Host = Environment.MachineName,
                            Process = proc.ProcessName,
                            TimestampUtc = DateTime.UtcNow,
                            Status = status,
                            sys.SystemCpuPercent,
                            sys.AvailableRamGb,
                            sys.RamLoadPercent,
                            GatewayPingMs = gwPing,
                            Network = net.ToShortString(),
                            AppRamMb = health.PrivateMemoryMb,
                            health.GdiObjects,
                            health.IsUiHung
                        });

                        await Task.Delay(TimeSpan.FromSeconds(60), instanceCts.Token);
                    }
                }
                catch { }

                if (!cts.Token.IsCancellationRequested)
                    await Task.WhenAny(crashDone.Task, Task.Delay(4000, cts.Token));
            }

            turbo.Revert();
            if (!cfg.AutoReattach) break;
        }
    }
}



