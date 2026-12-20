using System.IO.Compression;
using System.Text;
using WinPulse.Core.Security;
using Xunit;

namespace WinPulse.Tests;

public class LogPackagerTests : IDisposable
{
    private readonly string _tempDir;
    private const string Secret = "UnitTest-Secret-Key-2026";

    public LogPackagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinPulse_Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CreateAndVerifySignedZip_ValidArchive_ReturnsValid()
    {
        string logPath = Path.Combine(_tempDir, "WinPulse_20-12-2026.log");
        File.WriteAllText(logPath, "[20-12-2026 10:00:00] SysCPU:15% | GW:2ms --> [OK]\n");

        string zipPath = LogPackager.CreateSignedZip(logPath, Secret);
        var (isValid, report) = LogPackager.VerifySignedZip(zipPath, Secret);

        Assert.True(isValid, report);
        Assert.Contains("VALID (Untampered)", report);
    }

    [Fact]
    public void VerifySignedZip_ModifiedLogByte_DetectsTampering()
    {
        string logPath = Path.Combine(_tempDir, "WinPulse_20-12-2026.log");
        File.WriteAllText(logPath, "[20-12-2026 10:00:00] GW:90ms --> [CAUSE: LOCAL WIFI/CABLE]\n");

        string zipPath = LogPackager.CreateSignedZip(logPath, Secret);

        // محاكاة تلاعب المستخدم بتعديل حرف واحد داخل اللوغ لإخفاء ضعف الواي فاي
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("WinPulse_20-12-2026.log")!;
            entry.Delete();
            var tampered = archive.CreateEntry("WinPulse_20-12-2026.log");
            using var sw = new StreamWriter(tampered.Open(), Encoding.UTF8);
            sw.Write("[20-12-2026 10:00:00] GW:01ms --> [OK]\n");
        }

        var (isValid, report) = LogPackager.VerifySignedZip(zipPath, Secret);

        Assert.False(isValid);
        Assert.Contains("TAMPERED", report);
    }

    [Fact]
    public void VerifySignedZip_WrongSecretKey_DetectsForgery()
    {
        string logPath = Path.Combine(_tempDir, "WinPulse_20-12-2026.log");
        File.WriteAllText(logPath, "Original diagnostic line\n");

        string zipPath = LogPackager.CreateSignedZip(logPath, Secret);
        var (isValid, report) = LogPackager.VerifySignedZip(zipPath, "Wrong-Secret-Key");

        Assert.False(isValid);
        Assert.Contains("TAMPERED", report);
    }

    [Fact]
    public void VerifySignedZip_MissingSignatureManifest_FailsVerification()
    {
        string logPath = Path.Combine(_tempDir, "WinPulse_20-12-2026.log");
        File.WriteAllText(logPath, "Log content\n");

        string zipPath = LogPackager.CreateSignedZip(logPath, Secret);

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update))
        {
            archive.GetEntry("signature.json")?.Delete();
        }

        var (isValid, report) = LogPackager.VerifySignedZip(zipPath, Secret);

        Assert.False(isValid);
        Assert.Contains("missing", report, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
