// Posts extracted tool calls to a terroir service in enforce mode, in time order, and records its
// answer per call; each session gets a SessionEnd after its last call (claims are released).
// Usage: node tools/replay/replay.mjs <base-url> <calls.jsonl> <out.jsonl>
import fs from 'node:fs';

const [base, input, out] = process.argv.slice(2);
if (!base || !input || !out) {
  console.error('usage: node tools/replay/replay.mjs <base-url> <calls.jsonl> <out.jsonl>');
  process.exit(2);
}

async function post(url, body) {
  const t0 = performance.now();
  try {
    const r = await fetch(url, { method: 'POST', body: JSON.stringify(body), headers: { 'content-type': 'application/json' } });
    return { status: r.status, text: await r.text(), ms: performance.now() - t0 };
  } catch (e) {
    return { status: 0, text: String(e), ms: performance.now() - t0 };
  }
}

function verdict(res) {
  if (res.status !== 200) return { v: `error:${res.status}`, reason: res.text.slice(0, 300) };
  try {
    const h = JSON.parse(res.text || '{}').hookSpecificOutput ?? {};
    return { v: h.permissionDecision ?? 'allow', reason: (h.permissionDecisionReason ?? '').slice(0, 300) };
  } catch {
    return { v: 'unparsed', reason: res.text.slice(0, 300) };
  }
}

const calls = fs.readFileSync(input, 'utf8').split('\n').filter(Boolean).map(l => JSON.parse(l));
const last = new Map(calls.map((c, i) => [c.payload.session_id, i]));
const lines = [];
const counts = {};
const t0 = Date.now();
for (let i = 0; i < calls.length; i++) {
  const c = calls[i];
  const res = await post(`${base}/hook/PreToolUse`, c.payload);
  const { v, reason } = verdict(res);
  counts[v] = (counts[v] ?? 0) + 1;
  lines.push(JSON.stringify({ i, id: c.payload.tool_use_id, tool: c.payload.tool_name, v, ms: Math.round(res.ms), reason }));
  if (last.get(c.payload.session_id) === i) {
    await post(`${base}/hook/SessionEnd`, { session_id: c.payload.session_id, cwd: c.payload.cwd, hook_event_name: 'SessionEnd', reason: 'other' });
  }
}

fs.writeFileSync(out, lines.join('\n') + (lines.length ? '\n' : ''));
console.log(`${calls.length} calls in ${Math.round((Date.now() - t0) / 1000)} s: ${JSON.stringify(counts)}`);
