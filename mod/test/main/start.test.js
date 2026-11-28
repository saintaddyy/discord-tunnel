'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { EventEmitter } = require('node:events');
const { start, variantFromExecPath } = require('../../src/main/start.js');
const { MOD_VERSION } = require('../../src/shared/protocol.js');

function tempBase(t, { renderer = true } = {}) {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'tunnel-start-'));
  t.after(() => fs.rmSync(base, { recursive: true, force: true }));
  if (renderer) {
    fs.mkdirSync(path.join(base, 'dist'));
    fs.writeFileSync(path.join(base, 'dist', 'renderer.js'), 'RJS');
    fs.writeFileSync(path.join(base, 'dist', 'renderer.css'), 'RCSS');
  }
  return base;
}

function fakeElectron({ version = '1.0.9215', locale = 'ru' } = {}) {
  const app = new EventEmitter();
  app.isReady = () => true;
  app.getVersion = () => version;
  app.getLocale = () => locale;
  app.getPath = () => 'C:\\Users\\u\\Desktop';
  return { app, session: { defaultSession: {} }, ipcMain: { handle() {} }, BrowserWindow: class {} };
}

function deps(base, extra = {}) {
  const log = [];
  const client = {
    calls: [], started: false,
    start() { log.push('client.start'); this.started = true; },
    request(cmd, args) { this.calls.push([cmd, args]); return Promise.resolve(undefined); },
    state: 'disconnected',
  };
  const d = {
    log, client, clientOptions: null, injection: null, bridgeOptions: null, runs: [],
    processType: 'browser', execPath: 'C:\\Users\\u\\AppData\\Local\\Discord\\app-1.0.9215\\Discord.exe',
    env: { ProgramData: 'C:\\ProgramData' }, baseDir: base,
    createPipeClient: (o) => { d.clientOptions = o; return client; },
    createBridge: (o) => {
      d.bridgeOptions = o;
      return { events: [], states: [], broadcastEvent(m) { this.events.push(m); }, broadcastState(s) { this.states.push(s); }, addWebContents() {} };
    },
    createProbeRunner: () => ({ run: async (req) => { d.runs.push(req); return { probeId: req.probeId, checks: [] }; } }),
    registerPreload: (o) => { log.push('registerPreload'); d.preloadOptions = o; return 'registerPreloadScript'; },
    attachInjection: (o) => { log.push('attachInjection'); d.injection = o; },
    ...extra,
  };
  return d;
}

test('startsClientAndRegistersPreload', (t) => {
  const base = tempBase(t);
  const d = deps(base);
  const r = start(fakeElectron(), d);
  assert.ok(r);
  assert.deepEqual(d.log, ['registerPreload', 'attachInjection', 'client.start']);
  assert.equal(d.preloadOptions.preloadPath, path.join(base, 'preload', 'preload.js'));
  assert.equal(d.injection.rendererJs, 'RJS');
  assert.equal(d.injection.rendererCss, 'RCSS');
  assert.equal(d.injection.isAllowedUrl('https://discord.com/app'), true);
  assert.equal(typeof d.injection.onInjected, 'function');
  assert.deepEqual(d.clientOptions.hello(), { variant: 'stable', discordVersion: '1.0.9215', locale: 'ru', modVersion: MOD_VERSION });
  assert.equal(d.bridgeOptions.programDataDir, 'C:\\ProgramData');
  assert.equal(d.bridgeOptions.desktopDir, 'C:\\Users\\u\\Desktop');
});

test('hello fields are always strings', (t) => {
  const d = deps(tempBase(t));
  const e = fakeElectron({ version: undefined, locale: null });
  start(e, d);
  const h = d.clientOptions.hello();
  for (const k of ['variant', 'discordVersion', 'locale', 'modVersion']) assert.equal(typeof h[k], 'string', k);
  e.app.getVersion = () => { throw new Error('x'); };
  assert.equal(d.clientOptions.hello().discordVersion, '');
});

test('probeRequestIsAnsweredWithReportProbeResult', async (t) => {
  const d = deps(tempBase(t));
  const r = start(fakeElectron(), d);
  const data = { probeId: 'p-1', targetIds: ['api'], timeoutMs: 8000, reuseSession: false };
  d.clientOptions.onEvent({ event: 'probeRequest', data });
  await new Promise(res => setImmediate(res));
  assert.deepEqual(d.runs, [data]);
  assert.deepEqual(d.client.calls, [['reportProbeResult', { probeId: 'p-1', checks: [] }]]);
  assert.deepEqual(r.bridge.events, []); // not forwarded to the renderer
});

test('other events and states go to the bridge', (t) => {
  const d = deps(tempBase(t));
  const r = start(fakeElectron(), d);
  d.clientOptions.onEvent({ event: 'status', data: { state: 'on' } });
  d.clientOptions.onState('connected');
  assert.deepEqual(r.bridge.events, [{ event: 'status', data: { state: 'on' } }]);
  assert.deepEqual(r.bridge.states, ['connected']);
});

test('missingRendererFiles_StillStartsClient', (t) => {
  const d = deps(tempBase(t, { renderer: false }));
  start(fakeElectron(), d);
  assert.ok(d.client.started);
  assert.equal(d.injection, null);
});

test('not the main process → does nothing', (t) => {
  const d = deps(tempBase(t), { processType: 'renderer' });
  assert.equal(start(fakeElectron(), d), null);
  assert.deepEqual(d.log, []);
});

test('variantFromExecPath', () => {
  assert.equal(variantFromExecPath('C:\\x\\DiscordPTB.exe'), 'ptb');
  assert.equal(variantFromExecPath('C:\\x\\DiscordCanary.exe'), 'canary');
  assert.equal(variantFromExecPath('C:\\x\\Discord.exe'), 'stable');
  assert.equal(variantFromExecPath(undefined), 'stable');
});

test('variant from execPath reaches hello', (t) => {
  const d = deps(tempBase(t), { execPath: 'C:\\Users\\u\\AppData\\Local\\DiscordPTB\\app-1\\DiscordPTB.exe' });
  start(fakeElectron(), d);
  assert.equal(d.clientOptions.hello().variant, 'ptb');
});

test('end to end with real modules: hello, probe round trip, renderer invoke', async (t) => {
  const net = require('node:net');
  const crypto = require('node:crypto');
  const base = tempBase(t);
  const pipePath = `\\\\.\\pipe\\Tunnel-test-${crypto.randomUUID()}`;
  const seen = [];
  const sockets = new Set();
  const server = net.createServer(sock => {
    sockets.add(sock); sock.on('error', () => {});
    let buf = '';
    sock.on('data', dd => {
      buf += dd; let i;
      while ((i = buf.indexOf('\n')) >= 0) {
        const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1);
        seen.push(m);
        sock.write(JSON.stringify(m.cmd === 'getStatus' ? { id: m.id, ok: true, result: { state: 'on' } } : { id: m.id, ok: true }) + '\n');
        if (m.cmd === 'hello') sock.write(JSON.stringify({ event: 'probeRequest', data: { probeId: 'p-1', targetIds: ['api'], timeoutMs: 1000, reuseSession: false } }) + '\n');
      }
    });
  });
  await new Promise(r => server.listen(pipePath, r));
  const electron = fakeElectron();
  electron.session = {
    defaultSession: { registered: [], registerPreloadScript(s) { this.registered.push(s); } },
    fromPartition: () => ({ closeAllConnections: async () => {}, fetch: async () => ({ status: 200, body: new ReadableStream({ start(c) { c.enqueue(new Uint8Array(7)); c.close(); } }) }) }),
  };
  const handlers = {};
  electron.ipcMain = { handle(ch, fn) { handlers[ch] = fn; } };
  const r = start(electron, { processType: 'browser', execPath: 'C:\\x\\DiscordCanary.exe', env: {}, baseDir: base, pipePath });
  t.after(async () => { r.client.stop(); for (const s of sockets) s.destroy(); await new Promise(res => server.close(res)); });
  assert.equal(electron.session.defaultSession.registered.length, 1);
  const end = Date.now() + 3000;
  while (!seen.some(m => m.cmd === 'reportProbeResult') && Date.now() < end) await new Promise(res => setTimeout(res, 5));
  assert.equal(seen[0].cmd, 'hello');
  assert.equal(seen[0].args.variant, 'canary');
  const report = seen.find(m => m.cmd === 'reportProbeResult');
  assert.deepEqual(report.args, { probeId: 'p-1', checks: [{ targetId: 'api', ok: true, latencyMs: report.args.checks[0].latencyMs, bytes: 7, error: null }] });
  const top = { url: 'https://discord.com/app' };
  assert.deepEqual(await handlers['tunnel:invoke']({ senderFrame: top, sender: { mainFrame: top } }, 'getStatus'), { ok: true, result: { state: 'on' } });
});

test('loader_neverThrows', () => {
  const loader = path.join(__dirname, '..', '..', 'src', 'loader.js');
  // Plain node: require('electron') fails (or yields a non-Electron value); loader must swallow it.
  const r = spawnSync(process.execPath, ['-e', `require(${JSON.stringify(loader)}); require(${JSON.stringify(loader)}); console.log('alive')`], { encoding: 'utf8' });
  assert.equal(r.status, 0, r.stderr);
  assert.match(r.stdout, /alive/);
  assert.doesNotMatch(r.stderr, /Uncaught|triggerUncaughtException/);
});
