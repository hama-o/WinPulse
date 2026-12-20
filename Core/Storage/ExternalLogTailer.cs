namespace WinPulse.Core.Storage;

public sealed class ExternalLogTailer
{
    public event Action<string>? OnNewLogLine;

    public async Task RunAsync(string filePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        long lastPosition = 0;
        if (File.Exists(filePath))
        {
            try { lastPosition = new FileInfo(filePath).Length; } catch { }
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length < lastPosition) lastPosition = 0; // الملف تم تدويره

                    if (fs.Length > lastPosition)
                    {
                        fs.Seek(lastPosition, SeekOrigin.Begin);
                        using var reader = new StreamReader(fs);
                        string? line;
                        while ((line = await reader.ReadLineAsync(ct)) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(line))
                                OnNewLogLine?.Invoke(line.Trim());
                        }
                        lastPosition = fs.Position;
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }

            try { await Task.Delay(1000, ct); }
            catch (TaskCanceledException) { break; }
        }
    }
}
