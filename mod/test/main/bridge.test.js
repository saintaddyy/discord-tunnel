'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createBridge, RENDERER_COMMANDS } = require('../../src/main/bridge.js');
const { validateArgs } = require('../../src/main/validate.js');
const { isAllowedSender, isAllowedUrl, ALLOWED_ORIGINS } = require('../../src/main/origins.js');

const fakeClientReply = { mode: 'zapret', state: 'on' };

function setup({ reply = async () => fakeClientReply, programDataDir = 'C:\\ProgramData', desktopDir = 'C:\\Desktop' } = {}) {
  const ipcMain = { handlers: {}, handle(ch, fn) { this.handlers[ch] = fn; } };
  const client = { calls: [], request(cmd, args) { this.calls.push(args === undefined ? [cmd] : [cmd, args]); return reply(cmd, args); } };
  const bridge = createBridge({ ipcMain, client, fs, path, desktopDir, programDataDir });
  const invoke = (event, cmd, args) => ipcMain.handlers['tunnel:invoke'](event, cmd, args);
  return { ipcMain, client, bridge, invoke };
}

const top = { url: 'https://discord.com/channels/@me' };
const ev = (frame = top) => ({ senderFrame: frame, sender: { mainFrame: top } });

function refusedWith(ctx) {
  return async (p) => {
    const r = await p;
    assert.equal(r.ok, false);
    assert.equal(r.error.code, 'badRequest');
    assert.equal(typeof r.error.message, 'string');
    assert.deepEqual(ctx.client.calls, []);
  };
}

test('renderer command list excludes main-only commands', () => {
  assert.deepEqual([...RENDERER_COMMANDS].sort(), ['buildDiagnostics', 'checkUpdate', 'getStatus', 'installUpdate', 'reportVoice',
    'selectStrategy', 'setEnabled', 'setSetting', 'startProbe', 'stopConflict']);
});

test('forwards allowed command', async () => {
  const ctx = setup();
  assert.deepEqual(await ctx.invoke(ev(), 'setEnabled', { enabled: true }), { ok: true, result: fakeClientReply });
  assert.deepEqual(ctx.client.calls, [['setEnabled', { enabled: true }]]);
});

test('command without args forwards undefined args', async () => {
  const ctx = setup();
  await ctx.invoke(ev(), 'getStatus');
  await ctx.invoke(ev(), 'checkUpdate', {});
  assert.deepEqual(ctx.client.calls, [['getStatus'], ['checkUpdate']]);
});

test('result omitted when the service sent none', async () => {
  const ctx = setup({ reply: async () => undefined });
  assert.deepEqual(await ctx.invoke(ev(), 'reportVoice', { state: 'none', inCall: false, pingMs: null, source: 'none' }), { ok: true });
});

test('refuses subframe', () => { const ctx = setup(); return refusedWith(ctx)(ctx.invoke(ev({ url: 'https://discord.com/x' }), 'getStatus')); });
test('refuses missing senderFrame', () => { const ctx = setup(); return refusedWith(ctx)(ctx.invoke({ sender: { mainFrame: top } }, 'getStatus')); });
test('refuses foreign origin', () => {
  const ctx = setup(); const f = { url: 'https://evil.example/' };
  return refusedWith(ctx)(ctx.invoke({ senderFrame: f, sender: { mainFrame: f } }, 'getStatus'));
});
test('refuses look-alike origin', () => {
  const ctx = setup(); const f = { url: 'https://discord.com.evil.example/' };
  return refusedWith(ctx)(ctx.invoke({ senderFrame: f, sender: { mainFrame: f } }, 'getStatus'));
});
test('refuses main-only commands', async () => {
  const ctx = setup();
  await refusedWith(ctx)(ctx.invoke(ev(), 'reportProbeResult', {}));
  await refusedWith(ctx)(ctx.invoke(ev(), 'hello', {}));
  await refusedWith(ctx)(ctx.invoke(ev(), 'toString'));
  await refusedWith(ctx)(ctx.invoke(ev(), 42));
});
test('refuses extra arg keys', () => { const ctx = setup(); return refusedWith(ctx)(ctx.invoke(ev(), 'setEnabled', { enabled: true, path: 'C:\\x' })); });

test('validateArgs', () => {
  const ok = [
    ['setEnabled', { enabled: false }], ['selectStrategy', { strategyId: 'general (ALT3)' }], ['startProbe', { confirmDuringCall: true }],
    ['setSetting', { key: 'autoOn', value: true }], ['setSetting', { key: 'failover', value: false }], ['setSetting', { key: 'updateMode', value: 'auto' }],
    ['stopConflict', { conflictId: 'service:GoodbyeDPI' }], ['stopConflict', { conflictId: 'process:winws.exe:1234' }],
    ['reportVoice', { state: 'connected', inCall: true, pingMs: 48, source: 'store' }], ['reportVoice', { state: 'unknown', inCall: false, pingMs: null, source: 'none' }],
    ['getStatus', undefined], ['getStatus', {}], ['checkUpdate', undefined], ['installUpdate', {}], ['buildDiagnostics', undefined],
  ];
  for (const [c, a] of ok) assert.equal(validateArgs(c, a), true, `${c} ${JSON.stringify(a)}`);
  const bad = [
    ['setEnabled', {}], ['setEnabled', { enabled: 'true' }], ['setEnabled', undefined], ['setEnabled', null], ['setEnabled', [true]],
    ['selectStrategy', { strategyId: 'x'.repeat(129) }], ['selectStrategy', { strategyId: 5 }],
    ['startProbe', { confirmDuringCall: 1 }],
    ['setSetting', { key: 'autoOn', value: 'offer' }], ['setSetting', { key: 'updateMode', value: true }], ['setSetting', { key: 'updateMode', value: 'never' }],
    ['setSetting', { key: 'zapretPath', value: 'C:\\' }], ['setSetting', { key: '__proto__', value: true }],
    ['stopConflict', { conflictId: 'explorer.exe' }], ['stopConflict', { conflictId: 'service:' + 'x'.repeat(130) }],
    ['reportVoice', { state: 'weird', inCall: true, pingMs: 1, source: 'store' }], ['reportVoice', { state: 'none', inCall: false, pingMs: 1.5, source: 'store' }],
    ['reportVoice', { state: 'none', inCall: false, pingMs: null, source: 'web' }], ['reportVoice', { state: 'none', inCall: false, source: 'none' }],
    ['getStatus', { x: 1 }], ['getStatus', 'x'], ['reportProbeResult', {}], ['hello', {}], ['nope', undefined],
  ];
  for (const [c, a] of bad) assert.equal(validateArgs(c, a), false, `${c} ${JSON.stringify(a)}`);
});

test('isAllowedUrl', () => {
  assert.deepEqual(ALLOWED_ORIGINS, ['https://discord.com', 'https://ptb.discord.com', 'https://canary.discord.com']);
  assert.equal(isAllowedUrl('https://canary.discord.com/app'), true);
  assert.equal(isAllowedUrl('http://discord.com/app'), false);
  assert.equal(isAllowedUrl('not a url'), false);
  assert.equal(isAllowedUrl(undefined), false);
  assert.equal(isAllowedSender({ senderFrame: top, sender: { mainFrame: top } }), true);
  assert.equal(isAllowedSender(null), false);
});

test('service error becomes an envelope with its code, never a rejection', async () => {
  const ctx = setup({ reply: async () => { throw Object.assign(new Error('x'), { code: 'rateLimited' }); } });
  assert.deepEqual(await ctx.invoke(ev(), 'setEnabled', { enabled: true }), { ok: false, error: { code: 'rateLimited', message: 'x' } });
});

test('not connected → envelope code notConnected', async () => {
  const ctx = setup({ reply: async () => { throw Object.assign(new Error('Not connected'), { code: 'notConnected' }); } });
  const r = await ctx.invoke(ev(), 'getStatus');
  assert.equal(r.ok, false); assert.equal(r.error.code, 'notConnected');
});

test('error without code → internal; synchronous throw → envelope', async () => {
  const ctx = setup({ reply: () => { throw new Error('sync'); } });
  assert.deepEqual(await ctx.invoke(ev(), 'getStatus'), { ok: false, error: { code: 'internal', message: 'sync' } });
});

test('result survives structured clone', async () => {
  for (const reply of [async () => fakeClientReply, async () => { throw Object.assign(new Error('x'), { code: 'busy' }); }]) {
    const ctx = setup({ reply });
    const r = await ctx.invoke(ev(), 'getStatus');
    assert.deepEqual(structuredClone(r), r);
    if (!r.ok) assert.equal(Object.getPrototypeOf(r.error), Object.prototype);
  }
});

function tempDirs(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'tunnel-bridge-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const programDataDir = path.join(root, 'ProgramData');
  const desktopDir = path.join(root, 'Desktop');
  const diag = path.join(programDataDir, 'Tunnel', 'diagnostics');
  fs.mkdirSync(diag, { recursive: true }); fs.mkdirSync(desktopDir);
  return { root, programDataDir, desktopDir, diag };
}

test('diagnostics copied to desktop', async (t) => {
  const d = tempDirs(t);
  const zip = path.join(d.diag, 'Tunnel-diagnostics-20261127T120000.zip');
  fs.writeFileSync(zip, 'PK-data');
  fs.writeFileSync(path.join(d.desktopDir, 'Tunnel-diagnostics-20261127T120000.zip'), 'old'); // overwritten
  const ctx = setup({ reply: async () => ({ zipPath: zip }), programDataDir: d.programDataDir, desktopDir: d.desktopDir });
  const r = await ctx.invoke(ev(), 'buildDiagnostics');
  const desktopPath = path.join(d.desktopDir, 'Tunnel-diagnostics-20261127T120000.zip');
  assert.deepEqual(r, { ok: true, result: { desktopPath } });
  assert.equal(fs.readFileSync(desktopPath, 'utf8'), 'PK-data');
});

test('diagnostics path outside folder refused', async (t) => {
  const d = tempDirs(t);
  for (const zipPath of ['C:\\Windows\\x.zip', path.join(d.diag, 'evil.zip'), path.join(d.diag, '..', 'Tunnel-diagnostics-1.zip'),
    path.join(d.diag, 'sub', 'Tunnel-diagnostics-1.zip'), 'Tunnel-diagnostics-1.zip', 42]) {
    const ctx = setup({ reply: async () => ({ zipPath }), programDataDir: d.programDataDir, desktopDir: d.desktopDir });
    const r = await ctx.invoke(ev(), 'buildDiagnostics');
    assert.equal(r.ok, false, String(zipPath)); assert.equal(r.error.code, 'badRequest');
  }
  assert.deepEqual(fs.readdirSync(d.desktopDir), []);
});

test('diagnostics copy error → internal', async (t) => {
  const d = tempDirs(t);
  const zip = path.join(d.diag, 'Tunnel-diagnostics-20261127T120000.zip'); // never created
  const ctx = setup({ reply: async () => ({ zipPath: zip }), programDataDir: d.programDataDir, desktopDir: d.desktopDir });
  const r = await ctx.invoke(ev(), 'buildDiagnostics');
  assert.equal(r.ok, false); assert.equal(r.error.code, 'internal');
});

function fakeWc() {
  const handlers = {};
  return {
    sent: [], destroyed: false,
    send(ch, payload) { this.sent.push([ch, payload]); },
    isDestroyed() { return this.destroyed; },
    once(evName, fn) { handlers[evName] = fn; }, on(evName, fn) { handlers[evName] = fn; },
    destroy() { this.destroyed = true; handlers.destroyed?.(); },
  };
}

test('broadcasts go to every live registered webContents with exact payloads', () => {
  const ctx = setup();
  const a = fakeWc(), b = fakeWc();
  ctx.bridge.addWebContents(a); ctx.bridge.addWebContents(b); ctx.bridge.addWebContents(a);
  ctx.bridge.broadcastEvent({ event: 'status', data: { state: 'on' }, extra: 1 });
  ctx.bridge.broadcastState('connected');
  assert.deepEqual(a.sent, [['tunnel:event', { event: 'status', data: { state: 'on' } }], ['tunnel:state', 'connected']]);
  b.destroy();
  ctx.bridge.broadcastState('disconnected');
  assert.equal(b.sent.length, 2);
  assert.deepEqual(a.sent[2], ['tunnel:state', 'disconnected']);
});

test('broadcast survives a throwing send', () => {
  const ctx = setup();
  const a = fakeWc(); a.send = () => { throw new Error('gone'); };
  const b = fakeWc();
  ctx.bridge.addWebContents(a); ctx.bridge.addWebContents(b);
  ctx.bridge.broadcastState('connected');
  assert.deepEqual(b.sent, [['tunnel:state', 'connected']]);
});

test('addWebContents replays the current pipe state to the window, also on a re-injection', () => {
  const ctx = setup();
  ctx.client.state = 'connected';
  const a = fakeWc();
  ctx.bridge.addWebContents(a);
  assert.deepEqual(a.sent, [['tunnel:state', 'connected']]);
  ctx.client.state = 'disconnected';
  ctx.bridge.addWebContents(a); // page reload: injected again
  assert.deepEqual(a.sent[1], ['tunnel:state', 'disconnected']);
  ctx.bridge.broadcastState('connecting');
  assert.equal(a.sent.length, 3, 'registered once, so one broadcast');
});

test('sender check accepts a second wrapper of the same top frame, refuses a different frame with ids', () => {
  const main = { url: 'https://discord.com/app', frameTreeNodeId: 1, processId: 7, routingId: 3 };
  const same = { ...main };
  const sub = { url: 'https://discord.com/app', frameTreeNodeId: 2, processId: 7, routingId: 4 };
  assert.equal(isAllowedSender({ senderFrame: same, sender: { mainFrame: main } }), true);
  assert.equal(isAllowedSender({ senderFrame: sub, sender: { mainFrame: main } }), false);
  assert.equal(isAllowedSender({ senderFrame: { url: main.url }, sender: { mainFrame: { url: main.url } } }), false, 'no ids, not identical');
});
