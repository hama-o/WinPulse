using System.Runtime.InteropServices;
using WinPulse.Core.Config;
using WinPulse.Core.Integration;
using WinPulse.Core.Security;

namespace WinPulse;

static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            AttachConsole(-1);

            string? configPath = GetArgValue(args, "--config");
            var cfg = AppConfig.Load(configPath);

            // التحقق من عدم التلاعب بملف الـ ZIP
            string? verifyZip = GetArgValue(args, "--verify");
            if (!string.IsNullOrWhiteSpace(verifyZip))
            {
                string secret = GetArgValue(args, "--secret") ?? cfg.SigningSecret;
                var (isValid, report) = LogPackager.VerifySignedZip(verifyZip, secret);
                Console.WriteLine("\n" + report);
                Environment.Exit(isValid ? 0 : 1);
                return;
            }

            // الوضع الصامت للمطورين (Sidecar Agent)
            if (args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)))
            {
                string? target = GetArgValue(args, "--target");
                string? webhook = GetArgValue(args, "--webhook");
                string? applog = GetArgValue(args, "--applog");
                string? logdir = GetArgValue(args, "--logdir");
                string? clientId = GetArgValue(args, "--client-id");
                string? dumpDir = GetArgValue(args, "--dumpdir");
                string? dumpTypeStr = GetArgValue(args, "--dumptype");

                if (!string.IsNullOrWhiteSpace(target)) cfg.TargetProcessName = target;
                if (!string.IsNullOrWhiteSpace(webhook)) cfg.WebhookUrl = webhook;
                if (!string.IsNullOrWhiteSpace(applog)) cfg.TargetAppLogPath = applog;
                if (!string.IsNullOrWhiteSpace(logdir)) cfg.CustomLogDirectory = logdir;
                if (!string.IsNullOrWhiteSpace(clientId)) cfg.ClientId = clientId;
                if (args.Any(a => a.Equals("--boost", StringComparison.OrdinalIgnoreCase))) cfg.BoostEnabled = true;
                if (args.Any(a => a.Equals("--crashdump", StringComparison.OrdinalIgnoreCase))) cfg.CrashDumpEnabled = true;
                if (!string.IsNullOrWhiteSpace(dumpDir)) cfg.CrashDumpDirectory = dumpDir;
                if (int.TryParse(dumpTypeStr, out int dt) && (dt == 1 || dt == 2)) cfg.CrashDumpType = dt;
                if (args.Any(a => a.Equals("--turbo", StringComparison.OrdinalIgnoreCase))) cfg.TurboBoostEnabled = true;

                if (string.IsNullOrWhiteSpace(cfg.TargetProcessName))
                {
                    Console.WriteLine("Usage: WinPulse.exe --silent --target <ProcessName> [--client-id <ID>] [--logdir <Dir>] [--webhook <URL>] [--applog <Path>] [--config <JsonPath>] [--boost]");
                    return;
                }

                SilentRunner.RunAsync(cfg).GetAwaiter().GetResult();
                return;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}


