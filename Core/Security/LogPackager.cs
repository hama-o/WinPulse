using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace WinPulse.Core.Security;

public enum EmailLaunchMode
{
    MapiAttached,
    MailtoClipboard,
    ExplorerFallback
}

public record LogSignatureManifest(
    string LogFileName,
    string Hostname,
    string GeneratedAtUtc,
    long FileSizeBytes,
    string Sha256Hex,
    string HmacSha256Hex
);

public static class LogPackager
{
    public static string CreateSignedZip(string logFilePath, string signingSecret)
    {
        if (!File.Exists(logFilePath))
            throw new FileNotFoundException("Log file not found.", logFilePath);

        byte[] logBytes;
        using (var fs = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var ms = new MemoryStream())
        {
            fs.CopyTo(ms);
            logBytes = ms.ToArray();
        }

        string fileName = Path.GetFileName(logFilePath);
        string sha256 = Convert.ToHexString(SHA256.HashData(logBytes));
        string generatedUtc = DateTime.UtcNow.ToString("o");
        string host = Environment.MachineName;

        string payloadToSign = $"{fileName}|{host}|{generatedUtc}|{logBytes.Length}|{sha256}";
        string hmacHex = ComputeHmac(payloadToSign, signingSecret);

        var manifest = new LogSignatureManifest(fileName, host, generatedUtc, logBytes.Length, sha256, hmacHex);
        string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });

        string zipDir = Path.GetDirectoryName(logFilePath) ?? AppContext.BaseDirectory;
        string zipName = $"{Path.GetFileNameWithoutExtension(logFilePath)}_{host}_{DateTime.Now:HHmmss}.zip";
        string zipPath = Path.Combine(zipDir, zipName);

        if (File.Exists(zipPath)) File.Delete(zipPath);

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var logEntry = archive.CreateEntry(fileName, CompressionLevel.Optimal);
            using (var es = logEntry.Open()) es.Write(logBytes, 0, logBytes.Length);

            var sigEntry = archive.CreateEntry("signature.json", CompressionLevel.Optimal);
            using (var sw = new StreamWriter(sigEntry.Open(), Encoding.UTF8)) sw.Write(manifestJson);
        }

        return zipPath;
    }

    public static (bool IsValid, string Report) VerifySignedZip(string zipPath, string signingSecret)
    {
        if (!File.Exists(zipPath))
            return (false, "ZIP file not found.");

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var sigEntry = archive.GetEntry("signature.json");
            if (sigEntry == null)
                return (false, "TAMPERED / UNSIGNED: signature.json is missing from archive.");

            LogSignatureManifest? manifest;
            using (var sr = new StreamReader(sigEntry.Open(), Encoding.UTF8))
                manifest = JsonSerializer.Deserialize<LogSignatureManifest>(sr.ReadToEnd());

            if (manifest == null)
                return (false, "TAMPERED: signature.json is corrupted.");

            var logEntry = archive.GetEntry(manifest.LogFileName);
            if (logEntry == null)
                return (false, $"TAMPERED: Expected log '{manifest.LogFileName}' is missing.");

            byte[] logBytes;
            using (var ms = new MemoryStream())
            {
                logEntry.Open().CopyTo(ms);
                logBytes = ms.ToArray();
            }

            string actualSha256 = Convert.ToHexString(SHA256.HashData(logBytes));
            if (!actualSha256.Equals(manifest.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                return (false, "TAMPERED! Log content SHA-256 hash does NOT match signature.");

            string payloadToSign = $"{manifest.LogFileName}|{manifest.Hostname}|{manifest.GeneratedAtUtc}|{logBytes.Length}|{actualSha256}";
            string expectedHmac = ComputeHmac(payloadToSign, signingSecret);

            bool hmacOk = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedHmac),
                Encoding.UTF8.GetBytes(manifest.HmacSha256Hex));

            if (!hmacOk)
                return (false, "TAMPERED! Cryptographic HMAC signature mismatch (file or manifest was forged).");

            return (true, $"VALID (Untampered)\nHost: {manifest.Hostname}\nGenerated UTC: {manifest.GeneratedAtUtc}\nSHA-256: {actualSha256}");
        }
        catch (Exception ex)
        {
            return (false, $"Verification error: {ex.Message}");
        }
    }

    private static string ComputeHmac(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>
    /// يتحقق مما إذا كان عميل MAPI الكلاسيكي (مثل Classic Outlook مع بروفايل أو Thunderbird) مهيأ فعلاً
    /// حتى لا يظهر خطأ "You need to create a Microsoft Outlook profile" لمستخدمي New Outlook
    /// </summary>
    private static bool IsClassicMapiClientReady()
    {
        try
        {
            // إذا كان المستخدم يعتمد New Outlook (تطبيق Store / AppX) كعميل mailto الافتراضي، لا نستخدم MAPI
            using var userChoice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoice");
            string progId = userChoice?.GetValue("ProgId")?.ToString() ?? "";
            if (progId.Contains("AppX", StringComparison.OrdinalIgnoreCase) ||
                progId.Contains("OutlookForWindows", StringComparison.OrdinalIgnoreCase))
                return false;

            string? mapiClient = Registry.CurrentUser.OpenSubKey(@"Software\Clients\Mail")?.GetValue(null)?.ToString()
                              ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Clients\Mail")?.GetValue(null)?.ToString();

            if (string.IsNullOrWhiteSpace(mapiClient)) return false;

            if (mapiClient.Contains("Outlook", StringComparison.OrdinalIgnoreCase))
            {
                // التأكد من وجود بروفايل واحد على الأقل في Outlook الكلاسيكي
                string[] profilePaths =
                {
                    @"Software\Microsoft\Office\16.0\Outlook\Profiles",
                    @"Software\Microsoft\Office\15.0\Outlook\Profiles",
                    @"Software\Microsoft\Windows NT\CurrentVersion\Windows Messaging Subsystem\Profiles"
                };

                foreach (var path in profilePaths)
                {
                    using var key = Registry.CurrentUser.OpenSubKey(path);
                    if (key != null && key.SubKeyCount > 0)
                        return true;
                }
                return false;
            }

            // عملاء آخرون مثل Thunderbird يدعمون MAPI مباشرة
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static EmailLaunchMode OpenEmailClientSmart(string toEmail, string subject, string body, string zipPath)
    {
        if (IsClassicMapiClientReady() && TryOpenEmailWithAttachment(toEmail, subject, body, zipPath))
            return EmailLaunchMode.MapiAttached;

        // لـ New Outlook وبقية تطبيقات البريد الحديثة: نفتح نافذة الرسالة بـ mailto: والملف جاهز للصق عبر Ctrl+V
        try
        {
            string mailto = $"mailto:{Uri.EscapeDataString(toEmail ?? "")}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
            Process.Start(new ProcessStartInfo(mailto) { UseShellExecute = true });
            return EmailLaunchMode.MailtoClipboard;
        }
        catch
        {
            RevealZipInExplorer(zipPath);
            return EmailLaunchMode.ExplorerFallback;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiMessage
    {
        public int reserved;
        public string subject;
        public string noteText;
        public string? messageType;
        public string? dateReceived;
        public string? conversationID;
        public int flags;
        public IntPtr originator;
        public int recipCount;
        public IntPtr recips;
        public int fileCount;
        public IntPtr files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiFileDesc
    {
        public int reserved;
        public int flags;
        public int position;
        public string path;
        public string name;
        public IntPtr type;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiRecipDesc
    {
        public int reserved;
        public int recipClass;
        public string name;
        public string address;
        public int eIDSize;
        public IntPtr entryID;
    }

    [DllImport("MAPI32.DLL", CharSet = CharSet.Ansi)]
    private static extern int MAPISendMail(IntPtr sess, IntPtr hwnd, ref MapiMessage message, int flg, int rsv);

    public static bool TryOpenEmailWithAttachment(string toEmail, string subject, string body, string zipPath)
    {
        IntPtr filePtr = IntPtr.Zero;
        IntPtr recipPtr = IntPtr.Zero;
        try
        {
            var fileDesc = new MapiFileDesc
            {
                position = -1,
                path = zipPath,
                name = Path.GetFileName(zipPath)
            };
            filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<MapiFileDesc>());
            Marshal.StructureToPtr(fileDesc, filePtr, false);

            var msg = new MapiMessage
            {
                subject = subject,
                noteText = body,
                fileCount = 1,
                files = filePtr
            };

            if (!string.IsNullOrWhiteSpace(toEmail))
            {
                var recip = new MapiRecipDesc
                {
                    recipClass = 1,
                    name = toEmail,
                    address = $"SMTP:{toEmail}"
                };
                recipPtr = Marshal.AllocHGlobal(Marshal.SizeOf<MapiRecipDesc>());
                Marshal.StructureToPtr(recip, recipPtr, false);
                msg.recipCount = 1;
                msg.recips = recipPtr;
            }

            int result = MAPISendMail(IntPtr.Zero, IntPtr.Zero, ref msg, 0x00000001 | 0x00000008, 0);
            return result == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (filePtr != IntPtr.Zero) Marshal.FreeHGlobal(filePtr);
            if (recipPtr != IntPtr.Zero) Marshal.FreeHGlobal(recipPtr);
        }
    }

    public static void RevealZipInExplorer(string zipPath)
    {
        Process.Start("explorer.exe", $"/select,\"{zipPath}\"");
    }
}
