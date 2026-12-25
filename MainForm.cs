using System.Collections.Specialized;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using WinPulse.Core.Alerts;
using WinPulse.Core.Config;
using WinPulse.Core.Diagnostics;
using WinPulse.Core.Hardware;
using WinPulse.Core.Input;
using WinPulse.Core.Integration;
using WinPulse.Core.Network;
using WinPulse.Core.Security;
using WinPulse.Core.Storage;

namespace WinPulse;

public class MainForm : Form
{
    private record ProcessItem(int Pid, string Name, string DisplayText, Icon? AppIcon)
    {
        public override string ToString() => DisplayText;
    }

    private readonly ComboBox _cmbProcesses = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = 22,
        Width = 380
    };
    private readonly Button _btnRefresh = new() { Text = "Refresh", Width = 72, Height = 28 };
    private readonly CheckBox _chkShowBg = new() { Text = "Background Apps", AutoSize = true };
    private readonly Button _btnConfig = new() { Text = "Config ▾", Width = 86, Height = 28 };
    private readonly Button _btnAbout = new() { Text = "About / Guide", Width = 104, Height = 28 };

    private readonly Button _btnToggleMonitor = new() { Text = "Start Monitoring", Width = 132, Height = 32, BackColor = Color.FromArgb(0, 120, 212), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    private readonly CheckBox _chkBoost = new() { Text = "Boost (P-Cores)", AutoSize = true };
    private readonly CheckBox _chkAutoReattach = new() { Text = "Auto-Reattach", AutoSize = true, Checked = true };
    private readonly CheckBox _chkAutoStart = new() { Text = "Auto-Start", AutoSize = true, Checked = true };
    private readonly CheckBox _chkAlerts = new() { Text = "Popup Alerts", AutoSize = true, Checked = true };
    private readonly CheckBox _chkHudOverlay = new() { Text = "Always on Top (HUD)", AutoSize = true, ForeColor = Color.FromArgb(0, 120, 212), Font = new Font("Segoe UI", 8.8f, FontStyle.Bold) };
    private readonly CheckBox _chkCrashDump = new() { Text = "Crash Dumps (.dmp)", AutoSize = true, ForeColor = Color.FromArgb(136, 23, 152), Font = new Font("Segoe UI", 8.8f, FontStyle.Bold) };
    private readonly CheckBox _chkTurbo = new() { Text = "Turbo (0.5ms + Isolate BG)", AutoSize = true, ForeColor = Color.DarkRed, Font = new Font("Segoe UI", 8.8f, FontStyle.Bold) };

    private readonly Button _btnSendLog = new() { Text = "Send Log (ZIP)", Width = 104, Height = 32, BackColor = Color.FromArgb(16, 124, 16), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    private readonly Button _btnVerifyZip = new() { Text = "Verify ZIP", Width = 78, Height = 32 };
    private readonly Button _btnOpenLog = new() { Text = "Open Log", Width = 74, Height = 32 };
    private readonly Button _btnHideTray = new() { Text = "To Tray", Width = 66, Height = 32 };

    private readonly Label _lblStatus = new() { Text = "Status: Idle", AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
    private readonly Label _lblMetrics = new() { Text = "SysCPU: -- | AvailRAM: -- | Net: -- | AppRAM: -- | GDI: --", AutoSize = true, ForeColor = Color.DimGray };

    private readonly RichTextBox _txtLog = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BackColor = Color.FromArgb(24, 24, 28),
        ForeColor = Color.Gainsboro,
        Font = new Font("Consolas", 9.2f),
        BorderStyle = BorderStyle.None
    };

    private readonly ContextMenuStrip _configMenu = new();
    private readonly ToolStripMenuItem _configPathItem = new() { Enabled = false };
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayAlertsItem;
    private readonly ToolStripMenuItem _trayHudItem;
    private readonly HudOverlayForm _hudOverlay = new();
    private readonly ResourceBooster _booster = new();
    private readonly TurboBooster _turboBooster = new();
    private readonly AlertNotifier _notifier = new();
    private readonly UserClickTracker _clickTracker = new();

    private AppConfig _config = AppConfig.Load();
    private DailyLogWriter? _logWriter;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _instanceCts;

    private string? _targetProcessName;
    private int? _activePid;
    private bool _isMonitoring;
    private bool _suppressConfigSave;

    private volatile bool _boostEnabled;
    private volatile bool _turboEnabled;
    private volatile bool _autoReattachEnabled = true;
    private volatile bool _crashDumpEnabled;
    private string? _armedCrashDumpExe;

    public MainForm()
    {
        Text = "WinPulse - App & Network Forensic Monitor";
        Width = 980;
        Height = 590;
        MinimumSize = new Size(940, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9f);

        var topPanel = new Panel { Dock = DockStyle.Top, Height = 146, Padding = new Padding(12, 10, 12, 6) };

        var lblTarget = new Label { Text = "Target App:", Left = 12, Top = 15, AutoSize = true };
        _cmbProcesses.Left = 84; _cmbProcesses.Top = 10;
        _btnRefresh.Left = 472; _btnRefresh.Top = 10;
        _chkShowBg.Left = 554; _chkShowBg.Top = 15;
        _btnConfig.Left = 708; _btnConfig.Top = 10;
        _btnAbout.Left = 800; _btnAbout.Top = 10;

        _btnToggleMonitor.Left = 12; _btnToggleMonitor.Top = 50;
        _chkBoost.Left = 152; _chkBoost.Top = 57;
        _chkAutoReattach.Left = 266; _chkAutoReattach.Top = 57;
        _chkAutoStart.Left = 374; _chkAutoStart.Top = 57;
        _chkAlerts.Left = 460; _chkAlerts.Top = 57;

        _btnSendLog.Left = 564; _btnSendLog.Top = 50;
        _btnVerifyZip.Left = 674; _btnVerifyZip.Top = 50;
        _btnOpenLog.Left = 758; _btnOpenLog.Top = 50;
        _btnHideTray.Left = 838; _btnHideTray.Top = 50;

        _lblStatus.Left = 12; _lblStatus.Top = 94;
        _lblMetrics.Left = 12; _lblMetrics.Top = 118;
        _chkHudOverlay.Left = 800; _chkHudOverlay.Top = 92;
        _chkCrashDump.Left = 650; _chkCrashDump.Top = 92;
        _chkTurbo.Left = 448; _chkTurbo.Top = 92;

        // قائمة زر Config
        _configMenu.Items.Add(_configPathItem);
        _configMenu.Items.Add(new ToolStripSeparator());
        _configMenu.Items.Add("Load Config File (.json)...", null, (_, _) => LoadExternalConfigDialog());
        _configMenu.Items.Add("Edit Current Config (Notepad)", null, (_, _) => EditCurrentConfigInNotepad());
        _configMenu.Items.Add("Reload Current Config", null, (_, _) => ReloadCurrentConfig());
        _configMenu.Items.Add(new ToolStripSeparator());
        _configMenu.Items.Add("Open Crash Dumps Folder", null, (_, _) => OpenCrashDumpsFolder());
        _configMenu.Items.Add("Choose Crash Dumps Folder...", null, (_, _) => ChooseCrashDumpsFolderDialog());
        var dumpTypeMenuItem = new ToolStripMenuItem("Crash Dump Type: Full (click to switch to Mini)");
        dumpTypeMenuItem.Click += (_, _) => ToggleCrashDumpType();
        _configMenu.Items.Add(dumpTypeMenuItem);
        _configMenu.Opening += (_, _) =>
        {
            dumpTypeMenuItem.Text = _config.CrashDumpType == 2
                ? "Crash Dump Type: Full (Switch to Mini)"
                : "Crash Dump Type: Mini (Switch to Full)";
        };
        _configMenu.Opening += (_, _) => _configPathItem.Text = $"Active: {AppConfig.DefaultPath}";
        _btnConfig.Click += (_, _) => _configMenu.Show(_btnConfig, new Point(0, _btnConfig.Height));

        _cmbProcesses.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= _cmbProcesses.Items.Count) return;
            e.DrawBackground();
            if (_cmbProcesses.Items[e.Index] is ProcessItem item)
            {
                var iconToDraw = item.AppIcon ?? SystemIcons.Application;
                int iconSize = 16;
                int iconY = e.Bounds.Top + (e.Bounds.Height - iconSize) / 2;
                e.Graphics.DrawIcon(iconToDraw, new Rectangle(e.Bounds.Left + 4, iconY, iconSize, iconSize));

                var textRect = new Rectangle(e.Bounds.Left + 26, e.Bounds.Top, e.Bounds.Width - 28, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, item.DisplayText, e.Font, textRect, e.ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            e.DrawFocusRectangle();
        };

        topPanel.Controls.AddRange(new Control[]
        {
            lblTarget, _cmbProcesses, _btnRefresh, _chkShowBg, _btnConfig, _btnAbout,
            _btnToggleMonitor, _chkBoost, _chkTurbo, _chkAutoReattach, _chkAutoStart, _chkAlerts,
            _btnSendLog, _btnVerifyZip, _btnOpenLog, _btnHideTray,
            _chkCrashDump, _chkHudOverlay, _lblStatus, _lblMetrics
        });

        Controls.Add(_txtLog);
        Controls.Add(topPanel);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Show WinPulse", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add("Send Signed Log (ZIP)", null, (_, _) => SendSignedLog());
        trayMenu.Items.Add("Load Config File...", null, (_, _) => LoadExternalConfigDialog());
        trayMenu.Items.Add("About / User Guide", null, (_, _) => ShowAboutDialog());
        _trayAlertsItem = new ToolStripMenuItem("Popup Alerts (Sound & Toast)") { Checked = true, CheckOnClick = true };
        _trayAlertsItem.CheckedChanged += (_, _) => { _chkAlerts.Checked = _trayAlertsItem.Checked; };
        trayMenu.Items.Add(_trayAlertsItem);
        _trayHudItem = new ToolStripMenuItem("Always on Top (HUD)") { CheckOnClick = true };
        _trayHudItem.CheckedChanged += (_, _) => { _chkHudOverlay.Checked = _trayHudItem.Checked; };
        trayMenu.Items.Add(_trayHudItem);
        trayMenu.Items.Add("Stop & Exit", null, (_, _) => { StopMonitoring(); Application.Exit(); });

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "WinPulse Monitor",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _clickTracker.OnRageClickDetected += (clicks, duringFreeze) =>
        {
            string context = duringFreeze
                ? "DURING UI FREEZE! (Impatient clicking can trigger 'Not Responding' or queued crashes)"
                : "RAPID CLICKING ON APP WINDOW (Possible impatient user input)";
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [USER INPUT ALERT] {clicks} clicks in 2.5s on '{_targetProcessName}' — {context}", Color.Magenta);
        };

        _btnRefresh.Click += (_, _) => RefreshProcessList();
        _chkShowBg.CheckedChanged += (_, _) => RefreshProcessList();
        _btnAbout.Click += (_, _) => ShowAboutDialog();
        _btnToggleMonitor.Click += (_, _) => { if (_isMonitoring) StopMonitoring(); else StartMonitoringFromSelection(); };

        _chkBoost.CheckedChanged += (_, _) => { _boostEnabled = _chkBoost.Checked; SaveCurrentConfig(); HandleLiveBoostToggle(); };
        _chkTurbo.CheckedChanged += (_, _) => { _turboEnabled = _chkTurbo.Checked; SaveCurrentConfig(); HandleLiveTurboToggle(); };
        _chkAutoReattach.CheckedChanged += (_, _) => { _autoReattachEnabled = _chkAutoReattach.Checked; SaveCurrentConfig(); };
        _chkAutoStart.CheckedChanged += (_, _) => SaveCurrentConfig();
        _chkHudOverlay.CheckedChanged += (_, _) => { _trayHudItem.Checked = _chkHudOverlay.Checked; ToggleHudOverlay(_chkHudOverlay.Checked); SaveCurrentConfig(); };
        _hudOverlay.OnRequestRestoreMain += () => RestoreFromTray();
        _hudOverlay.OnHudClosedByUser += () => Ui(() => { _chkHudOverlay.Checked = false; });
        _chkCrashDump.CheckedChanged += (_, _) => { _crashDumpEnabled = _chkCrashDump.Checked; SaveCurrentConfig(); HandleCrashDumpToggle(); };
        _chkAlerts.CheckedChanged += (_, _) =>
        {
            _notifier.AlertsEnabled = _chkAlerts.Checked;
            _trayAlertsItem.Checked = _chkAlerts.Checked;
            SaveCurrentConfig();
            if (_isMonitoring)
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SYSTEM] Popup Alerts {(_chkAlerts.Checked ? "ENABLED" : "MUTED (Silent logging continues)")}", Color.LightGray);
        };

        _btnSendLog.Click += (_, _) => SendSignedLog();
        _btnVerifyZip.Click += (_, _) => VerifySignedZipDialog();
        _btnOpenLog.Click += (_, _) => OpenCurrentLog();
        _btnHideTray.Click += (_, _) => { Hide(); if (_notifier.AlertsEnabled) _trayIcon.ShowBalloonTip(2000, "WinPulse", "Running in background.", ToolTipIcon.Info); };

        FormClosing += (_, _) =>
        {
            StopMonitoring();
            DisposeProcessIcons();
            _clickTracker.Dispose();
            _trayIcon.Visible = false;
            _hudOverlay.Dispose();
            _trayIcon.Dispose();
        };

        RefreshProcessList();
        Shown += (_, _) => ApplyLoadedConfig(allowAutoStart: true);
    }

    private void LoadExternalConfigDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Select WinPulse Configuration File (.json)",
            Filter = "JSON Config (*.json)|*.json|All Files (*.*)|*.*"
        };

        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            string raw = File.ReadAllText(ofd.FileName);
            var parsed = JsonSerializer.Deserialize<AppConfig>(raw);
            if (parsed == null)
                throw new InvalidDataException("Config file is empty or invalid.");

            if (_isMonitoring) StopMonitoring();
            parsed.Save(AppConfig.DefaultPath);
            ApplyLoadedConfig(allowAutoStart: parsed.AutoStartOnLaunch);

            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CONFIG] Imported '{ofd.FileName}' -> saved to '{AppConfig.DefaultPath}' (Target: '{_config.TargetProcessName}', ClientId: '{_config.EffectiveClientId}')", Color.MediumSpringGreen);
            MessageBox.Show(
                $"Configuration loaded and saved to:\n{AppConfig.DefaultPath}\n\nTarget App: {(string.IsNullOrWhiteSpace(_config.TargetProcessName) ? "(none)" : _config.TargetProcessName)}\nClient ID: {_config.EffectiveClientId}",
                "WinPulse - Config Loaded", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Invalid configuration file:\n{ex.Message}", "WinPulse Config Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void EditCurrentConfigInNotepad()
    {
        if (!File.Exists(AppConfig.DefaultPath))
            _config.Save(AppConfig.DefaultPath);

        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{AppConfig.DefaultPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open Notepad: {ex.Message}", "WinPulse", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReloadCurrentConfig()
    {
        if (_isMonitoring) StopMonitoring();
        ApplyLoadedConfig(allowAutoStart: true);
        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CONFIG] Reloaded '{AppConfig.DefaultPath}' (Target: '{_config.TargetProcessName}', ClientId: '{_config.EffectiveClientId}')", Color.DeepSkyBlue);
    }

    private string? GetCurrentTargetExeName()
    {
        if (!string.IsNullOrWhiteSpace(_targetProcessName))
            return CrashDumpManager.NormalizeExeName(_targetProcessName);
        if (_cmbProcesses.SelectedItem is ProcessItem item && !string.IsNullOrWhiteSpace(item.Name))
            return CrashDumpManager.NormalizeExeName(item.Name);
        if (!string.IsNullOrWhiteSpace(_config.TargetProcessName))
            return CrashDumpManager.NormalizeExeName(_config.TargetProcessName);
        return null;
    }

    private void ArmCrashDumpForExe(string exeName)
    {
        var (ok, msg) = CrashDumpManager.EnableForExecutable(
            exeName,
            _config.EffectiveCrashDumpDirectory,
            _config.CrashDumpType,
            _config.CrashDumpCount);

        if (ok)
        {
            _armedCrashDumpExe = exeName;
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] {msg}", Color.MediumSpringGreen);
        }
        else
        {
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP ERROR] {msg}", Color.OrangeRed);
        }
    }

    private void HandleCrashDumpToggle()
    {
        if (_suppressConfigSave) return;

        string? exeName = GetCurrentTargetExeName();
        if (_crashDumpEnabled)
        {
            if (string.IsNullOrWhiteSpace(exeName))
            {
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] Enabled — will arm WER LocalDumps automatically once a Target App is attached.", Color.DeepSkyBlue);
                return;
            }

            var (ok, msg) = CrashDumpManager.EnableForExecutable(
                exeName,
                _config.EffectiveCrashDumpDirectory,
                _config.CrashDumpType,
                _config.CrashDumpCount);

            if (ok)
            {
                _armedCrashDumpExe = exeName;
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] {msg}", Color.MediumSpringGreen);
            }
            else
            {
                _suppressConfigSave = true;
                _chkCrashDump.Checked = false;
                _crashDumpEnabled = false;
                _suppressConfigSave = false;
                SaveCurrentConfig();
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP ERROR] {msg}", Color.OrangeRed);
                MessageBox.Show(msg, "WinPulse - Crash Dumps", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        else
        {
            string? toDisable = _armedCrashDumpExe ?? exeName;
            if (!string.IsNullOrWhiteSpace(toDisable))
            {
                var (ok, msg) = CrashDumpManager.DisableForExecutable(toDisable);
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] {msg}", ok ? Color.LightGray : Color.Orange);
            }
            _armedCrashDumpExe = null;
        }
    }

    private void OpenCrashDumpsFolder()
    {
        string dir = _config.EffectiveCrashDumpDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open folder: {ex.Message}", "WinPulse", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ChooseCrashDumpsFolderDialog()
    {
        using var fbd = new FolderBrowserDialog
        {
            Description = "Select folder where Windows crash dumps (.dmp & .wer) will be saved",
            UseDescriptionForTitle = true,
            SelectedPath = _config.EffectiveCrashDumpDirectory
        };

        if (fbd.ShowDialog(this) != DialogResult.OK) return;

        _config.CrashDumpDirectory = fbd.SelectedPath;
        SaveCurrentConfig();
        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] Dump folder changed to: {fbd.SelectedPath}", Color.DeepSkyBlue);

        if (_crashDumpEnabled)
        {
            string? exe = GetCurrentTargetExeName();
            if (!string.IsNullOrWhiteSpace(exe)) ArmCrashDumpForExe(exe);
        }
    }

    private void ToggleCrashDumpType()
    {
        _config.CrashDumpType = _config.CrashDumpType == 2 ? 1 : 2;
        SaveCurrentConfig();
        string label = _config.CrashDumpType == 2 ? "Full (2)" : "Mini (1)";
        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] Switched dump type to {label}.", Color.DeepSkyBlue);

        if (_crashDumpEnabled)
        {
            string? exe = GetCurrentTargetExeName();
            if (!string.IsNullOrWhiteSpace(exe)) ArmCrashDumpForExe(exe);
        }
    }

    private void ToggleHudOverlay(bool show)
    {
        if (show)
        {
            SyncHudContext();
            if (!_hudOverlay.Visible) _hudOverlay.Show();
            _hudOverlay.TopMost = true;
        }
        else
        {
            if (_hudOverlay.Visible) _hudOverlay.Hide();
        }
    }

    private void SyncHudContext(string? netSummary = null, bool? isFrozen = null)
    {
        string target = _targetProcessName ?? (_cmbProcesses.SelectedItem as ProcessItem)?.Name ?? "Idle";
        _hudOverlay.UpdateTargetContext(target, _activePid, _boostEnabled, _turboEnabled, _crashDumpEnabled, netSummary, isFrozen);
    }

    private void ShowAboutDialog()
    {
        using var dlg = new AboutForm();
        dlg.ShowDialog(this);
    }

    private void DisposeProcessIcons()
    {
        foreach (var obj in _cmbProcesses.Items)
        {
            if (obj is ProcessItem item && item.AppIcon != null && !ReferenceEquals(item.AppIcon, SystemIcons.Application))
            {
                try { item.AppIcon.Dispose(); } catch { }
            }
        }
    }

    private void ApplyLoadedConfig(bool allowAutoStart)
    {
        _suppressConfigSave = true;
        try
        {
            _config = AppConfig.Load();
            _chkBoost.Checked = _config.BoostEnabled;
            _boostEnabled = _config.BoostEnabled;
            _chkAutoReattach.Checked = _config.AutoReattach;
            _autoReattachEnabled = _config.AutoReattach;
            _chkAutoStart.Checked = _config.AutoStartOnLaunch;
            _chkHudOverlay.Checked = _config.AlwaysOnTopHud;
            _trayHudItem.Checked = _config.AlwaysOnTopHud;
            ToggleHudOverlay(_config.AlwaysOnTopHud);
            _chkCrashDump.Checked = _config.CrashDumpEnabled;
            _crashDumpEnabled = _config.CrashDumpEnabled;
            _chkAlerts.Checked = _config.AlertsEnabled;
            _notifier.AlertsEnabled = _config.AlertsEnabled;
            _trayAlertsItem.Checked = _config.AlertsEnabled;

            if (!string.IsNullOrWhiteSpace(_config.TargetProcessName))
            {
                _targetProcessName = _config.TargetProcessName;
                RefreshProcessList();
            }
        }
        finally
        {
            _suppressConfigSave = false;
        }

        if (allowAutoStart && _config.AutoStartOnLaunch && !string.IsNullOrWhiteSpace(_config.TargetProcessName))
        {
            var candidates = Process.GetProcessesByName(_config.TargetProcessName);
            int? windowedPid = candidates
                .OrderByDescending(p => { try { return p.MainWindowHandle != IntPtr.Zero ? 1 : 0; } catch { return 0; } })
                .FirstOrDefault()?.Id;
            foreach (var c in candidates) c.Dispose();
            StartMonitoringTarget(_config.TargetProcessName, windowedPid);
        }
    }

    private void SaveCurrentConfig()
    {
        if (_suppressConfigSave) return;
        if (!string.IsNullOrWhiteSpace(_targetProcessName))
            _config.TargetProcessName = _targetProcessName;
        _config.BoostEnabled = _boostEnabled;
        _config.TurboBoostEnabled = _turboEnabled;
        _config.AutoReattach = _autoReattachEnabled;
        _config.AutoStartOnLaunch = _chkAutoStart.Checked;
        _config.AlwaysOnTopHud = _chkHudOverlay.Checked;
        _config.CrashDumpEnabled = _crashDumpEnabled;
        _config.AlertsEnabled = _chkAlerts.Checked;
        _config.Save();
    }

    private void SendSignedLog()
    {
        string logPath = _logWriter?.CurrentLogPath ?? Path.Combine(_config.EffectiveLogsDirectory, $"WinPulse_{DateTime.Now:dd-MM-yyyy}.log");
        if (!File.Exists(logPath))
        {
            MessageBox.Show("No log file exists for today yet.", "WinPulse", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            string zipPath = LogPackager.CreateSignedZip(logPath, _config.SigningSecret);
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [EXPORT] Created tamper-evident signed ZIP: {zipPath}", Color.MediumSpringGreen);

            string subject = $"WinPulse Forensic Report - {Environment.MachineName} ({DateTime.Now:dd-MM-yyyy})";
            string body = $"Attached is the cryptographically signed WinPulse diagnostic archive from {Environment.MachineName}.\nVerify integrity with: WinPulse.exe --verify \"{Path.GetFileName(zipPath)}\"";

            var fileDrop = new StringCollection { zipPath };
            Clipboard.SetFileDropList(fileDrop);

            var mode = LogPackager.OpenEmailClientSmart(_config.SupportEmail, subject, body + "\n\n(Press Ctrl+V to paste the signed ZIP attachment)", zipPath);
            if (mode == EmailLaunchMode.MailtoClipboard)
            {
                MessageBox.Show(
                    $"Your email compose window has been opened and the signed ZIP file is copied to your clipboard.\n\nJust press Ctrl + V inside the email to attach:\n{Path.GetFileName(zipPath)}",
                    "WinPulse - Press Ctrl+V to Attach ZIP", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (mode == EmailLaunchMode.ExplorerFallback)
            {
                MessageBox.Show(
                    $"Signed ZIP created and copied to clipboard:\n{zipPath}\n\nThe file is also highlighted in Explorer.",
                    "WinPulse - Signed ZIP Ready", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to package log: {ex.Message}", "WinPulse Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void VerifySignedZipDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Select WinPulse Signed ZIP to Verify",
            Filter = "ZIP Archives (*.zip)|*.zip",
            InitialDirectory = _config.EffectiveLogsDirectory
        };

        if (ofd.ShowDialog() == DialogResult.OK)
        {
            var (isValid, report) = LogPackager.VerifySignedZip(ofd.FileName, _config.SigningSecret);
            MessageBox.Show(report, isValid ? "Signature Verified" : "Integrity Check FAILED",
                MessageBoxButtons.OK, isValid ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
    }

    private void RestoreFromTray() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    private void RefreshProcessList(string? preferredTargetName = null)
    {
        string? prevSelection = preferredTargetName
            ?? (_isMonitoring ? _targetProcessName : null)
            ?? (_cmbProcesses.SelectedItem as ProcessItem)?.Name
            ?? _targetProcessName;
        DisposeProcessIcons();
        _cmbProcesses.Items.Clear();

        var items = new List<(double Ram, ProcessItem Item)>();
        int selfPid = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == selfPid) continue;
                bool hasWindow = p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle);
                if (!_chkShowBg.Checked && !hasWindow) continue;

                double ramMb = Math.Round(p.WorkingSet64 / 1024.0 / 1024.0, 1);
                string title = hasWindow ? p.MainWindowTitle.Trim() : "Background";
                if (title.Length > 30) title = title[..29] + "~";

                Icon? appIcon = null;
                try
                {
                    string? exePath = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                        appIcon = Icon.ExtractAssociatedIcon(exePath);
                }
                catch { }

                string display = $"{p.ProcessName} (PID {p.Id}) - {ramMb:F0}MB | {title}";
                items.Add((ramMb, new ProcessItem(p.Id, p.ProcessName, display, appIcon)));
            }
            catch { }
            finally { p.Dispose(); }
        }

        foreach (var entry in items.OrderByDescending(x => x.Ram))
            _cmbProcesses.Items.Add(entry.Item);

        if (!string.IsNullOrWhiteSpace(prevSelection))
        {
            int idx = _cmbProcesses.Items.Cast<ProcessItem>().ToList()
                .FindIndex(i => i.Name.Equals(prevSelection, StringComparison.OrdinalIgnoreCase));

            if (idx >= 0)
            {
                _cmbProcesses.SelectedIndex = idx;
            }
            else
            {
                _cmbProcesses.Items.Insert(0, new ProcessItem(0, prevSelection, $"{prevSelection} (Not running - Waiting...)", null));
                _cmbProcesses.SelectedIndex = 0;
            }
        }
        else if (_cmbProcesses.Items.Count > 0)
        {
            _cmbProcesses.SelectedIndex = 0;
        }
    }

    private void StartMonitoringFromSelection()
    {
        if (_cmbProcesses.SelectedItem is not ProcessItem selected)
        {
            MessageBox.Show("Please select a target application first.", "WinPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        StartMonitoringTarget(selected.Name, selected.Pid > 0 ? selected.Pid : null);
    }

    private void StartMonitoringTarget(string procName, int? initialPid)
    {
        _targetProcessName = procName;
        _boostEnabled = _chkBoost.Checked;
        _autoReattachEnabled = _chkAutoReattach.Checked;
        _notifier.AlertsEnabled = _chkAlerts.Checked;
        SaveCurrentConfig();

        _isMonitoring = true;
        _clickTracker.Start(0, IntPtr.Zero);
        _sessionCts = new CancellationTokenSource();

        _logWriter?.Dispose();
        _logWriter = new DailyLogWriter(string.IsNullOrWhiteSpace(_config.CustomLogDirectory) ? null : _config.CustomLogDirectory);

        _cmbProcesses.Enabled = false;
        _btnRefresh.Enabled = false;
        _chkShowBg.Enabled = false;
        _btnToggleMonitor.Text = "Stop Monitoring";
        _btnToggleMonitor.BackColor = Color.FromArgb(196, 43, 28);
        RefreshProcessList(_targetProcessName);

        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SYSTEM] Started monitoring '{_targetProcessName}' | Alerts:{(_notifier.AlertsEnabled ? "ON" : "MUTED")} | Thresholds(Eth:{_config.EthernetPingWarnMs}ms, WiFi:{_config.WifiPingWarnMs}ms)", Color.DeepSkyBlue);

        if (!string.IsNullOrWhiteSpace(_config.TargetAppLogPath))
        {
            var tailer = new ExternalLogTailer();
            tailer.OnNewLogLine += line => AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [TARGET LOG] {line}", Color.Plum);
            _ = Task.Run(() => tailer.RunAsync(_config.TargetAppLogPath, _sessionCts.Token));
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SYSTEM] Tailing external app log: {_config.TargetAppLogPath}", Color.DeepSkyBlue);
        }

        _ = Task.Run(() => MonitoringSessionLoopAsync(initialPid, _targetProcessName, _sessionCts.Token));
    }

    private void StopMonitoring()
    {
        if (!_isMonitoring) return;

        _isMonitoring = false;
        _sessionCts?.Cancel();
        _instanceCts?.Cancel();
        _clickTracker.UpdateTarget(0, IntPtr.Zero);
        _activePid = null;

        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [SYSTEM] Monitoring stopped. (Boost & Ultimate Power Plan kept active)", Color.DeepSkyBlue);

        _logWriter?.Dispose();
        _logWriter = null;

        Ui(() =>
        {
            _cmbProcesses.Enabled = true;
            _btnRefresh.Enabled = true;
            _chkShowBg.Enabled = true;
            _btnToggleMonitor.Text = "Start Monitoring";
            _btnToggleMonitor.BackColor = Color.FromArgb(0, 120, 212);
            _lblStatus.Text = "Status: Idle";
            SyncHudContext();
            _lblStatus.ForeColor = Color.Black;
        });
    }

    private void HandleLiveBoostToggle()
    {
        if (_suppressConfigSave || !_isMonitoring || _activePid == null) return;

        if (_boostEnabled)
        {
            try
            {
                _booster.ApplyBoostToTree(_activePid.Value, pinToPerformanceCores: true, enableUltimatePowerPlan: true, savedPowerPlanGuid: _config.UltimatePowerPlanGuid);
                if (!string.IsNullOrWhiteSpace(_booster.ActiveUltimatePlanGuid)) { _config.UltimatePowerPlanGuid = _booster.ActiveUltimatePlanGuid; SaveCurrentConfig(); }
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [BOOST] Enabled {_booster.LastBoostSummary} (PID {_activePid.Value})", Color.MediumSpringGreen);
            }
            catch (Exception ex) { AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [BOOST ERROR] {ex.Message}", Color.Orange); }
        }
        else
        {
            _booster.RevertBoost();
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [BOOST] Reverted priority, P-Cores, I/O, GPU preference & original Windows Power Plan.", Color.LightGray);
        }
    }

    private void HandleLiveTurboToggle()
    {
        if (_suppressConfigSave || !_isMonitoring || _activePid == null) return;

        if (_turboEnabled)
        {
            string summary = _turboBooster.Activate(_activePid.Value, isolateBackgroundApps: true);
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [TURBO] Activated {summary}", Color.HotPink);
        }
        else
        {
            _turboBooster.Revert();
            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [TURBO] Reverted kernel timer & un-throttled background apps.", Color.LightGray);
        }
    }

    private async Task MonitoringSessionLoopAsync(int? initialPid, string procName, CancellationToken sessionToken)
    {
        int? nextPid = initialPid;

        while (!sessionToken.IsCancellationRequested)
        {
            Process? proc = null;

            if (nextPid.HasValue)
            {
                try { proc = Process.GetProcessById(nextPid.Value); } catch { }
                nextPid = null;
            }
            else
            {
                proc = Process.GetProcessesByName(procName)
                    .OrderByDescending(p => { try { return p.MainWindowHandle != IntPtr.Zero ? 1 : 0; } catch { return 0; } })
                    .FirstOrDefault();
            }

            if (proc == null)
            {
                Ui(() =>
                {
                    _lblStatus.Text = $"Status: Waiting for '{procName}' to start...";
                    _lblStatus.ForeColor = Color.DarkOrange;
                    _lblMetrics.Text = "Auto-reattach active (checking every 2s)";
                });

                try { await Task.Delay(2000, sessionToken); }
                catch (TaskCanceledException) { break; }
                continue;
            }

            await MonitorSingleProcessInstanceAsync(proc, sessionToken);
            proc.Dispose();

            if (sessionToken.IsCancellationRequested) break;

            if (!_autoReattachEnabled)
            {
                Ui(StopMonitoring);
                break;
            }

            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [WATCHING] Waiting for '{procName}' to restart (Auto-Reattach active)...", Color.Gold);
        }
    }

    private async Task MonitorSingleProcessInstanceAsync(Process proc, CancellationToken sessionToken)
    {
        _activePid = proc.Id;
        _instanceCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var ct = _instanceCts.Token;

        IntPtr mainHwnd = IntPtr.Zero;
        try { mainHwnd = proc.MainWindowHandle; } catch { }

        Ui(() =>
        {
            _clickTracker.UpdateTarget(proc.Id, mainHwnd);
            _lblStatus.Text = $"Status: Monitoring {proc.ProcessName} (PID {proc.Id})";
            _lblStatus.ForeColor = Color.ForestGreen;
            SyncHudContext();
            RefreshProcessList();
        });

        AppendLog(SystemResourceMonitor.GetEnvironmentHeader(proc), Color.LightSkyBlue);
        string? procExeName = null;
        try { procExeName = Path.GetFileName(proc.MainModule?.FileName); } catch { }
        procExeName ??= CrashDumpManager.NormalizeExeName(proc.ProcessName);
        if (_crashDumpEnabled) ArmCrashDumpForExe(procExeName);
        AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [ATTACHED] Tracking {proc.ProcessName} (PID {proc.Id})", Color.MediumSpringGreen);
        if (_turboEnabled) { string ts = _turboBooster.Activate(proc.Id, isolateBackgroundApps: true); AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [TURBO] Activated {ts}", Color.HotPink); }

        if (_boostEnabled)
        {
            try
            {
                _booster.ApplyBoostToTree(proc.Id, pinToPerformanceCores: true, enableUltimatePowerPlan: true, savedPowerPlanGuid: _config.UltimatePowerPlanGuid);
                if (!string.IsNullOrWhiteSpace(_booster.ActiveUltimatePlanGuid)) { _config.UltimatePowerPlanGuid = _booster.ActiveUltimatePlanGuid; SaveCurrentConfig(); }
                AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [BOOST] Enabled {_booster.LastBoostSummary} (PID {proc.Id})", Color.MediumSpringGreen);
            }
            catch { }
        }

        var freezeWatchdog = new FreezeWatchdog();
        freezeWatchdog.OnFreezeStarted += ev =>
        {
            try { proc.Refresh(); _clickTracker.UpdateTargetWindow(proc.MainWindowHandle); } catch { }
            _clickTracker.SetFreezeState(true);
            SyncHudContext(isFrozen: true);
            AppendLog($"[{ev.StartTime:dd-MM-yyyy HH:mm:ss}] [UI FREEZE STARTED] {proc.ProcessName} | Cause: {ev.LikelyCause} | {ev.SystemState.ToShortString()} | AppRAM:{ev.AppRamMb}MB | GDI:{ev.GdiObjects}", Color.OrangeRed);
            _notifier.SendWarning("ui_hang", $"App Frozen: {proc.ProcessName}", ev.LikelyCause, bypassCooldown: true);
            _ = WebhookClient.PostEventAsync(_config.WebhookUrl, new { EventType = "UI_FREEZE", ClientId = _config.EffectiveClientId, Host = Environment.MachineName, Process = proc.ProcessName, ev.StartTime, ev.LikelyCause, ev.SystemState });
        };
        freezeWatchdog.OnFreezeEnded += ev =>
        {
            int freezeClicks = _clickTracker.ConsumeFreezeClickCount();
            _clickTracker.SetFreezeState(false);
            SyncHudContext(isFrozen: false);
            string clickNote = freezeClicks > 0 ? $" | UserClicksDuringFreeze: {freezeClicks}" : "";
            AppendLog($"[{ev.EndTime:dd-MM-yyyy HH:mm:ss}] [UI FREEZE ENDED] Duration: {ev.DurationSeconds}s{clickNote} | {ev.SystemState.ToShortString()} | Cause: {ev.LikelyCause}", Color.Gold);
        };
        _ = Task.Run(() => freezeWatchdog.RunAsync(proc.Id, ct));

        var slowLoadWatchdog = new SlowLoadWatchdog();
        slowLoadWatchdog.OnSlowLoadDetected += ev =>
        {
            AppendLog($"[{ev.Timestamp:dd-MM-yyyy HH:mm:ss}] [SLOW LOAD {ev.DurationSeconds}s] {proc.ProcessName} ({ev.TriggerType}) --> CAUSE: {ev.RootCause} | {ev.ForensicSummary}", Color.Orange);
            _ = WebhookClient.PostEventAsync(_config.WebhookUrl, new
            {
                EventType = "SLOW_LOAD",
                ClientId = _config.EffectiveClientId,
                Host = Environment.MachineName,
                Process = proc.ProcessName,
                ev.Timestamp,
                ev.DurationSeconds,
                ev.TriggerType,
                ev.RootCause,
                ev.ForensicSummary,
                ev.PeakLoad,
                ev.GatewayPingMs,
                ev.ServerProbeSummary
            });
        };
        _ = Task.Run(() => slowLoadWatchdog.RunAsync(proc.Id, _config, ct));

        var crashReportCompleted = new TaskCompletionSource<bool>();
        var crashMonitor = new CrashMonitor();
        crashMonitor.Attach(proc);
        crashMonitor.OnProcessTerminated += report =>
        {
            int clicksBeforeDeath = _clickTracker.ConsumeFreezeClickCount();
            string clickLine = clicksBeforeDeath > 0
                ? $"  User Input:   {clicksBeforeDeath} clicks on frozen window right before termination!\n"
                : "";

            string msg = $"\n[{report.Timestamp:dd-MM-yyyy HH:mm:ss}] [TERMINATED] {report.ProcessName} (PID {report.Pid})\n" +
                         $"  Exit Reason:  {report.ExitClassification}\n" +
                         $"  Root Cause:   {report.QuickSummary}\n" +
                         $"  PC At Crash:  {report.SystemAtCrash.ToShortString()}\n" +
                         clickLine +
                         $"{report.CleanDeveloperDetails}\n";

            AppendLog(msg, report.ExitCode == 0 ? Color.LightSkyBlue : Color.IndianRed);

            if (report.ExitCode != 0)
            {
                _notifier.SendWarning("app_crash", $"App Crashed: {report.ProcessName}", report.ExitClassification, bypassCooldown: true);
                _ = WebhookClient.PostEventAsync(_config.WebhookUrl, new { EventType = "APP_CRASH", ClientId = _config.EffectiveClientId, Host = Environment.MachineName, report });
            }

            if (report.ExitCode != 0)
            {
                string exeForDump = procExeName ?? CrashDumpManager.NormalizeExeName(report.ProcessName);
                string dumpDir = _config.EffectiveCrashDumpDirectory;
                bool expectDmp = _crashDumpEnabled;
                string devDetails = report.CleanDeveloperDetails;
                DateTime crashTs = report.Timestamp;
                int crashedPid = report.Pid;

                _ = Task.Run(async () =>
                {
                    if (expectDmp)
                    {
                        var captured = await CrashDumpManager.CollectCrashArtifactsAsync(exeForDump, crashedPid, dumpDir, crashTs, devDetails);
                        if (!string.IsNullOrWhiteSpace(captured.DumpFilePath))
                            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP CAPTURED] {captured.DumpFilePath} ({captured.DumpSizeMb} MB)", Color.MediumSpringGreen);
                        else
                            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [CRASH DUMP] No .dmp file appeared in '{dumpDir}' within 12s (ensure WinPulse ran as Admin before crash).", Color.Gold);

                        if (!string.IsNullOrWhiteSpace(captured.CopiedWerPath))
                            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [WER REPORT SAVED] {captured.CopiedWerPath}", Color.LightSkyBlue);
                    }
                    else
                    {
                        string? werCopy = CrashDumpManager.TryCopyWerReportFromDetails(devDetails, dumpDir, exeForDump, crashedPid);
                        if (!string.IsNullOrWhiteSpace(werCopy))
                            AppendLog($"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] [WER REPORT SAVED] {werCopy} (Tip: enable 'Crash Dumps (.dmp)' to capture full memory dumps)", Color.LightSkyBlue);
                    }
                });
            }

            _instanceCts.Cancel();
            crashReportCompleted.TrySetResult(true);
        };

        string? gatewayIp = ProcessNetworkTracker.GetDefaultGatewayIp();
        var loadPrevState = new Dictionary<int, (TimeSpan Cpu, ulong IoBytes)>();
        var loadSw = Stopwatch.StartNew();
        ProcessTreeHelper.CaptureTreeLoadSnapshot(proc.Id, loadPrevState, 0);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { proc.Refresh(); _clickTracker.UpdateTargetWindow(proc.MainWindowHandle); } catch { }
                if (_boostEnabled) _booster.EnforceAntiEfficiencyModeOnTree(proc.Id, pinToPerformanceCores: true);
                if (_turboEnabled) _turboBooster.IsolateBackgroundApps(proc.Id);

                var sysState = SystemResourceMonitor.CaptureSnapshot(250);
                var netLink = NetworkHealthMonitor.CheckActiveLink();
                int pingThreshold = netLink.InterfaceType == "Wi-Fi" ? _config.WifiPingWarnMs : _config.EthernetPingWarnMs;

                long? gwPing = null;
                if (gatewayIp != null)
                {
                    try
                    {
                        using var p = new Ping();
                        var r = await p.SendPingAsync(gatewayIp, 1000);
                        if (r.Status == IPStatus.Success) gwPing = r.RoundtripTime;
                    }
                    catch { }
                }

                bool gwBad = gwPing == null || gwPing > pingThreshold;
                if (gwBad || netLink.IsDegraded)
                {
                    string netReason = netLink.IsDegraded
                        ? netLink.WarningReason
                        : $"Router ({gatewayIp}) ping: {(gwPing.HasValue ? $"{gwPing}ms (>{pingThreshold}ms)" : "Disconnected")}";
                    _notifier.SendWarning("gw_ping", "Local Network Degraded", netReason);
                }

                if (sysState.IsRamCritical)
                    _notifier.SendWarning("pc_ram", "PC Memory Critically Low", $"Only {sysState.AvailableRamGb}GB RAM available ({sysState.RamLoadPercent}% used).");
                else if (sysState.IsCpuSaturated)
                    _notifier.SendWarning("pc_cpu", "PC CPU Overloaded", $"Total system CPU is at {sysState.SystemCpuPercent:F0}%.");

                var treePids = ProcessTreeHelper.GetProcessTreePids(proc.Id);
                var appLoad = ProcessTreeHelper.CaptureTreeLoadSnapshot(proc.Id, loadPrevState, loadSw.Elapsed.TotalSeconds);
                loadSw.Restart();

                var endpoints = treePids
                    .SelectMany(pid => ProcessNetworkTracker.GetActiveRemoteEndpoints(pid))
                    .Distinct()
                    .Take(3)
                    .ToList();
                var serverSummaries = new List<string>();

                foreach (var (ip, port) in endpoints)
                {
                    var probe = await ProcessNetworkTracker.ProbeEndpointAsync(ip, port);
                    long? bestLatency = probe.IcmpPingMs ?? probe.TcpConnectMs;
                    serverSummaries.Add($"{ip}:{port}={(bestLatency.HasValue ? $"{bestLatency}ms" : "FAIL")}");

                    if (!probe.IsReachable || bestLatency > _config.ServerPingWarnMs)
                    {
                        _notifier.SendWarning($"srv_{ip}", "Target Server Slow/Unreachable",
                            $"Server {ip}:{port} latency: {(bestLatency.HasValue ? $"{bestLatency}ms" : "No response")}");
                    }
                }

                AppHealthSnapshot health;
                try { health = AppDiagnostics.InspectProcess(proc.Id); }
                catch (ArgumentException) { break; }

                string verdict = "OK";
                Color lineColor = Color.Gainsboro;

                if (sysState.IsRamCritical) { verdict = "CAUSE: PC RAM EXHAUSTED"; lineColor = Color.OrangeRed; }
                else if (sysState.IsCpuSaturated) { verdict = "CAUSE: PC CPU SATURATED"; lineColor = Color.OrangeRed; }
                else if (health.IsUiHung) { verdict = "CAUSE: APP UI FROZEN"; lineColor = Color.OrangeRed; }
                else if (health.GdiObjects > 7000) { verdict = "CAUSE: APP GDI LEAK WARNING"; lineColor = Color.Gold; }
                else if (netLink.IsDegraded) { verdict = $"CAUSE: {netLink.WarningReason.ToUpperInvariant()}"; lineColor = Color.Gold; }
                else if (gwBad) { verdict = "CAUSE: LOCAL WIFI/CABLE"; lineColor = Color.Gold; }

                string line = $"[{DateTime.Now:dd-MM-yyyy HH:mm:ss}] {sysState.ToShortString()} | " +
                              $"Net:{netLink.ToShortString()} GW:{gwPing?.ToString() ?? "ERR"}ms | " +
                              $"Servers:[{string.Join(", ", serverSummaries)}] | " +
                              $"{appLoad.ToShortString()} GDI:{health.GdiObjects} UI:{(health.IsUiHung ? "HUNG" : "OK")} --> [{verdict}]";

                AppendLog(line, lineColor);
                Ui(() => { _lblMetrics.Text = $"{sysState.ToShortString()} | {netLink.ToShortString()} GW:{gwPing?.ToString() ?? "ERR"}ms | {appLoad.ToShortString()} | GDI:{health.GdiObjects}"; SyncHudContext(netSummary: $"{netLink.InterfaceType} GW:{gwPing?.ToString() ?? "ERR"}ms"); });

                await Task.Delay(TimeSpan.FromSeconds(60), ct);
            }
        }
        catch (TaskCanceledException) { }

        if (!sessionToken.IsCancellationRequested)
            await Task.WhenAny(crashReportCompleted.Task, Task.Delay(4000, sessionToken));

        _clickTracker.UpdateTarget(0, IntPtr.Zero);
        _activePid = null;
    }

    private void AppendLog(string text, Color color)
    {
        _logWriter?.WriteLine(text);

        Ui(() =>
        {
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.SelectionLength = 0;
            _txtLog.SelectionColor = color;
            _txtLog.AppendText(text + Environment.NewLine);
            _txtLog.ScrollToCaret();
        });
    }

    private void OpenCurrentLog()
    {
        string path = _logWriter?.CurrentLogPath ?? Path.Combine(_config.EffectiveLogsDirectory, $"WinPulse_{DateTime.Now:dd-MM-yyyy}.log");
        if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else MessageBox.Show("No log file created yet for today.", "WinPulse", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }
}







