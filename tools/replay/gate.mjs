// The release gate in one command: extract (or reuse) a Project's tool calls, serve the released
// version and the new code on two scratch services (enforce mode, own data roots), replay, compare,
// write the summary, stop both services and delete their state. The released version's replay is
// kept as a baseline, keyed by its version, the calls, the packs and the Project configuration, and
// reused: then only the new code is served and replayed.
//
// Usage:
//   node tools/replay/gate.mjs --new <terroir.exe|folder> --packs <list>
//        (--transcripts <folder>... | --calls <calls.jsonl|latest>)
//        (--base <binary|folder> | --base-version <x.y.z> [--base-repo <owner/repo>])
//        [--scratch <folder>] [--label <text>] [--fresh-baseline] [--max-questions <n>]
//        [--ports <base>,<new>]
//   node tools/replay/gate.mjs --forget [--scratch <folder>]
//
// The program was named apdlc before v0.4.0. --base-version fetches a release under the name it was
// published with. --base takes either program (a folder must hold one of the two, not both): the
// binary's own `version` output says which it is, and so which variables it gets, TERROIR_* or
// APDLC_*, never both. --new is always terroir.
//
// Everything it writes holds the Project's own text and goes under the scratch folder (default:
// <os temp>/terroir-gate), never inside this repository: runs in run-<stamp>/, baselines and kept
// extractions in baselines/. It never touches the installed service, its port, its socket, its
// state folder or its registration: it starts its own processes, on its own ports, and stops them.
// Exit: 0 the gate passes, 1 it fails, 2 a usage or setup error.
import { spawn } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { assetName, binaryIn, parseVersion, productOfVersion, scrubbedEnv, serviceEnv } from './names.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, '..', '..');
const installedPort = 27613;

class SetupError extends Error {}

function parseArgs(argv) {
  const o = { transcripts: [], ports: [7611, 7612], maxQuestions: 1 };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const value = () => {
      if (i + 1 >= argv.length) throw new SetupError(`${a} needs a value`);
      return argv[++i];
    };
    switch (a) {
      case '--new': o.new = value(); break;
      case '--base': o.base = value(); break;
      case '--base-version': o.baseVersion = value(); break;
      case '--base-repo': o.baseRepo = value(); break;
      case '--packs': o.packs = value(); break;
      case '--calls': o.calls = value(); break;
      case '--transcripts': o.transcripts.push(value()); break;
      case '--scratch': o.scratch = value(); break;
      case '--label': o.label = value(); break;
      case '--fresh-baseline': o.freshBaseline = true; break;
      case '--forget': o.forget = true; break;
      case '--max-questions': o.maxQuestions = Number(value()); break;
      case '--ports': o.ports = value().split(',').map(Number); break;
      default: throw new SetupError(`unknown argument ${a}`);
    }
  }
  return o;
}

// A path as the file system names it (long names, not 8.3 ones; links resolved), also for a path
// not created yet: its nearest existing folder is resolved and the rest appended.
function canonical(p) {
  let head = path.resolve(p);
  const rest = [];
  while (!fs.existsSync(head) && path.dirname(head) !== head) {
    rest.unshift(path.basename(head));
    head = path.dirname(head);
  }
  const real = path.join(fs.realpathSync.native(head), ...rest);
  return process.platform === 'win32' ? real.toLowerCase() : real;
}

const inside = (parent, child) => {
  const rel = path.relative(canonical(parent), canonical(child));
  return rel === '' || (!rel.startsWith('..') && !path.isAbsolute(rel));
};

// The local time, as YYYY-MM-DDTHH:MM:SS: the user's own date, not UTC's.
const localStamp = (d = new Date()) => new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 19);
const sha256 = data => crypto.createHash('sha256').update(data).digest('hex');
const fileHash = file => sha256(fs.readFileSync(file));
const readJsonl = f => fs.readFileSync(f, 'utf8').split('\n').filter(Boolean).map(l => JSON.parse(l));
const writeJsonl = (f, rows) => fs.writeFileSync(f, rows.map(r => JSON.stringify(r)).join('\n') + (rows.length ? '\n' : ''));

// owner/repo of this clone's origin, the default place the released version was published.
async function originRepo() {
  const r = await run('git', ['-C', repoRoot, 'remote', 'get-url', 'origin']);
  const m = r.out.trim().match(/github\.com[:/]([^/]+\/[^/]+?)(\.git)?$/);
  if (r.code !== 0 || !m) throw new SetupError('no GitHub origin to download the released binary from: give --base-repo <owner/repo> or --base');
  return m[1];
}

// A rule of names.mjs that refuses is a setup error of the gate.
function named(choose) {
  try {
    return choose();
  } catch (e) {
    throw new SetupError(e.message);
  }
}

// The published binary of a released version, downloaded once with gh into the scratch folder and
// checked against the release's SHA256SUMS: the exact bytes the installed service runs. A digest
// that does not match deletes the download and stops the gate.
async function publishedBinary(version, repo, scratch) {
  const name = assetName(version);
  if (!name) throw new SetupError(`no published binary for ${process.platform}-${process.arch}: give --base`);
  const dir = path.join(scratch, 'bins', version);
  const exe = path.join(dir, name);
  fs.mkdirSync(dir, { recursive: true });
  if (!fs.existsSync(exe)) {
    const r = await run('gh', ['release', 'download', `v${version}`, '--repo', repo, '--dir', dir,
      '--pattern', name, '--pattern', 'SHA256SUMS', '--clobber']);
    if (r.code !== 0) {
      fs.rmSync(dir, { recursive: true, force: true });
      throw new SetupError(`no published ${name} in ${repo} (${r.err.trim().split('\n')[0]}): build the released commit as the release-gate skill says, and give --base`);
    }
  }
  const sums = fs.existsSync(path.join(dir, 'SHA256SUMS')) ? fs.readFileSync(path.join(dir, 'SHA256SUMS'), 'utf8') : '';
  const line = sums.split('\n').find(l => l.trim().endsWith(` ${name}`) || l.trim().endsWith(`*${name}`));
  const want = line?.trim().split(/\s+/)[0];
  if (!want || want !== fileHash(exe)) {
    fs.rmSync(dir, { recursive: true, force: true });
    throw new SetupError(`${name} does not match the release's SHA256SUMS: download deleted, nothing run`);
  }
  if (process.platform !== 'win32') fs.chmodSync(exe, 0o755);
  console.log(`released binary: ${name} from ${repo}, SHA-256 checked`);
  return exe;
}

function binary(given) {
  const p = path.resolve(given);
  if (!fs.existsSync(p)) throw new SetupError(`no binary at ${p}`);
  return fs.statSync(p).isDirectory() ? named(() => binaryIn(p)) : p;
}

function run(file, args, opts = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(file, args, { stdio: ['ignore', 'pipe', 'pipe'], ...opts });
    let out = '';
    let err = '';
    child.stdout.on('data', d => { out += d; if (opts.echo) process.stdout.write(d); });
    child.stderr.on('data', d => { err += d; if (opts.echo) process.stderr.write(d); });
    child.on('error', reject);
    child.on('close', code => resolve({ code, out, err }));
  });
}

const node = (script, args) => run(process.execPath, [path.join(here, script), ...args], { echo: true });

// Which program a binary is and its version, from the binary itself: { product, version }.
async function identify(exe) {
  const r = await run(exe, ['version'], { env: scrubbedEnv() });
  const id = parseVersion(r.out);
  if (r.code !== 0 || !id) throw new SetupError(`${exe} version did not answer "terroir <x.y.z>" or "apdlc <x.y.z>": ${r.err.trim()}`);
  return id;
}

function listening(port) {
  return new Promise(resolve => {
    const s = net.connect({ host: '127.0.0.1', port });
    const done = v => { s.destroy(); resolve(v); };
    s.setTimeout(500, () => done(false));
    s.on('connect', () => done(true));
    s.on('error', () => done(false));
  });
}

const children = new Set();

async function startService(role, exe, product, port, dataRoot, packs) {
  if (await listening(port)) {
    throw new SetupError(`something already listens on 127.0.0.1:${port}; the gate starts its own services and never reuses one (pick other ports with --ports)`);
  }
  fs.mkdirSync(dataRoot, { recursive: true });
  const child = spawn(exe, ['serve'], {
    stdio: ['ignore', 'ignore', 'pipe'],
    env: serviceEnv(product, {
      LISTEN: `http://127.0.0.1:${port}`,
      MODE: 'enforce',
      DATA: dataRoot,
      PACKS: packs,
      PATH_MAP: '',
    }),
  });
  let stderr = '';
  child.stderr.on('data', d => { stderr += d; });
  const exited = new Promise(resolve => child.on('exit', code => resolve(code)));
  const service = { role, port, child, exited, dataRoot };
  children.add(service);

  const url = `http://127.0.0.1:${port}`;
  const until = Date.now() + 60_000;
  let gone = false;
  exited.then(() => { gone = true; });
  while (Date.now() < until && !gone) {
    try {
      const r = await fetch(`${url}/health`);
      if (r.ok) {
        const h = await r.json();
        if (h.product !== product) throw new SetupError(`the ${role} service on ${port} answers as ${h.product}, not ${product}`);
        if (h.mode !== 'enforce') throw new SetupError(`the ${role} service on ${port} answers mode ${h.mode}, not enforce`);
        console.log(`${role}: ${h.product} ${h.version} on ${url}, enforce, packs [${(h.packs ?? []).join(',')}]`);
        return Object.assign(service, { url, version: h.version });
      }
    } catch (e) {
      if (e instanceof SetupError) throw e;
    }
    await new Promise(r => setTimeout(r, 200));
  }
  throw new SetupError(`the ${role} service did not answer on ${url}: ${stderr.trim() || 'no output'}`);
}

async function stopService(service) {
  if (!children.has(service)) return;
  children.delete(service);
  if (service.child.exitCode === null) service.child.kill();
  await Promise.race([service.exited, new Promise(r => setTimeout(r, 10_000))]);
  if (service.child.exitCode === null && service.child.signalCode === null) {
    console.error(`${service.role}: pid ${service.child.pid} did not stop; stop it by hand`);
  }
  if (await listening(service.port)) console.error(`${service.role}: something still listens on ${service.port}`);
  fs.rmSync(service.dataRoot, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
  console.log(`${service.role}: stopped, state deleted`);
}

async function stopAll() {
  for (const s of [...children]) await stopService(s);
}

// The Project configuration the verdicts depend on: every .agentic folder that a call's working
// folder resolves to (the nearest folder at or above it holding .agentic/project.json).
function projectConfigHash(calls) {
  const seen = new Map();
  const roots = new Set();
  for (const cwd of new Set(calls.map(c => c.payload.cwd).filter(Boolean))) {
    for (let dir = path.resolve(cwd); ; dir = path.dirname(dir)) {
      if (seen.has(dir)) {
        if (seen.get(dir)) roots.add(seen.get(dir));
        break;
      }
      const hit = fs.existsSync(path.join(dir, '.agentic', 'project.json')) ? dir : null;
      seen.set(dir, hit);
      if (hit) { roots.add(hit); break; }
      if (path.dirname(dir) === dir) break;
    }
  }
  const h = crypto.createHash('sha256');
  for (const root of [...roots].sort()) {
    const folder = path.join(root, '.agentic');
    const files = fs.readdirSync(folder, { recursive: true }).map(String).sort();
    for (const rel of files) {
      const full = path.join(folder, rel);
      if (!fs.statSync(full).isFile()) continue;
      h.update(`${root}\0${rel}\0`).update(fs.readFileSync(full)).update('\0');
    }
  }
  return { hash: h.digest('hex'), roots: roots.size };
}

const refused = v => v === 'deny' || v === 'ask' || v.startsWith('error');
// A deadline refusal: the rule core.deadline, or a rule stopped by the deadline (its reason says so).
const isDeadline = o => /\[core\.deadline\]|took too long to (read|judge)/.test(o.reason ?? '');

// A deadline refusal is retried once, alone. One the retry does not repeat is a standby gap (the
// machine slept during the call), not a verdict: the retry's verdict replaces it, and the first
// answer is kept under `slept`. Its latency is left out.
async function retryDeadlines(service, calls, outFile) {
  const out = readJsonl(outFile);
  let gaps = 0;
  for (const o of out.filter(isDeadline)) {
    const t0 = performance.now();
    const r = await fetch(`${service.url}/hook/PreToolUse`, { method: 'POST', body: JSON.stringify(calls[o.i].payload), headers: { 'content-type': 'application/json' } });
    const text = await r.text();
    let h = null;
    try {
      h = r.status === 200 ? (JSON.parse(text || '{}').hookSpecificOutput ?? {}) : null;
    } catch {
      h = null;
    }
    const retried = h && { v: h.permissionDecision ?? 'allow', reason: (h.permissionDecisionReason ?? '').slice(0, 300), ms: Math.round(performance.now() - t0) };
    if (retried && !isDeadline(retried)) {
      o.slept = { v: o.v, reason: o.reason, ms: o.ms };
      Object.assign(o, retried);
      gaps++;
    }
  }
  if (gaps) writeJsonl(outFile, out);
  return gaps;
}

async function replay(service, callsFile, calls, outFile) {
  const r = await node('replay.mjs', [service.url, callsFile, outFile]);
  if (r.code !== 0) throw new SetupError(`replay against the ${service.role} service failed`);
  const gaps = await retryDeadlines(service, calls, outFile);
  if (gaps) console.log(`${service.role}: ${gaps} deadline refusals not repeated on retry (standby gaps), their retry's verdict kept`);
}

function stats(calls, base, next, maxQuestions) {
  const n = calls.length;
  if (base.length !== n || next.length !== n) throw new SetupError(`the replays do not match the calls: ${n} calls, ${base.length} and ${next.length} verdicts`);
  const sessions = new Set(calls.map(c => c.payload.session_id)).size;
  const count = out => {
    const c = { allow: 0, deny: 0, ask: 0, error: 0 };
    for (const o of out) c[o.v in c ? o.v : 'error']++;
    return c;
  };
  let newRefusals = 0, asksNew = 0, asksGone = 0;
  for (let i = 0; i < n; i++) {
    if (refused(next[i].v) && !refused(base[i].v)) newRefusals++;
    if (next[i].v === 'ask' && base[i].v !== 'ask') asksNew++;
    if (base[i].v === 'ask' && next[i].v !== 'ask') asksGone++;
  }
  const standby = next.filter(o => o.slept).length + base.filter(o => o.slept).length;
  const deadline = next.filter(isDeadline).length;
  const ms = next.filter(o => !o.slept).map(o => o.ms).sort((a, b) => a - b);
  const at = p => ms[Math.min(ms.length - 1, Math.floor(p * ms.length))] ?? 0;
  const cb = count(base);
  const cn = count(next);
  const per = x => (sessions ? x / sessions : 0);
  const latency = { p50: at(0.5), p90: at(0.9), p99: at(0.99), max: ms.at(-1) ?? 0 };
  const criteria = [
    ['zero new refusals', newRefusals === 0, `${newRefusals}`],
    ['questions per session at most ' + maxQuestions + ', or no more than the released version', per(cn.ask) <= maxQuestions || per(cn.ask) <= per(cb.ask), `${per(cn.ask).toFixed(2)} (released ${per(cb.ask).toFixed(2)})`],
    ['p99 latency under 100 ms', latency.p99 < 100, `${latency.p99} ms`],
  ];
  return { n, sessions, cb, cn, newRefusals, standby, deadline, asksNew, asksGone, per, latency, criteria, pass: criteria.every(c => c[1]) };
}

function summary(s, meta, compareText) {
  const row = (k, a, b) => `| ${k} | ${a} | ${b} |`;
  const verdict = s.pass ? 'PASS' : 'FAIL';
  const line = `Replay of ${s.n.toLocaleString('en-US')} calls (${s.sessions} sessions, packs \`${meta.packs}\`, enforce, ports ${meta.ports.join(' and ')}): `
    + `v${meta.baseVersion} allow ${s.cb.allow}, deny ${s.cb.deny}, ask ${s.cb.ask}; ${meta.newName} allow ${s.cn.allow}, deny ${s.cn.deny}, ask ${s.cn.ask}. `
    + `New refusals ${s.newRefusals}. Questions ${s.cn.ask} (${s.per(s.cn.ask).toFixed(2)} per session, v${meta.baseVersion} ${s.per(s.cb.ask).toFixed(2)}): `
    + `${s.asksNew} asks are new, ${s.asksGone} are gone (${s.per(s.asksNew).toFixed(2)} new per session). `
    + `p50 ${s.latency.p50} ms, p90 ${s.latency.p90}, p99 ${s.latency.p99}, max ${s.latency.max}; `
    + `${s.deadline ? `${s.deadline} \`core.deadline\` refusals` : 'no `core.deadline` refusal'}${s.standby ? `, ${s.standby} standby gaps retried` : ''}. Gate: ${verdict.toLowerCase()}.`;
  return [
    `# Release gate, ${meta.date}: ${verdict}`,
    '',
    `Released: v${meta.baseVersion} (${meta.baselineReused ? 'stored baseline reused' : 'replayed now, baseline stored'}). New: ${meta.newName}.`,
    `${s.n} calls from ${s.sessions} sessions, packs ${meta.packs}, calls file sha256 ${meta.callsHash.slice(0, 16)}.`,
    '',
    '| criterion | result | value |',
    '|---|---|---|',
    ...s.criteria.map(([name, ok, value]) => `| ${name} | ${ok ? 'pass' : 'FAIL'} | ${value} |`),
    '',
    '| verdict | released | new |',
    '|---|---|---|',
    row('allow', s.cb.allow, s.cn.allow),
    row('deny', s.cb.deny, s.cn.deny),
    row('ask', s.cb.ask, s.cn.ask),
    row('error', s.cb.error, s.cn.error),
    '',
    `Standby gaps (a deadline refusal the retry did not repeat; the retry's verdict counts instead, its latency is left out): ${s.standby}.`,
    '',
    'For the progress log (counts only, no Project text):',
    '',
    `> ${line}`,
    '',
    '## Every changed verdict (holds the Project\'s text: never copy it into the repository)',
    '',
    '```',
    compareText.trimEnd(),
    '```',
    '',
  ].join('\n');
}

function pruneStore(store, keepVersion, keepCalls) {
  const kept = new Set([keepCalls]);
  for (const f of fs.readdirSync(store)) {
    const m = f.match(/^base-(.+)-([0-9a-f]{16})\.(jsonl|json)$/);
    if (!m) continue;
    if (m[1] !== keepVersion) {
      fs.rmSync(path.join(store, f), { force: true });
    } else if (m[3] === 'json') {
      kept.add(JSON.parse(fs.readFileSync(path.join(store, f), 'utf8')).callsFile);
    }
  }
  for (const f of fs.readdirSync(store).filter(f => /^calls-[0-9a-f]{16}\.jsonl$/.test(f))) {
    if (!kept.has(f)) fs.rmSync(path.join(store, f), { force: true });
  }
}

async function main() {
  const o = parseArgs(process.argv.slice(2));
  const scratch = path.resolve(o.scratch ?? path.join(os.tmpdir(), 'terroir-gate'));
  if (inside(repoRoot, scratch) || inside(scratch, repoRoot)) {
    throw new SetupError(`the scratch folder ${scratch} must be outside this repository (the data holds the Project's text)`);
  }
  if (o.forget) {
    // Only a folder the gate made: nothing in it but baselines/ and run-*/ folders.
    const foreign = fs.existsSync(scratch) ? fs.readdirSync(scratch).filter(e => e !== 'baselines' && e !== 'bins' && !/^run-\d{8}T\d{6}$/.test(e)) : [];
    if (foreign.length) throw new SetupError(`${scratch} holds more than the gate's own folders (${foreign.slice(0, 3).join(', ')}): delete it by hand`);
    fs.rmSync(scratch, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
    console.log(`deleted ${scratch}`);
    return 0;
  }

  if (!o.new) throw new SetupError('--new <terroir.exe|folder> is required');
  if (!o.packs) throw new SetupError('--packs <list> is required: the Project\'s packs, as the installed service has them');
  if (!o.base && !o.baseVersion) throw new SetupError('--base <binary|folder> or --base-version <x.y.z> is required');
  if (Boolean(o.calls) === (o.transcripts.length > 0)) throw new SetupError('give either --calls or --transcripts');
  const [basePort, newPort] = o.ports;
  if (o.ports.length !== 2 || basePort === newPort || o.ports.some(p => !Number.isInteger(p) || p < 1 || p > 65535 || p === installedPort)) {
    throw new SetupError(`--ports needs two different ports, neither the installed service's ${installedPort}`);
  }
  if (!(o.maxQuestions >= 0)) throw new SetupError('--max-questions needs a number');

  const store = path.join(scratch, 'baselines');
  fs.mkdirSync(store, { recursive: true });
  const stamp = localStamp().replace(/[-:]/g, '');
  const runDir = path.join(scratch, `run-${stamp}`);

  // The calls: a fresh extraction kept in the store under its hash, or a given file.
  let callsFile;
  if (o.transcripts.length) {
    const tmp = path.join(store, `calls-tmp-${process.pid}.jsonl`);
    const r = await node('extract.mjs', [tmp, ...o.transcripts]);
    if (r.code !== 0) {
      fs.rmSync(tmp, { force: true });
      throw new SetupError('the extraction failed');
    }
    callsFile = path.join(store, `calls-${fileHash(tmp).slice(0, 16)}.jsonl`);
    if (fs.existsSync(callsFile)) fs.rmSync(tmp); else fs.renameSync(tmp, callsFile);
  } else if (o.calls === 'latest') {
    const kept = fs.readdirSync(store).filter(f => /^calls-[0-9a-f]{16}\.jsonl$/.test(f))
      .map(f => path.join(store, f)).sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs);
    if (!kept.length) throw new SetupError(`no kept extraction in ${store}: run once with --transcripts`);
    callsFile = kept[0];
  } else {
    callsFile = path.resolve(o.calls);
  }
  if (inside(repoRoot, callsFile)) throw new SetupError('the calls file must be outside this repository');
  const calls = readJsonl(callsFile);
  if (!calls.length) throw new SetupError(`no call in ${callsFile}`);
  const callsHash = fileHash(callsFile);
  const config = projectConfigHash(calls);
  const packs = o.packs.split(',').map(p => p.trim()).filter(Boolean).sort().join(',');

  const newExe = binary(o.new);
  const baseExe = o.base ? binary(o.base) : null;
  const base = baseExe ? await identify(baseExe) : { product: named(() => productOfVersion(o.baseVersion)), version: o.baseVersion };
  const baseVersion = base.version;
  if (o.base && o.baseVersion && o.baseVersion !== baseVersion) {
    throw new SetupError(`--base answers ${baseVersion}, not --base-version ${o.baseVersion}`);
  }
  const next = await identify(newExe);
  if (next.product !== 'terroir') throw new SetupError(`--new is ${next.product} ${next.version}: the new code is terroir`);
  const newName = `v${next.version}${o.label ? ` (${o.label})` : ''}`;
  const key = sha256(`program ${base.product}\ncalls ${callsHash}\npacks ${packs}\nconfig ${config.hash}\n`).slice(0, 16);
  const baselineFile = path.join(store, `base-${baseVersion}-${key}.jsonl`);
  const baselineReused = !o.freshBaseline && fs.existsSync(baselineFile);
  console.log(`${calls.length} calls, ${config.roots} Project configuration folder(s); baseline ${baselineReused ? 'found, the released version is not replayed' : 'to replay'}`);
  // No stored baseline and no --base: the released version's published binary (decision log
  // 2026-12-19). --base-repo names where it was released (default: this repository's origin).
  let releasedExe = baseExe;
  if (!baselineReused && !releasedExe) {
    const repo = o.baseRepo ?? (await originRepo());
    releasedExe = await publishedBinary(baseVersion, repo, scratch);
    const answered = await identify(releasedExe);
    if (answered.version !== baseVersion || answered.product !== base.product) {
      throw new SetupError(`the published binary answers ${answered.product} ${answered.version}, not ${base.product} ${baseVersion}`);
    }
  }

  fs.mkdirSync(runDir);
  const outNew = path.join(runDir, 'out-new.jsonl');
  const outBase = path.join(runDir, 'out-base.jsonl');
  // The new code first and alone, so its latency is measured on a quiet machine.
  const newService = await startService('new', newExe, next.product, newPort, path.join(runDir, 'data-new'), packs);
  await replay(newService, callsFile, calls, outNew);
  await stopService(newService);

  if (baselineReused) {
    fs.copyFileSync(baselineFile, outBase);
  } else {
    const baseService = await startService('released', releasedExe, base.product, basePort, path.join(runDir, 'data-base'), packs);
    if (baseService.version !== baseVersion) throw new SetupError(`the released service answers ${baseService.version}, not ${baseVersion}`);
    await replay(baseService, callsFile, calls, outBase);
    await stopService(baseService);
    fs.copyFileSync(outBase, baselineFile);
    fs.writeFileSync(baselineFile.replace(/\.jsonl$/, '.json'), JSON.stringify({
      program: base.product, version: baseVersion, packs, callsFile: path.basename(callsFile), callsHash, configHash: config.hash,
      calls: calls.length, stored: new Date().toISOString(),
    }, null, 2) + '\n');
    pruneStore(store, baseVersion, path.basename(callsFile));
  }

  const cmp = await run(process.execPath, [path.join(here, 'compare.mjs'), callsFile, outBase, outNew]);
  if (cmp.code !== 0 && cmp.code !== 1) throw new SetupError(`compare.mjs failed: ${cmp.err.trim()}`);
  const s = stats(calls, readJsonl(outBase), readJsonl(outNew), o.maxQuestions);
  const date = localStamp().slice(0, 10);
  const summaryFile = path.join(runDir, 'summary.md');
  fs.writeFileSync(summaryFile, summary(s, { date, baseVersion, newName, packs, ports: o.ports, callsHash, baselineReused }, cmp.out));
  for (const [name, ok, value] of s.criteria) console.log(`${ok ? 'pass' : 'FAIL'}  ${name}: ${value}`);
  console.log(`\ngate ${s.pass ? 'passes' : 'FAILS'}; summary: ${summaryFile}`);
  console.log(`delete ${runDir} once the summary is read and every new refusal classified`);
  return s.pass ? 0 : 1;
}

const stopOnSignal = sig => process.on(sig, async () => {
  await stopAll();
  process.exit(2);
});
stopOnSignal('SIGINT');
stopOnSignal('SIGTERM');

let code;
try {
  code = await main();
} catch (e) {
  console.error(`gate: ${e instanceof SetupError ? e.message : e.stack ?? e}`);
  code = 2;
} finally {
  await stopAll();
}
process.exit(code);
