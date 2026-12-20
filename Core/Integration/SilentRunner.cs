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
        catch { /* لا يوقف المراقبة أبداً إذا كان السيرفر غير متاح */ }
    }
}

public static class SilentRunner
{
    public static async Task RunAsync(AppConfig cfg)
    {
        using var log = new DailyLogWriter();
        var booster = new ResourceBooster();
        using var cts = new CancellationTokenSource();

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SILENT AGENT] Started for '{cfg.TargetProcessName}' | Webhook: {(string.IsNullOrWhiteSpace(cfg.WebhookUrl) ? "OFF" : "ON")}");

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
                log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [ATTACHED] Tracking {proc.ProcessName} (PID {proc.Id})");

                if (cfg.BoostEnabled)
                {
                    try { booster.ApplyBoost(proc.Id, true, true, cfg.UltimatePowerPlanGuid); } catch { }
                }

                var freeze = new FreezeWatchdog();
                freeze.OnFreezeStarted += ev =>
                {
                    log.WriteLine($"[{ev.StartTime:dd-MM-yyyy HH:mm:ss}] [UI FREEZE STARTED] {proc.ProcessName} | Cause: {ev.LikelyCause} | {ev.SystemState.ToShortString()}");
                    _ = WebhookClient.PostEventAsync(cfg.WebhookUrl, new
                    {
                        EventType = "UI_FREEZE",
                        Host = Environment.MachineName,
                        Process = proc.ProcessName,
                        ev.StartTime,
                        ev.LikelyCause,
                        ev.SystemState.SystemCpuPercent,
                        ev.SystemState.AvailableRamGb,
                        ev.AppRamMb,
                        ev.GdiObjects
                    });
                };
                _ = Task.Run(() => freeze.RunAsync(proc.Id, instanceCts.Token));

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
                            Host = Environment.MachineName,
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
                        long? gwPing = null;
                        if (gw != null)
                        {
                            try { using var p = new Ping(); var r = await p.SendPingAsync(gw, 1000); if (r.Status == IPStatus.Success) gwPing = r.RoundtripTime; } catch { }
                        }

                        if (cfg.BoostEnabled) booster.EnforceAntiEfficiencyMode(proc.Id, true);
                        var health = AppDiagnostics.InspectProcess(proc.Id);
                        log.WriteLine($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] {sys.ToShortString()} | Net:{net.ToShortString()} GW:{gwPing?.ToString() ?? "ERR"}ms | AppRAM:{health.PrivateMemoryMb}MB GDI:{health.GdiObjects}");
                        await Task.Delay(TimeSpan.FromSeconds(60), instanceCts.Token);
                    }
                }
                catch { }

                if (!cts.Token.IsCancellationRequested)
                    await Task.WhenAny(crashDone.Task, Task.Delay(4000, cts.Token));
            }

            if (!cfg.AutoReattach) break;
        }
    }
}

