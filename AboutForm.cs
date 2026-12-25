using System.Diagnostics;

namespace WinPulse;

public class AboutForm : Form
{
    private const string RepoUrl = "https://github.com/hama-o/WinPulse";

    public AboutForm()
    {
        Text = "About WinPulse & Quick User Guide";
        Width = 620;
        Height = 520;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);

        // Header panel
        var header = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Color.FromArgb(24, 24, 28), Padding = new Padding(18, 14, 18, 10) };

        var lblTitle = new Label
        {
            Text = "WinPulse  v1.7.0",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            AutoSize = true,
            Left = 18,
            Top = 12
        };

        var lblDev = new Label
        {
            Text = "Developed by hama  •  Windows Application & Network Forensic Monitor",
            ForeColor = Color.Silver,
            Font = new Font("Segoe UI", 9f),
            AutoSize = true,
            Left = 20,
            Top = 44
        };

        var lnkRepo = new LinkLabel
        {
            Text = RepoUrl,
            LinkColor = Color.DeepSkyBlue,
            ActiveLinkColor = Color.LightSkyBlue,
            VisitedLinkColor = Color.DeepSkyBlue,
            Font = new Font("Segoe UI", 9f, FontStyle.Underline),
            AutoSize = true,
            Left = 20,
            Top = 64
        };
        lnkRepo.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(RepoUrl) { UseShellExecute = true }); }
            catch { }
        };

        header.Controls.AddRange(new Control[] { lblTitle, lblDev, lnkRepo });

        // Quick Guide content
        var guideBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Color.White,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(16)
        };

        void AddSection(string title, string body)
        {
            guideBox.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Bold);
            guideBox.SelectionColor = Color.FromArgb(0, 102, 204);
            guideBox.AppendText(title + Environment.NewLine);

            guideBox.SelectionFont = new Font("Segoe UI", 9.2f, FontStyle.Regular);
            guideBox.SelectionColor = Color.FromArgb(40, 40, 40);
            guideBox.AppendText(body + Environment.NewLine + Environment.NewLine);
        }

        AddSection("1. Select Target Application",
            "• Choose the program you want to monitor from the 'Target App' dropdown (app icons help you identify it quickly).\n" +
            "• Click 'Refresh' if you opened the app after launching WinPulse.\n" +
            "• Check 'Background Apps' only if the target runs silently without a visible window.");

        AddSection("2. Start, Stop & Minimize to Tray",
            "• Click 'Start Monitoring' to begin real-time freeze, crash, hardware, and network logging.\n" +
            "• Click 'To Tray' to keep WinPulse running quietly next to the Windows clock.\n" +
            "• Click 'Stop Monitoring' anytime to end the session. Logs are saved automatically inside the 'Logs' folder.");

        AddSection("3. Why Enable 'Boost (P-Cores)'?",
            "• Windows 11 frequently throttles apps by placing them in Efficiency Mode (EcoQoS) or on slower E-Cores.\n" +
            "• Enabling Boost sets High priority, pins the app to fast Performance Cores (P-Cores), activates Windows Ultimate Performance power plan, and continuously blocks Efficiency Mode throttling.\n" +
            "• Boost remains active even after closing WinPulse; uncheck 'Boost (P-Cores)' anytime to revert manually.");

        AddSection("4. Send Signed Report to Support",
            "• Click 'Send Log (ZIP)' to package today's log with a cryptographic SHA-256 / HMAC signature and attach it to your email client.\n" +
            "• Support teams can click 'Verify ZIP' to confirm the report has not been altered.");

        AddSection("5. Helpful Options",
            "• Auto-Reattach: Automatically resumes monitoring if the target app crashes or restarts.\n" +
            "• Popup Alerts: Uncheck to mute bottom-right alerts and sounds while full logging continues silently.");

        guideBox.SelectionStart = 0;

        var contentWrapper = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 8), BackColor = Color.White };
        contentWrapper.Controls.Add(guideBox);

        // Footer panel
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 50, BackColor = Color.FromArgb(245, 245, 247) };
        var btnClose = new Button
        {
            Text = "Close",
            DialogResult = DialogResult.OK,
            Width = 96,
            Height = 30,
            Left = 496,
            Top = 10,
            BackColor = Color.FromArgb(0, 120, 212),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        footer.Controls.Add(btnClose);
        AcceptButton = btnClose;

        Controls.Add(contentWrapper);
        Controls.Add(footer);
        Controls.Add(header);
    }
}





