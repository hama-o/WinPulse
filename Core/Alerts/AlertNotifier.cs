using Microsoft.Toolkit.Uwp.Notifications;

namespace WinPulse.Core.Alerts;

public class AlertNotifier
{
    private readonly Dictionary<string, DateTime> _lastSent = new();
    private readonly TimeSpan _cooldown = TimeSpan.FromSeconds(60);
    private volatile bool _alertsEnabled = true;

    public bool AlertsEnabled
    {
        get => _alertsEnabled;
        set => _alertsEnabled = value;
    }

    public void SendWarning(string alertKey, string title, string message, bool bypassCooldown = false)
    {
        if (!_alertsEnabled) return;

        if (!bypassCooldown && _lastSent.TryGetValue(alertKey, out var last) && DateTime.Now - last < _cooldown)
            return;

        _lastSent[alertKey] = DateTime.Now;

        try
        {
            new ToastContentBuilder()
                .AddText($"⚠️ {title}")
                .AddText(message)
                .Show();
        }
        catch { }
    }
}
