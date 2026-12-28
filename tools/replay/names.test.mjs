// node --test tools/replay/names.test.mjs
import assert from 'node:assert/strict';
import path from 'node:path';
import { test } from 'node:test';
import { assetName, binaryIn, parseVersion, productOfVersion, scrubbedEnv, serviceEnv } from './names.mjs';

test('a release below 0.4.0 is apdlc, a later one terroir', () => {
  for (const v of ['0.1.0', '0.3.1', '0.3.10']) assert.equal(productOfVersion(v), 'apdlc', v);
  for (const v of ['0.4.0', '0.4.0-rc.1', '0.10.0', '1.0.0', '1.3.0']) assert.equal(productOfVersion(v), 'terroir', v);
  assert.throws(() => productOfVersion('latest'), /not a version/);
});

test('the release asset carries the name of its version', () => {
  assert.equal(assetName('0.3.1', 'win32', 'x64'), 'apdlc-0.3.1-win-x64.exe');
  assert.equal(assetName('0.4.0', 'win32', 'arm64'), 'terroir-0.4.0-win-arm64.exe');
  assert.equal(assetName('0.4.0', 'linux', 'x64'), 'terroir-0.4.0-linux-x64');
  assert.equal(assetName('0.3.1', 'darwin', 'arm64'), 'apdlc-0.3.1-osx-arm64');
  assert.equal(assetName('0.4.0', 'aix', 'x64'), null);
});

test('after 0.4.0 a binary nothing runs is named experimental', () => {
  for (const v of ['0.4.1', '0.5.0', '0.10.0', '1.0.0']) {
    assert.equal(assetName(v, 'win32', 'arm64'), `terroir-${v}-win-arm64-experimental.exe`);
    assert.equal(assetName(v, 'darwin', 'x64'), `terroir-${v}-osx-x64-experimental`);
    assert.equal(assetName(v, 'win32', 'x64'), `terroir-${v}-win-x64.exe`);
    assert.equal(assetName(v, 'linux', 'arm64'), `terroir-${v}-linux-arm64`);
    assert.equal(assetName(v, 'darwin', 'arm64'), `terroir-${v}-osx-arm64`);
  }
  assert.equal(assetName('0.4.0', 'darwin', 'x64'), 'terroir-0.4.0-osx-x64');
  assert.equal(assetName('0.3.1', 'darwin', 'x64'), 'apdlc-0.3.1-osx-x64');
});

test('a binary says itself which one it is, whatever its version', () => {
  assert.deepEqual(parseVersion('apdlc 0.3.1\n'), { product: 'apdlc', version: '0.3.1' });
  assert.deepEqual(parseVersion('terroir 0.3.1\r\n'), { product: 'terroir', version: '0.3.1' });
  assert.equal(parseVersion('other 1.0.0\n'), null);
  assert.equal(parseVersion('terroir\n'), null);
});

test('a folder gives its one binary, and never a guess between two', () => {
  const at = (...present) => p => present.includes(path.basename(p));
  assert.equal(path.basename(binaryIn('bin', 'win32', at('terroir.exe'))), 'terroir.exe');
  assert.equal(path.basename(binaryIn('bin', 'win32', at('apdlc.exe'))), 'apdlc.exe');
  assert.equal(path.basename(binaryIn('bin', 'linux', at('apdlc'))), 'apdlc');
  assert.throws(() => binaryIn('bin', 'linux', at('apdlc', 'terroir')), /both/);
  assert.throws(() => binaryIn('bin', 'linux', at()), /no terroir or apdlc binary/);
});

test('each program gets its own variables, and none of the other', () => {
  const settings = { LISTEN: 'http://127.0.0.1:1', DATA: 'd' };
  const inherited = { PATH: 'p', APDLC_SOCKET: 's', Apdlc_Data: 'x', TERROIR_PORT: '1', terroir_mode: 'shadow' };
  assert.deepEqual(serviceEnv('apdlc', settings, inherited), { PATH: 'p', APDLC_LISTEN: 'http://127.0.0.1:1', APDLC_DATA: 'd' });
  assert.deepEqual(serviceEnv('terroir', settings, inherited), { PATH: 'p', TERROIR_LISTEN: 'http://127.0.0.1:1', TERROIR_DATA: 'd' });
  assert.deepEqual(scrubbedEnv(inherited), { PATH: 'p' });
});
