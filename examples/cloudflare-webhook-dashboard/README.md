# WinPulse Live Webhook Dashboard (Cloudflare Worker)

Deploy your own private, zero-cost live dashboard to receive `HEARTBEAT`, `UI_FREEZE`, and `APP_CRASH` JSON payloads from distributed WinPulse agents.

## Quick Setup
1. Create a new Worker in your [Cloudflare Dashboard](https://dash.cloudflare.com/) and paste `worker.js`.
2. *(Optional)* Bind a KV Namespace named `WINPULSE_KV` for 24-hour persistence.
3. Point your WinPulse clients to `https://<your-worker>.workers.dev/webhook`:

```powershell
WinPulse.exe --silent --target "ClientApp" --client-id "CUST-402" --webhook "https://<your-worker>.workers.dev/webhook" --boost
```

4. Open `https://<your-worker>.workers.dev/` in your browser to monitor all workstations live.
