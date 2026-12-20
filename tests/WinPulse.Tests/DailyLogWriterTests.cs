using WinPulse.Core.Storage;
using Xunit;

namespace WinPulse.Tests;

public class DailyLogWriterTests : IDisposable
{
    private readonly string _tempDir;

    public DailyLogWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinPulse_LogTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void WriteLine_FlushesImmediatelyAndAllowsConcurrentRead()
    {
        using var writer = new DailyLogWriter(_tempDir);
        string expectedLine = "[TEST] Concurrent read check line";

        writer.WriteLine(expectedLine);

        Assert.True(File.Exists(writer.CurrentLogPath));

        // يجب أن يتمكن المستخدم من فتح وقراءة اللوغ بينما WinPulse ما زال يكتب فيه
        using var fs = new FileStream(writer.CurrentLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs);
        string content = sr.ReadToEnd();

        Assert.Contains(expectedLine, content);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
