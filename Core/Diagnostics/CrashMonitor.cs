using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.RegularExpressions;
using WinPulse.Core.Hardware;

namespace WinPulse.Core.Diagnostics;

public record CrashReport(
    DateTime Timestamp,
    string ProcessName,
    int Pid,
    int ExitCode,
    string ExitClassification,
    string QuickSummary,
    SystemResourceSnapshot SystemAtCrash,
    string CleanDeveloperDetails
);

public class CrashMonitor
{
    public event Action<CrashReport>? OnProcessTerminated;

    public void Attach(Process targetProcess)
    {
        string procName = targetProcess.ProcessName;
        int pid = targetProcess.Id;

        targetProcess.EnableRaisingEvents = true;
        targetProcess.Exited += async (_, _) =>
        {
            int exitCode = -1;
            try { exitCode = targetProcess.ExitCode; } catch { }

            DateTime crashTime = DateTime.Now;
            var sysSnapshot = SystemResourceMonitor.CaptureSnapshot(150);
            string classification = ClassifyExitCode(exitCode);

            await Task.Delay(2500);
            var (summary, details) = QueryWindowsCrashEvents(procName, crashTime.AddSeconds(-30));

            var report = new CrashReport(
                crashTime, procName, pid, exitCode, classification, summary, sysSnapshot, details);

            OnProcessTerminated?.Invoke(report);
        };
    }

    private static string ClassifyExitCode(int code)
    {
        uint uCode = unchecked((uint)code);
        return uCode switch
        {
            0x00000000 => "Normal Exit (Closed cleanly)",
            0xC0000005 => "CRASH: Access Violation (Invalid memory read/write)",
            0xC00000FD => "CRASH: Stack Overflow (Likely infinite recursion)",
            0xC0000409 => "CRASH: Stack Buffer Overrun / FailFast",
            0xC000041D => "CRASH: Fatal User Callback Exception (Often GDI/User Object limit 10,000 or UI callback fault)",
            0xC0000374 => "CRASH: Heap Corruption",
            0xC0000017 or 0x8007000E => "CRASH: Out of Memory (PC or Process memory exhausted)",
            0xE0434352 => "CRASH: Unhandled .NET Exception",
            0xCFFFFFFF => "KILLED: Application Hang (Closed by Windows/User after freezing)",
            0xC000013A => "Terminated by Ctrl+C / Console Close",
            0x40010004 => "Terminated during Windows Shutdown",
            1 => "Forced Exit / TaskKill / Generic Error (ExitCode = 1)",
            _ => $"Abnormal Exit (Code: {code} / 0x{uCode:X8})"
        };
    }

    private static (string Summary, string Details) QueryWindowsCrashEvents(string processName, DateTime sinceLocal)
    {
        var sb = new StringBuilder();
        var highlights = new List<string>();
        string sinceUtc = sinceLocal.ToUniversalTime().ToString("o");

        string xpath = $"*[System[(EventID=1000 or EventID=1002 or EventID=1026 or EventID=1001) and TimeCreated[@SystemTime>='{sinceUtc}']]]";

        try
        {
            var query = new EventLogQuery("Application", PathType.LogName, xpath);
            using var reader = new EventLogReader(query);

            EventRecord? record;
            while ((record = reader.ReadEvent()) != null)
            {
                using (record)
                {
                    string desc = record.FormatDescription() ?? string.Empty;
                    if (!desc.Contains(processName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (record.Id == 1026) // .NET Runtime (English + full Stack Trace)
                    {
                        var exMatch = Regex.Match(desc, @"Exception Info:[ \t]*([^\r\n]+)");
                        if (exMatch.Success && !string.IsNullOrWhiteSpace(exMatch.Groups[1].Value))
                            highlights.Add(exMatch.Groups[1].Value.Trim());

                        sb.AppendLine($"  [.NET Runtime Crash @ {record.TimeCreated:dd-MM-yyyy HH:mm:ss}]");
                        sb.AppendLine("  " + desc.Trim().Replace("\n", "\n  "));
                    }
                    else if (record.Id == 1000 && record.Properties.Count >= 12) // Language-independent English card
                    {
                        string app = record.Properties[0]?.Value?.ToString() ?? "N/A";
                        string ver = record.Properties[1]?.Value?.ToString() ?? "N/A";
                        string mod = record.Properties[3]?.Value?.ToString() ?? "N/A";
                        string code = record.Properties[6]?.Value?.ToString() ?? "N/A";
                        string offset = record.Properties[7]?.Value?.ToString() ?? "N/A";
                        string modPath = record.Properties[11]?.Value?.ToString() ?? "N/A";

                        highlights.Add($"Module: {mod} | Code: 0x{code} | Offset: 0x{offset}");
                        sb.AppendLine($"  [Windows App Error 1000 @ {record.TimeCreated:dd-MM-yyyy HH:mm:ss}]");
                        sb.AppendLine($"  App: {app} v{ver} | Faulting Module: {mod} ({modPath})");
                        sb.AppendLine($"  Exception Code: 0x{code} | Fault Offset: 0x{offset}");
                    }
                    else if (record.Id == 1002)
                    {
                        highlights.Add("Windows Event 1002: Application Hang (Terminated while unresponsive)");
                        sb.AppendLine($"  [Application Hang 1002 @ {record.TimeCreated:dd-MM-yyyy HH:mm:ss}] Stopped interacting with Windows.");
                    }
                    else if (record.Id == 1001) // Extract only P9 & Archive path, skip temp file noise
                    {
                        var p9Match = Regex.Match(desc, @"P9:[ \t]*([^\r\n]+)");
                        if (p9Match.Success && !string.IsNullOrWhiteSpace(p9Match.Groups[1].Value))
                            highlights.Add($"WER Exception: {p9Match.Groups[1].Value.Trim()}");

                        var archiveMatch = Regex.Match(desc, @"(\\\\\?\\C:\\ProgramData\\Microsoft\\Windows\\WER\\ReportArchive\\[^\r\n]+)");
                        if (archiveMatch.Success)
                            sb.AppendLine($"  [WER Dump Archive] {archiveMatch.Groups[1].Value.Trim()}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  [Failed to read Event Log: {ex.Message}]");
        }

        string summary = highlights.Count > 0
            ? string.Join(" | ", highlights.Distinct())
            : "No crash event recorded (closed normally or terminated externally).";

        string details = sb.Length > 0 ? sb.ToString().TrimEnd() : "  (No additional crash dump details)";
        return (summary, details);
    }
}
