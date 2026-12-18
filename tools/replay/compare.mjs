// Compares two replays of the same calls: the committed code and the new one. Prints, per rule and
// decision, both counts; questions to the user per session; each call whose verdict changed; the
// latency. Exits 1 when the new code refuses a call the committed code let through, so a person
// classifies each one (a real catch or a false block) before a release.
// Usage: node tools/replay/compare.mjs <calls.jsonl> <out-committed.jsonl> <out-new.jsonl>
import fs from 'node:fs';

const [callsFile, committedFile, newFile] = process.argv.slice(2);
if (!callsFile || !committedFile || !newFile) {
  console.error('usage: node tools/replay/compare.mjs <calls.jsonl> <out-committed.jsonl> <out-new.jsonl>');
  process.exit(2);
}

const read = f => fs.readFileSync(f, 'utf8').split('\n').filter(Boolean).map(l => JSON.parse(l));
const calls = read(callsFile);
const committed = read(committedFile);
const next = read(newFile);
const n = Math.min(calls.length, committed.length, next.length);
const refused = v => v === 'deny' || v === 'ask' || v.startsWith('error');
const rule = reason => (reason.match(/^\[([\w.-]+)\]/) ?? [, '-'])[1];
const excerpt = c => {
  const input = c.payload.tool_input ?? {};
  return `${c.payload.tool_name}: ${String(input.command ?? input.file_path ?? JSON.stringify(input))}`.replace(/\s+/g, ' ').slice(0, 140);
};

const tally = out => {
  const t = {};
  for (let i = 0; i < n; i++) {
    if (!refused(out[i].v)) continue;
    const k = `${rule(out[i].reason)} ${out[i].v}`;
    t[k] = (t[k] ?? 0) + 1;
  }
  return t;
};

const sessions = new Set(calls.slice(0, n).map(c => c.payload.session_id)).size;
const tc = tally(committed);
const tn = tally(next);
console.log(`${n} calls, ${sessions} sessions\n`);
console.log('rule and decision'.padEnd(40) + 'committed'.padStart(10) + 'new'.padStart(8));
for (const k of [...new Set([...Object.keys(tc), ...Object.keys(tn)])].sort()) {
  console.log(k.padEnd(40) + String(tc[k] ?? 0).padStart(10) + String(tn[k] ?? 0).padStart(8));
}

const asks = Object.entries(tn).filter(([k]) => k.endsWith(' ask')).reduce((a, [, v]) => a + v, 0);
console.log(`\nquestions to the user: ${asks} (${sessions ? (asks / sessions).toFixed(2) : '0'} per session)`);

let newRefusals = 0;
const changed = [];
for (let i = 0; i < n; i++) {
  if (refused(committed[i].v) === refused(next[i].v) && committed[i].v === next[i].v) continue;
  if (refused(next[i].v) && !refused(committed[i].v)) newRefusals++;
  changed.push(`${committed[i].v} -> ${next[i].v} [${rule(next[i].reason || committed[i].reason)}] #${i} ${excerpt(calls[i])}`);
}

console.log(`\nverdicts changed: ${changed.length}, of which refused now and allowed before: ${newRefusals}`);
for (const line of changed) console.log(`  ${line}`);

const ms = next.slice(0, n).map(o => o.ms).sort((a, b) => a - b);
const at = p => ms[Math.min(ms.length - 1, Math.floor(p * ms.length))] ?? 0;
console.log(`\nlatency of the new code, ms: p50 ${at(0.5)}, p90 ${at(0.9)}, p99 ${at(0.99)}, max ${ms.at(-1) ?? 0}`);
process.exit(newRefusals > 0 ? 1 : 0);
