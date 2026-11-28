'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const { createProbeRunner } = require('../../src/main/probeRunner.js');
const { loadProbeTargets } = require('../../src/shared/protocol.js');

const targets = loadProbeTargets();
const idOf = url => targets.find(t => (t.modUrl ?? t.url) === url)?.id ?? url;

function bodyOf(bytes) {
  return new ReadableStream({ start(c) { if (bytes > 0) c.enqueue(new Uint8Array(bytes)); c.close(); } });
}

// respond(id, url, opts) → Response-like { status, body } or throws / never resolves.
function fakeSession(respond = () => ({ status: 200, body: bodyOf(10) })) {
  const partitions = []; const calls = []; const urls = []; const options = [];
  const session = {
    fromPartition(name) {
      partitions.push(name);
      return {
        closeAllConnections: async () => { calls.push('close'); },
        fetch: async (url, opts) => { const id = idOf(url); calls.push('fetch:' + id); urls.push(url); options.push(opts); return respond(id, url, opts); },
      };
    },
  };
  return { session, partitions, calls, urls, options };
}

const mk = (fs, extra = {}) => createProbeRunner({ session: fs.session, targets, randomUUID: crypto.randomUUID, ...extra });

function assertCheckShape(c) {
  assert.deepEqual(Object.keys(c).sort(), ['bytes', 'error', 'latencyMs', 'ok', 'targetId']);
  assert.equal(typeof c.targetId, 'string');
  assert.equal(typeof c.ok, 'boolean');
  assert.ok(c.latencyMs === null || Number.isInteger(c.latencyMs));
  assert.ok(Number.isInteger(c.bytes));
  assert.ok(c.error === null || typeof c.error === 'string');
}

test('one fresh partition per run, new connection per check', async () => {
  const f = fakeSession((id) => ({ status: 200, body: bodyOf(id === 'download' ? 70000 : 10) }));
  const runner = mk(f);
  await runner.run({ probeId: 'p', targetIds: ['api', 'download'], timeoutMs: 1000, reuseSession: false });
  await runner.run({ probeId: 'q', targetIds: ['api'], timeoutMs: 1000, reuseSession: false });
  assert.equal(new Set(f.partitions).size, 2);
  assert.ok(f.partitions.every(p => p.startsWith('tunnel-probe-') && !p.startsWith('persist:')));
  assert.deepEqual(f.calls.slice(0, 4), ['close', 'fetch:api', 'close', 'fetch:download']);
});

test('health runs reuse one session', async () => {
  const f = fakeSession();
  const runner = mk(f);
  for (let i = 0; i < 3; i++) await runner.run({ probeId: 'h' + i, targetIds: ['api', 'cdn'], timeoutMs: 1000, reuseSession: true });
  assert.equal(new Set(f.partitions).size, 1);
  assert.ok(f.partitions[0].startsWith('tunnel-health-'));
  for (let i = 0; i < f.calls.length; i += 2) { assert.equal(f.calls[i], 'close'); assert.ok(f.calls[i + 1].startsWith('fetch:')); }
});

test('fetch options: no cache, follow redirects, no cookies, abort signal', async () => {
  const f = fakeSession();
  await mk(f).run({ probeId: 'p', targetIds: ['api', 'control-ya'], timeoutMs: 1000, reuseSession: false });
  for (const o of f.options) {
    assert.equal(o.cache, 'no-store');
    assert.equal(o.redirect, 'follow');
    assert.equal(o.credentials, 'omit');
    assert.ok(o.signal);
    assert.equal(o.headers, undefined);
  }
});

// The control sites are third parties asked once a minute: they get a session of their own without Discord's user agent.
test('control targets use their own partition with a plain Chrome user agent', async () => {
  const DISCORD_UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) discord/1.0.9210 Chrome/134.0.6998.205 Electron/35.3.0 Safari/537.36';
  const made = [];
  const session = {
    fromPartition(name) {
      const s = { name, ua: DISCORD_UA, fetched: [], getUserAgent() { return this.ua; }, setUserAgent(v) { this.ua = v; },
        closeAllConnections: async () => {}, fetch: async (url) => { s.fetched.push(idOf(url)); return { status: 200, body: bodyOf(10) }; } };
      made.push(s);
      return s;
    },
  };
  const runner = createProbeRunner({ session, targets, randomUUID: crypto.randomUUID });
  for (let i = 0; i < 2; i++) {
    const r = await runner.run({ probeId: 'h' + i, targetIds: ['api', 'control-ya', 'control-gstatic'], timeoutMs: 1000, reuseSession: true });
    assert.ok(r.checks.every(c => c.ok));
  }
  assert.equal(made.length, 2);                       // health runs keep reusing the same two
  const [main, control] = made;
  assert.ok(main.name.startsWith('tunnel-health-') && !main.name.includes('control'));
  assert.ok(control.name.startsWith('tunnel-health-control-'));
  assert.deepEqual(main.fetched, ['api', 'api']);
  assert.deepEqual(control.fetched, ['control-ya', 'control-gstatic', 'control-ya', 'control-gstatic']);
  assert.equal(main.ua, DISCORD_UA);                  // Discord's own hosts see what Discord sends
  assert.equal(control.ua, 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.6998.205 Safari/537.36');

  made.length = 0;
  await runner.run({ probeId: 'p', targetIds: ['control-ya', 'cdn'], timeoutMs: 1000, reuseSession: false });
  assert.deepEqual(made.map(s => s.name.replace(/[0-9a-f-]{36}$/, '')), ['tunnel-probe-control-', 'tunnel-probe-']);
});

test('a session whose user agent cannot be read or set is still used', async () => {
  const session = {
    fromPartition() {
      return { getUserAgent() { throw new Error('x'); }, setUserAgent() { throw new Error('y'); },
        closeAllConnections: async () => {}, fetch: async () => ({ status: 200, body: bodyOf(10) }) };
    },
  };
  const r = await createProbeRunner({ session, targets, randomUUID: crypto.randomUUID })
    .run({ probeId: 'p', targetIds: ['control-ya'], timeoutMs: 1000, reuseSession: false });
  assert.equal(r.checks[0].ok, true);
});

test('result shape, latency from injected clock', async () => {
  const f = fakeSession();
  let t = 1000;
  const r = await mk(f, { now: () => (t += 12.4) }).run({ probeId: 'p-1', targetIds: ['api', 'cdn'], timeoutMs: 1000, reuseSession: false });
  assert.equal(r.probeId, 'p-1');
  assert.equal(r.checks.length, 2);
  for (const c of r.checks) assertCheckShape(c);
  assert.deepEqual(r.checks[0], { targetId: 'api', ok: true, latencyMs: 12, bytes: 10, error: null });
});

test('download needs minBytes', async () => {
  const f = fakeSession(() => ({ status: 200, body: bodyOf(1000) }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['download'], timeoutMs: 1000, reuseSession: false });
  assert.equal(r.checks[0].ok, false);
  assert.equal(r.checks[0].bytes, 1000);
  assertCheckShape(r.checks[0]);
});

test('big body is aborted at minBytes', async () => {
  let cancelled = false; let pulls = 0;
  const f = fakeSession(() => ({
    status: 200,
    body: new ReadableStream({
      pull(c) { pulls++; c.enqueue(new Uint8Array(16384)); },
      cancel() { cancelled = true; },
    }, { highWaterMark: 0 }),
  }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['download'], timeoutMs: 5000, reuseSession: false });
  const c = r.checks[0];
  assert.equal(c.ok, true);
  assert.ok(c.bytes >= 65536 && c.bytes < 131072, String(c.bytes));
  assert.ok(cancelled);
  assert.ok(pulls < 10);
});

test('server error status → ok false', async () => {
  const f = fakeSession(() => ({ status: 503, body: bodyOf(5) }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['api'], timeoutMs: 1000, reuseSession: false });
  assert.equal(r.checks[0].ok, false);
  assert.equal(r.checks[0].error, null);
});

test('gateway uses modUrl over https and any HTTP response is ok', async () => {
  const f = fakeSession((id) => ({ status: id === 'gateway' ? 400 : 200, body: bodyOf(3) }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['gateway'], timeoutMs: 1000, reuseSession: false });
  assert.equal(f.urls.find(u => u.includes('gateway')), 'https://gateway.discord.gg/?v=10&encoding=json');
  assert.equal(r.checks[0].ok, true);
});

test('timeout → ok false, no throw', async () => {
  const f = fakeSession((id, url, opts) => new Promise((_, reject) => {
    opts.signal.addEventListener('abort', () => reject(Object.assign(new Error('aborted'), { name: 'AbortError' })));
  }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['api', 'cdn'], timeoutMs: 20, reuseSession: false });
  assert.equal(r.checks.length, 2);
  for (const c of r.checks) { assertCheckShape(c); assert.equal(c.ok, false); assert.equal(c.error, 'timeout'); assert.equal(c.latencyMs, null); assert.equal(c.bytes, 0); }
});

test('timeout while reading the body → ok false with bytes so far', async () => {
  const f = fakeSession((id, url, opts) => ({
    status: 200,
    body: new ReadableStream({
      start(c) { c.enqueue(new Uint8Array(100)); opts.signal.addEventListener('abort', () => c.error(Object.assign(new Error('aborted'), { name: 'AbortError' }))); },
    }),
  }));
  const r = await mk(f).run({ probeId: 'p', targetIds: ['api'], timeoutMs: 20, reuseSession: false });
  assert.equal(r.checks[0].ok, false); assert.equal(r.checks[0].error, 'timeout'); assert.equal(r.checks[0].bytes, 100);
});

test('network error → ok false with error name', async () => {
  const f = fakeSession(() => { throw new TypeError('net::ERR_CONNECTION_RESET'); });
  const r = await mk(f).run({ probeId: 'p', targetIds: ['api'], timeoutMs: 1000, reuseSession: false });
  assert.deepEqual(r.checks[0], { targetId: 'api', ok: false, latencyMs: null, bytes: 0, error: 'TypeError' });
});

test('unknown target id ignored', async () => {
  const runner = mk(fakeSession());
  const r = await runner.run({ probeId: 'p', targetIds: ['evil'], timeoutMs: 10, reuseSession: false });
  assert.deepEqual(r.checks, []);
});

test('broken session never rejects', async () => {
  const runner = createProbeRunner({ session: { fromPartition() { throw new Error('no'); } }, targets, randomUUID: crypto.randomUUID });
  const r = await runner.run({ probeId: 'p', targetIds: ['api'], timeoutMs: 10, reuseSession: false });
  assert.equal(r.probeId, 'p');
  assert.equal(r.checks.length, 1);
  assert.equal(r.checks[0].ok, false);
  assertCheckShape(r.checks[0]);
});

test('garbage input never rejects', async () => {
  const r = await mk(fakeSession()).run(undefined);
  assert.deepEqual(r.checks, []);
});
