using System.Text;

namespace WinPulse.Core.Storage;

public sealed class DailyLogWriter : IDisposable
{
    private readonly string _logsDirectory;
    private readonly object _lock = new();
    private StreamWriter? _writer;
    private string _currentDateStamp = "";

    public string CurrentLogPath { get; private set; } = "";
    public string LogsDirectory => _logsDirectory;

    public DailyLogWriter(string? customDirectory = null)
    {
        _logsDirectory = customDirectory ?? Path.Combine(AppContext.BaseDirectory, "Logs");
        Directory.CreateDirectory(_logsDirectory);
        EnsureCurrentDayWriter();
    }

    public void WriteLine(string line)
    {
        lock (_lock)
        {
            EnsureCurrentDayWriter();
            _writer?.WriteLine(line);
            _writer?.Flush();
        }
    }

    private void EnsureCurrentDayWriter()
    {
        string today = DateTime.Now.ToString("dd-MM-yyyy");
        if (_writer != null && _currentDateStamp == today)
            return;

        _writer?.Flush();
        _writer?.Dispose();

        _currentDateStamp = today;
        CurrentLogPath = Path.Combine(_logsDirectory, $"WinPulse_{today}.log");

        var fs = new FileStream(CurrentLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Flush();
            _writer?.Dispose();
            _writer = null;
        }
    }
}
