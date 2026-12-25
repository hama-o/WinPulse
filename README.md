# WinPulse

**Lightweight Windows Application, Process-Tree & Network Forensic Monitor + Hybrid CPU Booster.**
Built with `.NET 8` and native Win32/NT APIs (`win-x64` & `win-arm64`), `WinPulse` runs with minimal overhead to objectively separate **Client Hardware Bottlenecks**, **Local/Remote Network Issues**, **Application Bugs**, and **Impatient User Input** — while boosting target applications and capturing full crash dumps.

[![CI & Release](https://github.com/hama-o/WinPulse/actions/workflows/build-release.yml/badge.svg)](https://github.com/hama-o/WinPulse/actions/workflows/build-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/hama-o/WinPulse)](https://github.com/hama-o/WinPulse/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/hama-o/WinPulse/releases/latest)
[![Runtime](https://img.shields.io/badge/Runtime-.NET%208.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

> **Live Developer Portal & Offline ZIP Verifier:** [hama-o.github.io/WinPulse](https://hama-o.github.io/WinPulse/) | **Download Intel/AMD (`x64`):** [WinPulse-win-x64.exe](https://github.com/hama-o/WinPulse/releases/latest/download/WinPulse-win-x64.exe) | **Download ARM64:** [WinPulse-win-arm64.exe](https://github.com/hama-o/WinPulse/releases/latest/download/WinPulse-win-arm64.exe) | **Cloudflare Live Dashboard:** [Example](examples/cloudflare-webhook-dashboard/)

<p align="center">
  <img src="https://raw.githubusercontent.com/hama-o/WinPulse/main/docs/assets/winpulse-screenshot.png" alt="WinPulse Forensic Monitor & Always-on-Top HUD" width="840" />
</p>

## Key Features (v1.7.0)

- **Always on Top — Floating HUD Overlay (`HudOverlayForm`):** Sleek, dark, semi-transparent always-on-top telemetry widget displaying live **CPU%**, **RAM% / Free GB**, **SSD/Disk Activity & App I/O**, **Network Gateway Ping**, and **Process Tree** stats — stays visible even when WinPulse is minimized to the system tray.
- **Hybrid CPU & Kernel Resource Boosting (`ResourceBooster`):**
  - Queries hardware CPU topology via `GetSystemCpuSetInformation` and pins the target application **and all its child subprocesses** (`ProcessTreeHelper`) to Performance Cores (`P-Cores`).
  - Elevates process priority to `High`, disables Windows 11 `EcoQoS` / Efficiency Mode and Timer Resolution Throttling, elevates **I/O Priority** (`NtSetInformationProcess`), locks **Memory Priority** (`MEMORY_PRIORITY_NORMAL = 5`), enforces **Dynamic Priority Boost**, registers **High-Performance GPU** preference, and activates the **Ultimate Performance** power plan.
- **Turbo Mode (`TurboBooster`):** Locks the Windows kernel timer to **0.5 ms** (`NtSetTimerResolution`) and isolates non-critical background apps in the current user session onto `E-Cores` + `EcoQoS` + `BelowNormal` (automatically reverted on stop/exit).
- **Windows Local Crash Dumps (`.dmp` & `.wer` via `CrashDumpManager`):**
  - One-click per-application `HKLM\...\Windows Error Reporting\LocalDumps\<App.exe>` configuration supporting **Full** (`2`) and **Mini** (`1`) dumps with automatic rotation.
  - Reliably captures `.dmp` memory dumps even for fatal native DLL crashes (`0xc0000409` / `BEX64` / FailFast) that bypass in-process exception handlers, and copies the matching `Report.wer` alongside the `.dmp` in a unified folder.
- **Process-Tree Telemetry & Slow-Load Root-Cause Forensics (`SlowLoadWatchdog`):**
  - Aggregates `AppCPU%`, `AppIO`, `TreeRAM`, and active TCP endpoints across the entire process tree (Electron, WebView2, DB workers).
  - Detects async slow loads exceeding `SlowLoadWarnSeconds` (default `4s`) via wait-cursor and sustained CPU/I/O bursts, then pinpoints the root cause (`SLOW DATABASE QUERY / BACKEND WAIT`, `REMOTE SERVER / DB LATENCY`, `LOCAL NETWORK`, `APP LOCAL CPU/IO`, or `PC HARDWARE`).
- **UI Freeze Watchdog & DPI-Safe Rage-Click Detection (`FreezeWatchdog` & `UserClickTracker`):** Detects hung UI threads, GDI leaks, and rapid impatient clicking during freezes on a dedicated Win32 hook thread.
- **Tamper-Evident Signed Log Exports & Smart Email Integration (`LogPackager`):** Packages logs with `SHA-256` + `HMAC-SHA256` manifests (`signature.json`), verifiable offline via CLI (`--verify`) or the [Web Portal](https://hama-o.github.io/WinPulse/), with seamless support for both **New Outlook** (clipboard + `mailto:`) and **Classic Outlook / Thunderbird** (MAPI).
- **Silent Sidecar Mode & Webhook Telemetry (`SilentRunner`):** Run headless alongside your desktop app with `--silent`, auto-reattach on restarts, tail external app logs, and push real-time `UI_FREEZE`, `SLOW_LOAD`, and `APP_CRASH` JSON events to any webhook.

## Quick Start

### 1. GUI Mode (Zero Installation)
1. Download [`WinPulse-win-x64.exe`](https://github.com/hama-o/WinPulse/releases/latest/download/WinPulse-win-x64.exe) (or `arm64` for ARM devices).
2. Right-click and choose **Run as Administrator** (recommended for full kernel Boost, Turbo Mode, and WER LocalDumps).
3. Select your **Target App** (or load a generated `winpulse_config.json` via **`Config ▾`**) and click **Start Monitoring**.
4. Toggle **`Always on Top (HUD)`** for a compact floating CPU / RAM / SSD telemetry widget.

### 2. Silent Sidecar CLI Mode
```powershell
# Monitor a target app silently with P-Core Boost, Turbo Mode, and Local Crash Dumps
.\WinPulse.exe --silent --target "ClientApp" --client-id "CLIENT-001" --boost --turbo --crashdump --webhook "https://your-worker.workers.dev/webhook"

# Verify a client's signed diagnostic ZIP offline
.\WinPulse.exe --verify "C:\Logs\WinPulse_25-12-2026_PC01.zip"
```

### 3. Configuration (`winpulse_config.json`)
Generate a ready-to-deploy `winpulse_config.json` and PowerShell installer script using the **[Developer Portal](https://hama-o.github.io/WinPulse/)**, or edit it directly from **`Config ▾ -> Edit Current Config`**.

## Build & Test from Source

Requires [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11:

```powershell
git clone https://github.com/hama-o/WinPulse.git
cd WinPulse
dotnet test WinPulse.sln --verbosity normal
dotnet build
```

## License

MIT License — see [LICENSE](LICENSE) for details.

