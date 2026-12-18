// Extracts every tool call from Claude Code transcripts as a PreToolUse hook payload, in time order,
// with what the old hooks did to it. Usage:
//   node tools/replay/extract.mjs <out.jsonl> <transcript-folder>...
// The output holds a Project's own text: write it outside this repository (README.md).
import fs from 'node:fs';
import path from 'node:path';
import readline from 'node:readline';

const [out, ...folders] = process.argv.slice(2);
if (!out || folders.length === 0) {
  console.error('usage: node tools/replay/extract.mjs <out.jsonl> <transcript-folder>...');
  process.exit(2);
}

const calls = [];
const refusedBy = new Map();
for (const folder of folders) {
  for (const file of fs.readdirSync(folder).filter(n => n.endsWith('.jsonl'))) {
    const lines = readline.createInterface({ input: fs.createReadStream(path.join(folder, file)), crlfDelay: Infinity });
    for await (const line of lines) {
      let r;
      try {
        r = JSON.parse(line);
      } catch {
        continue;
      }

      const content = r.message && Array.isArray(r.message.content) ? r.message.content : [];
      if (r.type === 'user') {
        // A hook refusal comes back as an error whose text starts with the hook's message.
        for (const c of content.filter(c => c.type === 'tool_result' && c.is_error)) {
          const text = (typeof c.content === 'string' ? c.content : JSON.stringify(c.content ?? '')).slice(0, 400);
          const m = text.match(/BLOCKED by \S*?hooks[\\/]([\w-]+)\.ps1/i) || text.match(/BLOCKED by ([\w-]+)/i);
          if (m) refusedBy.set(c.tool_use_id, m[1]);
        }
      }

      if (r.type !== 'assistant') continue;
      for (const c of content.filter(c => c.type === 'tool_use')) {
        calls.push({
          at: r.timestamp ?? '',
          corpus: path.basename(folder),
          payload: {
            session_id: r.sessionId ?? file.replace(/\.jsonl$/, ''),
            cwd: r.cwd ?? '',
            hook_event_name: 'PreToolUse',
            tool_name: c.name,
            tool_input: c.input ?? {},
            tool_use_id: c.id,
          },
        });
      }
    }
  }
}

for (const c of calls) c.old = refusedBy.get(c.payload.tool_use_id) ?? null;
calls.sort((a, b) => a.at.localeCompare(b.at));
fs.writeFileSync(out, calls.map(c => JSON.stringify(c)).join('\n') + (calls.length ? '\n' : ''));
const old = calls.filter(c => c.old).length;
console.log(`${calls.length} calls${calls.length ? ` from ${calls[0].at.slice(0, 10)} to ${calls.at(-1).at.slice(0, 10)}` : ''}, ${old} refused by the old hooks`);
