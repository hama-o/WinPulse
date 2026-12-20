using WinPulse.Core.Storage;
using Xunit;

namespace WinPulse.Tests;

public class ExternalLogTailerTests : IDisposable
{
    private readonly string _tempDir;

    public ExternalLogTailerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinPulse_TailTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Tailer_CapturesOnlyAppendedLinesAndHandlesRotation()
    {
        string externalLog = Path.Combine(_tempDir, "target_app.log");
        await File.WriteAllTextAsync(externalLog, "OLD_LINE_BEFORE_START\n");

        var captured = new List<string>();
        var tailer = new ExternalLogTailer();
        tailer.OnNewLogLine += line => { lock (captured) captured.Add(line); };

        using var cts = new CancellationTokenSource();
        var runTask = Task.Run(() => tailer.RunAsync(externalLog, cts.Token));

        await Task.Delay(300);
        await File.AppendAllTextAsync(externalLog, "NEW_SQL_TIMEOUT_ERROR\n");
        await Task.Delay(1300);

        // محاكاة تدوير ملف اللوغ (Rotation / Truncate)
        await File.WriteAllTextAsync(externalLog, "ROTATED_FRESH_ERROR\n");
        await Task.Delay(1300);

        cts.Cancel();
        await runTask;

        Assert.DoesNotContain("OLD_LINE_BEFORE_START", captured);
        Assert.Contains("NEW_SQL_TIMEOUT_ERROR", captured);
        Assert.Contains("ROTATED_FRESH_ERROR", captured);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}

