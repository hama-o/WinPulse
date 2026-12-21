/**
 * WinPulse Self-Hosted Live Dashboard (Cloudflare Worker)
 * Optional KV Binding: WINPULSE_KV (for persistence across worker restarts)
 * POST /webhook  -> Receives HEARTBEAT, UI_FREEZE, and APP_CRASH JSON payloads from WinPulse
 * GET  /         -> Renders a live auto-refreshing status dashboard for all ClientIds
 */

const memoryClients = new Map();
const memoryIncidents = [];

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (request.method === "POST" && url.pathname === "/webhook") {
      try {
        const data = await request.json();
        const clientId = data.ClientId || data.Host || "UNKNOWN";
        const entry = { ...data, receivedAt: new Date().toISOString() };

        memoryClients.set(clientId, entry);
        if (data.EventType === "APP_CRASH" || data.EventType === "UI_FREEZE" || data.EventType === "SLOW_LOAD") {
          memoryIncidents.unshift(entry);
          if (memoryIncidents.length > 50) memoryIncidents.pop();
        }

        if (env.WINPULSE_KV) {
          await env.WINPULSE_KV.put(`client:${clientId}`, JSON.stringify(entry), { expirationTtl: 86400 });
          if (data.EventType === "APP_CRASH" || data.EventType === "UI_FREEZE" || data.EventType === "SLOW_LOAD") {
            const list = JSON.parse((await env.WINPULSE_KV.get("incidents")) || "[]");
            list.unshift(entry);
            await env.WINPULSE_KV.put("incidents", JSON.stringify(list.slice(0, 50)));
          }
        }

        return new Response(JSON.stringify({ ok: true }), {
          headers: { "content-type": "application/json" }
        });
      } catch (err) {
        return new Response(JSON.stringify({ error: err.message }), { status: 400 });
      }
    }

    if (request.method === "GET" && url.pathname === "/") {
      const clients = [];
      let incidents = memoryIncidents;

      if (env.WINPULSE_KV) {
        const keys = await env.WINPULSE_KV.list({ prefix: "client:" });
        for (const k of keys.keys) {
          const val = await env.WINPULSE_KV.get(k.name);
          if (val) clients.push(JSON.parse(val));
        }
        incidents = JSON.parse((await env.WINPULSE_KV.get("incidents")) || "[]");
      } else {
        for (const v of memoryClients.values()) clients.push(v);
      }

      const rows = clients.map(c => `
        <tr>
          <td><strong>${esc(c.ClientId || c.Host)}</strong></td>
          <td>${esc(c.Process || c.ProcessName || "-")}</td>
          <td>${esc(c.Status || c.EventType || "OK")}</td>
          <td>${c.SystemCpuPercent ?? "-"}%</td>
          <td>${c.AvailableRamGb ?? "-"} GB</td>
          <td>${c.GatewayPingMs ?? "-"} ms</td>
          <td>${c.AppRamMb ?? "-"} MB</td>
          <td>${esc(c.receivedAt)}</td>
        </tr>`).join("");

      const incRows = incidents.map(i => `
        <tr>
          <td>${esc(i.receivedAt)}</td>
          <td><strong>${esc(i.ClientId || i.Host)}</strong></td>
          <td>${esc(i.EventType)}</td>
          <td>${esc(i.RootCause || i.LikelyCause || i.ExitClassification || "-")}</td>
        </tr>`).join("");

      const html = `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="refresh" content="15">
      <title>WinPulse Live Dashboard</title>
      <style>body{font-family:Segoe UI,sans-serif;background:#0f1117;color:#e6edf3;padding:24px}
      table{width:100%;border-collapse:collapse;margin:14px 0 28px;background:#181b23}
      th,td{padding:10px;border:1px solid #2a2f3d;text-align:left;font-size:13px}
      th{background:#13161e;color:#8b949e}</style></head>
      <body><h1>WinPulse — Live Fleet Monitor</h1>
      <h2>Active Clients</h2><table><tr><th>Client ID</th><th>Process</th><th>Status</th><th>SysCPU</th><th>AvailRAM</th><th>GW Ping</th><th>AppRAM</th><th>Last Seen (UTC)</th></tr>${rows || "<tr><td colspan='8'>Waiting for first webhook event...</td></tr>"}</table>
      <h2>Recent Freezes &amp; Crashes</h2><table><tr><th>Time (UTC)</th><th>Client ID</th><th>Event</th><th>Details</th></tr>${incRows || "<tr><td colspan='4'>No incidents reported.</td></tr>"}</table>
      </body></html>`;

      return new Response(html, { headers: { "content-type": "text/html; charset=utf-8" } });
    }

    return new Response("Not Found", { status: 404 });
  }
};

function esc(v) {
  return String(v ?? "").replace(/[&<>"']/g, m => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[m]));
}

