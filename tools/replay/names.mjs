// The names of the two programs a gate may run: terroir, and apdlc, its name before v0.4.0. Each takes
// its own variables only: terroir refuses to run with an APDLC_ one, and apdlc ignores a TERROIR_ one
// (it would then serve the installed service's port and data root).
import fs from 'node:fs';
import path from 'node:path';

const current = 'terroir';
const legacy = 'apdlc'; // released up to v0.3.x

// The program a released version was published as.
export function productOfVersion(version) {
  const m = /^(\d+)\.(\d+)\.\d+/.exec(version);
  if (!m) throw new Error(`${version} is not a version (x.y.z)`);
  return Number(m[1]) === 0 && Number(m[2]) < 4 ? legacy : current;
}

// The binaries no check of the project runs: after v0.4.0 their names end in -experimental.
const experimental = ['win-arm64', 'osx-x64'];

function afterV040(version) {
  const [major, minor, patch] = version.split(/[.-]/).map(Number);
  return major > 0 || minor > 4 || (minor === 4 && patch > 0);
}

// The release asset for a machine (release.yml's names), or null when none is published for it.
export function assetName(version, platform = process.platform, arch = process.arch) {
  const os = { win32: 'win', linux: 'linux', darwin: 'osx' }[platform];
  if (!os || !['x64', 'arm64'].includes(arch)) return null;
  const product = productOfVersion(version);
  const suffix = experimental.includes(`${os}-${arch}`) && afterV040(version) ? '-experimental' : '';
  return `${product}-${version}-${os}-${arch}${suffix}${os === 'win' ? '.exe' : ''}`;
}

// What `<binary> version` printed: which program it is, and its version; null for anything else. A
// build between two releases still carries the last version, so the number alone does not tell.
export function parseVersion(text) {
  const m = /^(terroir|apdlc) (\d+\.\d+\.\d+\S*)\s*$/.exec(text);
  return m && { product: m[1], version: m[2] };
}

// The binary in a build folder. One that holds both names is refused, never guessed.
export function binaryIn(folder, platform = process.platform, exists = fs.existsSync) {
  const found = [current, legacy].map(n => path.join(folder, platform === 'win32' ? `${n}.exe` : n)).filter(p => exists(p));
  if (found.length > 1) throw new Error(`${folder} holds both a terroir and an apdlc binary: name the file`);
  if (!found.length) throw new Error(`no terroir or apdlc binary in ${folder}`);
  return found[0];
}

// No variable of the installed service or the container reaches a scratch service: its socket,
// port, service.json, data root and path map are the gate's alone.
export function scrubbedEnv(inherited = process.env) {
  return Object.fromEntries(Object.entries(inherited).filter(([k]) => !/^(APDLC|TERROIR)_/i.test(k)));
}

// The environment of a scratch service: `settings` under the variable names of its program.
export function serviceEnv(product, settings, inherited = process.env) {
  const env = scrubbedEnv(inherited);
  for (const [k, v] of Object.entries(settings)) env[`${product.toUpperCase()}_${k}`] = v;
  return env;
}
