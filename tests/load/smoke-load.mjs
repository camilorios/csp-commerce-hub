// Minimal dependency-free load probe: N concurrent workers hit one URL for D seconds and report latency percentiles.
// Usage: node tests/load/smoke-load.mjs <url> [concurrency=10] [seconds=30] [bearerToken]
const [url, concurrency = "10", seconds = "30", token] = process.argv.slice(2);
if (!url) { console.error("usage: node smoke-load.mjs <url> [concurrency] [seconds] [token]"); process.exit(2); }
const deadline = Date.now() + Number(seconds) * 1000;
const latencies = [];
const statuses = new Map();
async function worker() {
  while (Date.now() < deadline) {
    const start = performance.now();
    try {
      const res = await fetch(url, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
      await res.arrayBuffer();
      statuses.set(res.status, (statuses.get(res.status) ?? 0) + 1);
    } catch {
      statuses.set("error", (statuses.get("error") ?? 0) + 1);
    }
    latencies.push(performance.now() - start);
  }
}
await Promise.all(Array.from({ length: Number(concurrency) }, worker));
latencies.sort((a, b) => a - b);
const p = (q) => latencies[Math.min(latencies.length - 1, Math.floor(q * latencies.length))].toFixed(0);
console.log(JSON.stringify({
  url, concurrency: Number(concurrency), seconds: Number(seconds), requests: latencies.length,
  rps: (latencies.length / Number(seconds)).toFixed(1), p50ms: p(0.5), p95ms: p(0.95), p99ms: p(0.99),
  statuses: Object.fromEntries(statuses),
}));
