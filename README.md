# WinPulse — Windows Application & Network Forensic Monitor

[![CI & Release](https://github.com/hama-o/WinPulse/actions/workflows/build-release.yml/badge.svg)](https://github.com/hama-o/WinPulse/actions/workflows/build-release.yml)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)
![Runtime](https://img.shields.io/badge/.NET-8.0-512BD4)
![License](https://img.shields.io/badge/license-MIT-green)

**Live Developer Portal & Offline ZIP Verifier:** [https://hama-o.github.io/WinPulse/](https://hama-o.github.io/WinPulse/)`r`n`r`n**WinPulse** is a lightweight, native-API Windows diagnostic and forensic agent built with `.NET 8` (supporting **Intel/AMD `win-x64`** and **`win-arm64`**).

When a desktop application freezes, lags, or crashes at a client site, IT teams and software vendors often struggle to determine the real root cause. **WinPulse** runs continuously in the background with minimal overhead and produces a **tamper-evident, timestamped forensic log** that objectively separates:
1. **Client Hardware Bottlenecks** (CPU saturation, RAM exhaustion, mechanical HDD vs. NVMe/SSD).
2. **Local & External Network Issues** (weak Wi-Fi, degraded Ethernet cables, router latency spikes, or unreachable application servers).
3. **Application Bugs** (UI thread blocking, single-core CPU spin, memory/GDI leaks, and unhandled crashes).
4. **Impatient User Input** (rapid clicking on a temporarily busy window that triggers Windows *Not Responding* or queued crashes).

---

## Key Features

### 1. Hybrid CPU & Priority Boosting (`P-Cores` / `E-Cores` Aware)
- Elevates the target application to `High` priority (safely avoiding `Realtime` system lockups).
- Elevates **I/O Priority** (NtSetInformationProcess), locks **Memory Priority** (MEMORY_PRIORITY_NORMAL = 5) to prevent paging freezes, enforces **Dynamic Priority Boost**, and registers **High-Performance GPU** preference (UserGpuPreferences).
- Disables Windows `EcoQoS` / Power Throttling via `SetProcessInformation` so Windows 11 does not demote foreground workloads to efficiency cores.
- Queries CPU topology via `GetSystemCpuSetInformation` and pins the target process to Performance Cores (**P-Cores**) via `SetProcessDefaultCpuSets` on hybrid Intel/ARM64 processors, while gracefully using all cores on uniform AMD/Intel CPUs.
- Automatically reverts priority, CPU sets, and throttling policies when monitoring stops or WinPulse exits.

### 2. Auto-Endpoint Network Probing
- Discovers active remote TCP servers used by the target process directly from the Windows IP Helper table (`GetExtendedTcpTable`).
- Probes each discovered server using both **ICMP Ping** and **TCP Connect RTT** (ensuring accurate latency even when cloud firewalls block ICMP).
- Separately monitors the **Local Router (Default Gateway)**, **Wi-Fi signal quality** (`wlanapi.dll`), and **Ethernet link speed** to distinguish local cabling/Wi-Fi problems from ISP or backend server slowdowns.

### 3. Real-Time UI Freeze Watchdog & Rage-Click Detection
- Runs a 1-second `SendMessageTimeout` (`WM_NULL`, `SMTO_ABORTIFHUNG`) watchdog to catch UI hangs immediately without waiting for the 60-second telemetry cycle.
- Inspects process threads and system load at the exact moment of a freeze to classify whether the cause is **PC CPU/RAM exhaustion**, **single-core CPU spin**, or a **blocked UI thread** (`UserRequest`, `ExecutionDelay`, `Executive`).
- Uses a scoped low-level mouse hook (`WH_MOUSE_LL`) to detect impatient rapid clicking **strictly over the target application's window** (including Windows ghost windows during hangs).

### 4. Language-Independent Crash Forensics & Auto-Reattach
- Captures process termination `NTSTATUS` exit codes (`0xC0000005` Access Violation, `0xC00000FD` Stack Overflow, `0xC000041D` GDI/User Callback Fault, `0xE0434352` Unhandled .NET Exception, `0xCFFFFFFF` App Hang, etc.).
- Extracts clean, English-normalized summaries from Windows Event Log (`Event ID 1000`, `1002`, `1026`, `1001`) regardless of the client's Windows display language, alongside full `.NET` stack traces and system CPU/RAM state at the exact moment of crash.
- **Auto-Reattach:** Remains active after a crash or restart and automatically resumes monitoring and boosting as soon as the target application launches again.

### 5. Tamper-Evident Signed Archives & One-Click Email Export
- **Send Log (ZIP)** packages the active daily log together with a cryptographic `signature.json` containing the file's **`SHA-256`** hash, hostname, UTC timestamp, and **`HMAC-SHA256`** signature.
- Opens the user's default desktop email client with the ZIP pre-attached via **Windows Simple MAPI** (or highlights the archive in Explorer and copies its path to the clipboard if no desktop client is configured).
- Any modification—even a single byte—is immediately detected via `--verify` or the built-in **Verify ZIP** button.

### 6. External App Log Tailing & Headless Sidecar Mode
- **External Log Tailer:** Optionally tails a third-party application's own log file (handling log rotation cleanly) and injects new entries inline as `[TARGET LOG]` correlated with hardware and network telemetry.
- **Silent Sidecar Mode (`--silent`):** Designed for developers to bundle WinPulse alongside distributed client applications with zero UI and optional **JSON Webhook** event reporting for freezes and crashes.
- **Muteable Alerts:** Users can silence bottom-right Windows Toast notifications and sounds while full background logging continues uninterrupted.

---

## Sample Forensic Output

```text
=== ENVIRONMENT | Host: WORKSTATION-04 | User: operator | OS: Microsoft Windows NT 10.0.26200.0 (X64) | CPU: 11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz [8 Logical Cores (Uniform)] | RAM: 15.8GB | Disk(C:): NVMe SSD | Target: ClientApp v2.4.1.0 (C:\Apps\ClientApp.exe) ===
[20-12-2026 14:34:06] [ATTACHED] Tracking ClientApp (PID 25764)
[20-12-2026 14:34:06] [BOOST] Enabled High Priority + P-Cores (PID 25764)
[20-12-2026 14:34:07] SysCPU:17% | AvailRAM:7.1/15.8GB (54% used) | Net:Wi-Fi:87% (144Mbps) GW:9ms | Servers:[10.0.1.50:5432=4ms, 104.18.21.226:443=24ms] | AppRAM:412.8MB GDI:143 UI:OK --> [OK]
[20-12-2026 14:37:08] SysCPU:17% | AvailRAM:7.1/15.8GB (54% used) | Net:Wi-Fi:86% (58Mbps) GW:90ms | Servers:[] | AppRAM:414.2MB GDI:143 UI:OK --> [CAUSE: LOCAL WIFI/CABLE]
[20-12-2026 14:41:32] [UI FREEZE STARTED] ClientApp | Cause: App Single-Core/UI CPU Spin (938ms/250ms while PC CPU=68%) | SysCPU:68% | AvailRAM:5.3/15.8GB (66% used) | AppRAM:1175.6MB | GDI:181
[20-12-2026 14:41:33] [USER INPUT ALERT] 3 clicks in 2.5s on 'ClientApp' — DURING UI FREEZE!
[20-12-2026 14:41:44] [UI FREEZE ENDED] Duration: 12.5s | UserClicksDuringFreeze: 5 | SysCPU:90% | AvailRAM:5.0/15.8GB (68% used)
[20-12-2026 14:45:20] [TERMINATED] ClientApp (PID 25764)
  Exit Reason:  CRASH: Access Violation (Invalid memory read/write)
  Root Cause:   Module: coreclr.dll | Code: 0xc0000005 | Offset: 0x00000000001c7b0e
  PC At Crash:  SysCPU:37% | AvailRAM:9.2/15.8GB (41% used)
```

---

## Project Structure

```text
WinPulse/
├── .github/workflows/
│   └── build-release.yml           # Automated CI tests + win-x64 & win-arm64 release builds
├── Core/
│   ├── Alerts/AlertNotifier.cs     # Windows Toast notifications with cooldown & mute toggle
│   ├── Config/AppConfig.cs         # Persistent JSON configuration & thresholds
│   ├── Diagnostics/
│   │   ├── AppDiagnostics.cs       # Memory, Handles, GDI/User objects, hung window checks
│   │   ├── CrashMonitor.cs         # NTSTATUS classification & Event Log (1000/1001/1002/1026)
│   │   └── FreezeWatchdog.cs       # 1s SendMessageTimeout watchdog & thread wait diagnosis
│   ├── Hardware/
│   │   ├── ResourceBooster.cs      # High priority, EcoQoS disable & P-Core CPU Sets
│   │   └── SystemResourceMonitor.cs# System CPU, RAM, Hostname & NVMe/SSD/HDD detection
│   ├── Input/UserClickTracker.cs   # Scoped rage-click detector on target app window only
│   ├── Integration/SilentRunner.cs # Headless sidecar runner & JSON Webhook client
│   ├── Network/
│   │   ├── NetworkHealthMonitor.cs # Wi-Fi signal quality (wlanapi) & Ethernet link speed
│   │   └── ProcessNetworkTracker.cs# Per-PID TCP endpoint discovery & ICMP/TCP probing
│   ├── Security/LogPackager.cs     # SHA-256 + HMAC-SHA256 ZIP signing, verification & MAPI
│   └── Storage/
│       ├── DailyLogWriter.cs       # Concurrent-read daily log writer with midnight rotation
│       └── ExternalLogTailer.cs    # Real-time external app log follower with rotation support
├── tests/WinPulse.Tests/           # xUnit unit & Win32 integration test suite (12 tests)
├── MainForm.cs                     # Desktop GUI + System Tray controller
├── Program.cs                      # Entry point (GUI, --silent, --verify)
└── WinPulse.sln
```

---

## Configuration (`winpulse_config.json`)

Created automatically next to `WinPulse.exe` on first run (and editable before deployment):

| Key | Default | Description |
| --- | --- | --- |
| `TargetProcessName` | `""` | Process name without `.exe` to monitor automatically on startup. |
| `TargetAppLogPath` | `""` | Optional path to the target application's own log file to tail inline. |
| `SupportEmail` | `"support@company.com"` | Pre-filled recipient for one-click MAPI email export. |
| `WebhookUrl` | `""` | Optional HTTP endpoint to receive JSON freeze/crash payloads. |
| `SigningSecret` | *(default key)* | Shared secret used for `HMAC-SHA256` archive signing and verification. **Change before production deployment.** |
| `BoostEnabled` | `false` | Enables `High` priority, disables EcoQoS, and pins to P-Cores. |
| `AutoReattach` | `true` | Automatically resumes tracking when the target app restarts. |
| `AutoStartOnLaunch` | `true` | Starts monitoring immediately when WinPulse opens. |
| `AlertsEnabled` | `true` | Controls bottom-right Windows Toast alerts (logging continues when `false`). |
| `EthernetPingWarnMs` | `10` | Gateway ping threshold (ms) for wired Ethernet connections. |
| `WifiPingWarnMs` | `25` | Gateway ping threshold (ms) for Wi-Fi connections. |
| `ServerPingWarnMs` | `120` | Latency threshold (ms) for discovered remote application servers. |

---

## CLI & Developer Integration

```powershell
# 1. Run silently as a sidecar agent alongside your distributed application
WinPulse.exe --silent --target "ClientApp" --webhook "https://api.example.com/telemetry" --applog "C:\ProgramData\ClientApp\app.log" --boost

# 2. Verify a client's signed ZIP archive for tampering (Exit Code 0 = Valid, 1 = Tampered)
WinPulse.exe --verify "WinPulse_20-12-2026_WORKSTATION-04_145210.zip"
```

---

## Building & Testing

### Prerequisites
- Windows 10 (19041+) or Windows 11 (`x64` or `ARM64`)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Run the Test Suite
```powershell
dotnet test WinPulse.sln --verbosity normal
```

### Publish Self-Contained Single-File Executables
No `.NET` runtime installation is required on client machines:

```powershell
# Intel / AMD (64-bit)
dotnet publish WinPulse.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish/win-x64

# ARM64 (Snapdragon / Windows on ARM)
dotnet publish WinPulse.csproj -c Release -r win-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish/win-arm64
```

---

## Security & Privacy Notes

- **Administrator Privileges:** Requested via `app.manifest` (`requireAdministrator`) to inspect per-process TCP tables, query physical disk properties, read Windows Application Event Logs, and apply `SetProcessDefaultCpuSets` / `High` priority to elevated target processes.
- **Scoped Mouse Hook:** `UserClickTracker` never records keystrokes, cursor coordinates, or clicks on unrelated applications. It only counts rapid mouse clicks occurring directly over the monitored target window.
- **Log Integrity:** Always replace the default `SigningSecret` in `winpulse_config.json` with a private organization key prior to deploying WinPulse to client environments.

---

## License

Released under the [MIT License](LICENSE).

### Process Tree & Slow-Load Forensics (v1.4.0)
- **Full Process Tree Support (ProcessTreeHelper):** Automatically tracks and boosts the target process **and all its child subprocesses** (Electron, WebView2, DB workers), aggregates total AppCPU%, AppIO, and TreeRAM, and inspects TCP endpoints across the entire tree.
- **Slow-Load Root-Cause Watchdog (SlowLoadWatchdog):** Detects async slow loads exceeding SlowLoadWarnSeconds (default 4s) via wait-cursor and sustained CPU/I/O bursts, then pinpoints the exact bottleneck (SLOW DATABASE QUERY / BACKEND WAIT, REMOTE SERVER / DB LATENCY, LOCAL NETWORK, APP LOCAL CPU/IO, or PC HARDWARE).

### Windows Local Crash Dumps (.dmp & .wer) Capture (v1.6.0)
- **Out-of-Process WER LocalDumps (CrashDumpManager):** One-click checkbox to configure per-application HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\<App.exe> (supporting both **Full** and **Mini** dumps with automatic rotation).
- **Captures Fatal Native Crashes:** Reliably produces .dmp memory dumps even for  xc0000409 (BEX64 / FailFast) native DLL crashes that bypass in-process exception handlers.
- **Unified Forensic Folder:** Automatically detects the generated .dmp file, copies the matching Report.wer alongside it, and grants safe write permissions on the chosen output folder.

