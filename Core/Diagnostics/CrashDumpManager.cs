using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinPulse.Core.Diagnostics;

public record CrashDumpCaptureResult(
    string? DumpFilePath,
    double DumpSizeMb,
    string? CopiedWerPath
);

public static class CrashDumpManager
{
    private const string LocalDumpsBasePath = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps";

    public static string NormalizeExeName(string processOrExeName)
    {
        if (string.IsNullOrWhiteSpace(processOrExeName))
            return string.Empty;

        string name = Path.GetFileName(processOrExeName.Trim());
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name += ".exe";

        return name;
    }

    public static (bool Success, string Message) EnableForExecutable(
        string processOrExeName,
        string dumpFolder,
        int dumpType = 2,
        int dumpCount = 5)
    {
        string exeName = NormalizeExeName(processOrExeName);
        if (string.IsNullOrWhiteSpace(exeName))
            return (false, "No target executable specified.");

        int safeType = (dumpType == 1 || dumpType == 2) ? dumpType : 2;
        int safeCount = Math.Clamp(dumpCount, 1, 50);

        try
        {
            Directory.CreateDirectory(dumpFolder);
            GrantFolderWriteAccess(dumpFolder);

            using var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var appKey = hklm64.CreateSubKey($@"{LocalDumpsBasePath}\{exeName}", writable: true);
            if (appKey == null)
                return (false, "Failed to create WER LocalDumps registry key.");

            appKey.SetValue("DumpFolder", dumpFolder, RegistryValueKind.ExpandString);
            appKey.SetValue("DumpType", safeType, RegistryValueKind.DWord);
            appKey.SetValue("DumpCount", safeCount, RegistryValueKind.DWord);

            string typeLabel = safeType == 2 ? "Full (2)" : "Mini (1)";
            return (true, $"WER LocalDumps armed for '{exeName}' | Type:{typeLabel} | Max:{safeCount} | Folder: {dumpFolder}");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges are required to enable Windows Local Crash Dumps (HKLM). Restart WinPulse as Administrator.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to enable LocalDumps: {ex.Message}");
        }
    }

    public static (bool Success, string Message) DisableForExecutable(string processOrExeName)
    {
        string exeName = NormalizeExeName(processOrExeName);
        if (string.IsNullOrWhiteSpace(exeName))
            return (true, "No target executable to clean up.");

        try
        {
            using var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var baseKey = hklm64.OpenSubKey(LocalDumpsBasePath, writable: true);
            if (baseKey != null && baseKey.GetSubKeyNames().Any(n => n.Equals(exeName, StringComparison.OrdinalIgnoreCase)))
                baseKey.DeleteSubKeyTree(exeName, throwOnMissingSubKey: false);

            return (true, $"WER LocalDumps disabled for '{exeName}'.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges are required to remove WER LocalDumps registry entry.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to disable LocalDumps: {ex.Message}");
        }
    }

    public static bool IsEnabledForExecutable(string processOrExeName, out string? configuredFolder, out int configuredType)
    {
        configuredFolder = null;
        configuredType = 0;

        string exeName = NormalizeExeName(processOrExeName);
        if (string.IsNullOrWhiteSpace(exeName)) return false;

        try
        {
            using var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var appKey = hklm64.OpenSubKey($@"{LocalDumpsBasePath}\{exeName}", writable: false);
            if (appKey == null) return false;

            configuredFolder = appKey.GetValue("DumpFolder")?.ToString();
            configuredType = Convert.ToInt32(appKey.GetValue("DumpType") ?? 1);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<CrashDumpCaptureResult> CollectCrashArtifactsAsync(
        string processOrExeName,
        int crashedPid,
        string dumpFolder,
        DateTime crashTime,
        string? developerDetails = null,
        CancellationToken ct = default)
    {
        string exeName = NormalizeExeName(processOrExeName);
        string? copiedWer = TryCopyWerReportFromDetails(developerDetails, dumpFolder, exeName, crashedPid);
        string? dumpPath = await WaitForCrashDumpAsync(exeName, crashedPid, dumpFolder, crashTime, ct);

        double sizeMb = 0;
        if (!string.IsNullOrWhiteSpace(dumpPath) && File.Exists(dumpPath))
        {
            try { sizeMb = Math.Round(new FileInfo(dumpPath).Length / 1024.0 / 1024.0, 2); }
            catch { }
        }

        return new CrashDumpCaptureResult(dumpPath, sizeMb, copiedWer);
    }

    public static async Task<string?> WaitForCrashDumpAsync(
        string processOrExeName,
        int crashedPid,
        string dumpFolder,
        DateTime crashTime,
        CancellationToken ct = default,
        int maxWaitSeconds = 12)
    {
        if (string.IsNullOrWhiteSpace(dumpFolder) || !Directory.Exists(dumpFolder))
            return null;

        string exeName = NormalizeExeName(processOrExeName);
        string exactName = $"{exeName}.{crashedPid}.dmp";
        DateTime thresholdUtc = crashTime.ToUniversalTime().AddSeconds(-8);
        var sw = Stopwatch.StartNew();

        while (sw.Elapsed.TotalSeconds < maxWaitSeconds && !ct.IsCancellationRequested)
        {
            string exactPath = Path.Combine(dumpFolder, exactName);
            string? candidate = File.Exists(exactPath) ? exactPath : null;

            if (candidate == null)
            {
                try
                {
                    candidate = Directory.EnumerateFiles(dumpFolder, $"{exeName}.*.dmp")
                        .Select(f => new FileInfo(f))
                        .Where(fi => fi.LastWriteTimeUtc >= thresholdUtc)
                        .OrderByDescending(fi => fi.LastWriteTimeUtc)
                        .FirstOrDefault()?.FullName;
                }
                catch { }
            }

            if (candidate != null && IsFileReadyForRead(candidate))
                return candidate;

            try { await Task.Delay(500, ct); }
            catch (TaskCanceledException) { break; }
        }

        return null;
    }

    public static string? TryCopyWerReportFromDetails(
        string? developerDetails,
        string dumpFolder,
        string processOrExeName,
        int crashedPid)
    {
        if (string.IsNullOrWhiteSpace(developerDetails)) return null;

        var match = Regex.Match(developerDetails, @"\[WER Dump Archive\]\s*(.+)");
        if (!match.Success) return null;

        string archiveDir = match.Groups[1].Value.Trim();
        if (archiveDir.StartsWith(@"\\?\", StringComparison.Ordinal))
            archiveDir = archiveDir[4..];

        string sourceWer = Path.Combine(archiveDir, "Report.wer");
        if (!File.Exists(sourceWer)) return null;

        try
        {
            Directory.CreateDirectory(dumpFolder);
            string exeName = NormalizeExeName(processOrExeName);
            string destWer = Path.Combine(dumpFolder, $"{exeName}.{crashedPid}.wer");
            File.Copy(sourceWer, destWer, overwrite: true);
            return destWer;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsFileReadyForRead(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// يمنح مجموعة BUILTIN\Users (*S-1-5-32-545) صلاحية الكتابة في مجلد الـ Dumps بلغة مستقلة عن لغة ويندوز
    /// حتى يتمكن أي تطبيق غير مرتفع الصلاحية من كتابة ملف الـ .dmp عند الانهيار
    /// </summary>
    private static void GrantFolderWriteAccess(string folderPath)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "icacls.exe",
                Arguments = $"\"{folderPath}\" /grant *S-1-5-32-545:(OI)(CI)M /Q",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(3000);
        }
        catch { }
    }
}
