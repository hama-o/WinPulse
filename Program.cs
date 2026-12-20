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
            var cfg = AppConfig.Load();

            // التحقق من عدم التلاعب بملف الـ ZIP
            int verifyIdx = Array.FindIndex(args, a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));
            if (verifyIdx >= 0 && verifyIdx + 1 < args.Length)
            {
                var (isValid, report) = LogPackager.VerifySignedZip(args[verifyIdx + 1], cfg.SigningSecret);
                Console.WriteLine("\n" + report);
                Environment.Exit(isValid ? 0 : 1);
                return;
            }

            // الوضع الصامت للمطورين (Sidecar Agent)
            if (args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)))
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].Equals("--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        cfg.TargetProcessName = args[++i];
                    else if (args[i].Equals("--webhook", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        cfg.WebhookUrl = args[++i];
                    else if (args[i].Equals("--applog", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        cfg.TargetAppLogPath = args[++i];
                    else if (args[i].Equals("--boost", StringComparison.OrdinalIgnoreCase))
                        cfg.BoostEnabled = true;
                }

                if (string.IsNullOrWhiteSpace(cfg.TargetProcessName))
                {
                    Console.WriteLine("Usage: WinPulse.exe --silent --target <ProcessName> [--webhook <URL>] [--applog <Path>] [--boost]");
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
}
