using WinPulse.Core.Diagnostics;
using Xunit;

namespace WinPulse.Tests;

public class CrashDumpManagerTests : IDisposable
{
    private readonly string _tempDir;

    public CrashDumpManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinPulse_DumpTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData("MyApp", "MyApp.exe")]
    [InlineData("test test", "test test.exe")]
    [InlineData("test test.exe", "test test.exe")]
    [InlineData(@"C:\Program Files\Vendor\My App.exe", "My App.exe")]
    public void NormalizeExeName_HandlesSpacesAndPaths(string input, string expected)
    {
        Assert.Equal(expected, CrashDumpManager.NormalizeExeName(input));
    }

    [Fact]
    public async Task WaitForCrashDumpAsync_DetectsMatchingPidDump()
    {
        string fakeDump = Path.Combine(_tempDir, "test test.exe.15004.dmp");
        File.WriteAllBytes(fakeDump, new byte[4096]);

        string? found = await CrashDumpManager.WaitForCrashDumpAsync(
            "test test", 15004, _tempDir, DateTime.Now, maxWaitSeconds: 2);

        Assert.Equal(fakeDump, found);
    }

    [Fact]
    public void TryCopyWerReportFromDetails_CopiesWerBesideDumps()
    {
        string archiveDir = Path.Combine(_tempDir, "WerArchive");
        Directory.CreateDirectory(archiveDir);
        File.WriteAllText(Path.Combine(archiveDir, "Report.wer"), "Version=1\nEventType=BEX64");

        string details = $"  [WER Dump Archive] \\\\?\\{archiveDir}\n";
        string dumpOut = Path.Combine(_tempDir, "CrashDumps");

        string? copied = CrashDumpManager.TryCopyWerReportFromDetails(details, dumpOut, "test test", 15004);

        Assert.NotNull(copied);
        Assert.True(File.Exists(copied));
        Assert.EndsWith("test test.exe.15004.wer", copied, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
