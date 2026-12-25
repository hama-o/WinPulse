using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinPulse.Core.Hardware;

namespace WinPulse;

public sealed class HudOverlayForm : Form
{
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 2000 };
    private readonly Dictionary<int, (TimeSpan Cpu, ulong IoBytes)> _treePrevState = new();
    private readonly Stopwatch _treeSw = Stopwatch.StartNew();
    private readonly string _diskType;
    private PerformanceCounter? _diskBusyCounter;

    private volatile int _targetPid;
    private string _targetName = "Idle";
    private string _netSummary = "Net: --";
    private string _flagsSummary = "";
    private bool _isFrozen;
    private bool _isPolling;

    // أحدث القراءات للرسم
    private double _sysCpu;
    private double _ramPct;
    private double _availRamGb;
    private double _totalRamGb;
    private double _diskBusyPct = -1;
    private double _appCpu;
    private double _appIoKbSec;
    private double _treeRamMb;
    private int _procCount;

    private readonly Rectangle _closeRect = new(274, 6, 20, 20);
    private bool _closeHover;

    public event Action? OnRequestRestoreMain;
    public event Action? OnHudClosedByUser;

    public HudOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Width = 302;
        Height = 148;
        BackColor = Color.FromArgb(20, 23, 31);
        Opacity = 0.92;

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

        _diskType = SystemResourceMonitor.DetectDriveType("C");
        TryInitDiskCounter();

        var ctx = new ContextMenuStrip();
        ctx.Items.Add("Show WinPulse Window", null, (_, _) => OnRequestRestoreMain?.Invoke());
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add("Opacity 100%", null, (_, _) => Opacity = 1.0);
        ctx.Items.Add("Opacity 90%", null, (_, _) => Opacity = 0.90);
        ctx.Items.Add("Opacity 75%", null, (_, _) => Opacity = 0.75);
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add("Close HUD", null, (_, _) => { Hide(); OnHudClosedByUser?.Invoke(); });
        ContextMenuStrip = ctx;

        MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_closeRect.Contains(e.Location))
                {
                    Hide();
                    OnHudClosedByUser?.Invoke();
                    return;
                }
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        };

        MouseMove += (_, e) =>
        {
            bool hover = _closeRect.Contains(e.Location);
            if (hover != _closeHover) { _closeHover = hover; Invalidate(_closeRect); }
        };

        MouseLeave += (_, _) =>
        {
            if (_closeHover) { _closeHover = false; Invalidate(_closeRect); }
        };

        DoubleClick += (_, _) => OnRequestRestoreMain?.Invoke();

        _refreshTimer.Tick += (_, _) => PollMetricsAsync();
        VisibleChanged += (_, _) =>
        {
            if (Visible) { _refreshTimer.Start(); PollMetricsAsync(); }
            else { _refreshTimer.Stop(); }
        };
    }

    private void TryInitDiskCounter()
    {
        try
        {
            _diskBusyCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", readOnly: true);
            _diskBusyCounter.NextValue();
        }
        catch
        {
            _diskBusyCounter = null;
        }
    }

    public void UpdateTargetContext(string targetName, int? activePid, bool boost, bool turbo, bool crashDump, string? netSummary = null, bool? isFrozen = null)
    {
        _targetName = string.IsNullOrWhiteSpace(targetName) ? "Idle" : targetName;
        int newPid = activePid ?? 0;
        if (newPid != _targetPid)
        {
            _targetPid = newPid;
            lock (_treePrevState) _treePrevState.Clear();
            _treeSw.Restart();
        }

        var flags = new List<string>();
        if (boost) flags.Add("BOOST");
        if (turbo) flags.Add("TURBO");
        if (crashDump) flags.Add("DMP");
        _flagsSummary = string.Join(" • ", flags);

        if (netSummary != null) _netSummary = netSummary;
        if (isFrozen.HasValue) _isFrozen = isFrozen.Value;

        if (Visible && IsHandleCreated) BeginInvoke(Invalidate);
    }

    private void PollMetricsAsync()
    {
        if (_isPolling || IsDisposed) return;
        _isPolling = true;

        Task.Run(() =>
        {
            try
            {
                var sys = SystemResourceMonitor.CaptureSnapshot(120);
                double diskPct = -1;
                if (_diskBusyCounter != null)
                {
                    try { diskPct = Math.Clamp(_diskBusyCounter.NextValue(), 0, 100); }
                    catch { diskPct = -1; }
                }

                double appCpu = 0, appIo = 0, treeRam = 0;
                int procs = 0;
                int pid = _targetPid;

                if (pid > 0)
                {
                    lock (_treePrevState)
                    {
                        double elapsed = _treeSw.Elapsed.TotalSeconds;
                        _treeSw.Restart();
                        var load = ProcessTreeHelper.CaptureTreeLoadSnapshot(pid, _treePrevState, elapsed);
                        appCpu = load.AppCpuPercent;
                        appIo = load.AppIoKbPerSec;
                        treeRam = load.TotalTreeRamMb;
                        procs = load.ProcessCount;
                    }
                }

                _sysCpu = sys.SystemCpuPercent;
                _ramPct = sys.RamLoadPercent;
                _availRamGb = sys.AvailableRamGb;
                _totalRamGb = sys.TotalRamGb;
                _diskBusyPct = diskPct;
                _appCpu = appCpu;
                _appIoKbSec = appIo;
                _treeRamMb = treeRam;
                _procCount = procs;

                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(Invalidate);
            }
            catch { }
            finally { _isPolling = false; }
        });
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // خلفية وإطار أنيق
        using (var bgBrush = new SolidBrush(Color.FromArgb(20, 23, 31)))
            g.FillRectangle(bgBrush, ClientRectangle);
        using (var borderPen = new Pen(Color.FromArgb(52, 60, 78), 1))
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        // شريط العنوان
        using (var hdrBrush = new SolidBrush(Color.FromArgb(28, 32, 43)))
            g.FillRectangle(hdrBrush, 1, 1, Width - 2, 30);

        Color dotColor = _isFrozen
            ? Color.FromArgb(248, 81, 73)
            : (_targetPid > 0 ? Color.FromArgb(63, 185, 80) : Color.FromArgb(210, 153, 34));

        using (var dotBrush = new SolidBrush(dotColor))
            g.FillEllipse(dotBrush, 10, 11, 9, 9);

        using var fTitle = new Font("Segoe UI", 8.8f, FontStyle.Bold);
        using var fLabel = new Font("Segoe UI", 8.2f, FontStyle.Bold);
        using var fVal = new Font("Consolas", 8.4f, FontStyle.Regular);
        using var fSmall = new Font("Segoe UI", 7.6f, FontStyle.Regular);

        string titleText = _targetPid > 0 ? $"WinPulse • {_targetName}" : $"WinPulse • {_targetName} (Wait)";
        if (titleText.Length > 32) titleText = titleText[..31] + "…";
        TextRenderer.DrawText(g, titleText, fTitle, new Point(24, 8), Color.FromArgb(230, 237, 243));

        // زر الإغلاق ×
        if (_closeHover)
        {
            using var hb = new SolidBrush(Color.FromArgb(218, 54, 51));
            g.FillRectangle(hb, _closeRect);
        }
        TextRenderer.DrawText(g, "×", fTitle, _closeRect, Color.Gainsboro, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // صف 1: CPU
        string cpuRight = _targetPid > 0 ? $"{_sysCpu:F0}% (App {_appCpu:F0}%)" : $"{_sysCpu:F0}%";
        DrawMetricRow(g, 38, "CPU", cpuRight, _sysCpu, fLabel, fVal);

        // صف 2: RAM
        string ramRight = _targetPid > 0
            ? $"{_ramPct:F0}% ({_availRamGb:F1}G free | App {_treeRamMb:F0}M)"
            : $"{_ramPct:F0}% ({_availRamGb:F1}/{_totalRamGb:F0}GB free)";
        DrawMetricRow(g, 66, "RAM", ramRight, _ramPct, fLabel, fVal);

        // صف 3: SSD / Disk
        string ioText = _appIoKbSec >= 1024 ? $"{_appIoKbSec / 1024.0:F1}MB/s" : $"{_appIoKbSec:F0}KB/s";
        double diskBarVal = _diskBusyPct >= 0 ? _diskBusyPct : Math.Min(100, _appIoKbSec / 200.0);
        string ssdLabel = _diskType.Contains("SSD", StringComparison.OrdinalIgnoreCase) || _diskType.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ? "SSD" : "DISK";
        string ssdRight = _diskBusyPct >= 0
            ? $"{_diskBusyPct:F0}% ({_diskType} | App {ioText})"
            : $"{_diskType} | App IO {ioText}";
        DrawMetricRow(g, 94, ssdLabel, ssdRight, diskBarVal, fLabel, fVal);

        // صف 4: الشبكة + عدد العمليات + الأوضاع المفعّلة
        using (var sepPen = new Pen(Color.FromArgb(42, 47, 61), 1))
            g.DrawLine(sepPen, 10, 123, Width - 10, 123);

        string bottomLeft = _targetPid > 0 ? $"{_netSummary} | P:{_procCount}" : _netSummary;
        TextRenderer.DrawText(g, bottomLeft, fSmall, new Point(10, 128), Color.FromArgb(139, 148, 158));

        if (!string.IsNullOrEmpty(_flagsSummary))
        {
            var sz = TextRenderer.MeasureText(_flagsSummary, fSmall);
            TextRenderer.DrawText(g, _flagsSummary, fSmall, new Point(Width - sz.Width - 6, 128), Color.FromArgb(88, 166, 255));
        }
    }

    private void DrawMetricRow(Graphics g, int y, string label, string valueText, double percent, Font fLabel, Font fVal)
    {
        TextRenderer.DrawText(g, label, fLabel, new Point(10, y), Color.FromArgb(139, 148, 158));

        var valSz = TextRenderer.MeasureText(valueText, fVal);
        TextRenderer.DrawText(g, valueText, fVal, new Point(Width - valSz.Width - 6, y), Color.FromArgb(230, 237, 243));

        int barX = 10;
        int barY = y + 16;
        int barW = Width - 20;
        int barH = 5;

        using (var trackBrush = new SolidBrush(Color.FromArgb(38, 44, 58)))
            g.FillRectangle(trackBrush, barX, barY, barW, barH);

        double clamped = Math.Clamp(percent, 0, 100);
        int fillW = (int)Math.Round(barW * (clamped / 100.0));
        if (fillW > 0)
        {
            Color fillColor = clamped >= 88
                ? Color.FromArgb(248, 81, 73)
                : (clamped >= 68 ? Color.FromArgb(210, 153, 34) : Color.FromArgb(47, 129, 247));
            using var fillBrush = new SolidBrush(fillColor);
            g.FillRectangle(fillBrush, barX, barY, fillW, barH);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _diskBusyCounter?.Dispose();
        }
        base.Dispose(disposing);
    }
}
