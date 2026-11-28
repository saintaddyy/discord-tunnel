'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { JSDOM } = require('jsdom');
const { fixture, jsdom, goldenStatus } = require('./helpers.js');
const { boot } = require('../../src/renderer/index.js');

const MOD = path.join(__dirname, '..', '..');
const read = (f) => fs.readFileSync(path.join(MOD, f), 'utf8');
const flush = () => new Promise((r) => setImmediate(r));

function fakeNative(reply = { ok: true, result: goldenStatus() }) {
  const n = { calls: [], eventCb: null, stateCb: null };
  n.invoke = (cmd, args) => { n.calls.push([cmd, args]); return Promise.resolve(cmd === 'getStatus' ? reply : { ok: true }); };
  n.onEvent = (cb) => { n.eventCb = cb; };
  n.onState = (cb) => { n.stateCb = cb; };
  return n;
}

test('bundle builds', () => {
  execFileSync(process.execPath, ['build.mjs'], { cwd: MOD, stdio: 'pipe' });
  assert.ok(fs.existsSync(path.join(MOD, 'dist/renderer.js')));
  assert.ok(fs.existsSync(path.join(MOD, 'dist/renderer.css')));
  assert.equal(read('dist/renderer.css'), read('src/renderer/styles.css'));
});

test('bundle has no network APIs', () => {
  const s = read('dist/renderer.js').replaceAll('http://www.w3.org/2000/svg', '');
  for (const bad of ['fetch(', 'XMLHttpRequest', 'new WebSocket', 'EventSource', 'http://', 'https://']) assert.ok(!s.includes(bad), bad);
  assert.ok(!s.includes('probe-targets'), 'no probe targets in the renderer');
  const css = read('dist/renderer.css');
  assert.ok(!css.includes('url('));
  assert.ok(!/@import/i.test(css));
});

function bundleWindow(file = 'idle.html', native = fakeNative()) {
  const dom = new JSDOM(fixture(file), { runScripts: 'outside-only', pretendToBeVisual: true });
  dom.window.TunnelNative = native;
  return { dom, window: dom.window, document: dom.window.document, native };
}

test('bundle is idempotent in jsdom', async () => {
  const code = read('dist/renderer.js');
  const { window, document, native } = bundleWindow();
  window.eval(code);
  window.eval(code);
  await flush();
  assert.equal(document.querySelectorAll('.tunnel-shield').length, 1);
  assert.equal(native.calls.filter((c) => c[0] === 'getStatus').length, 1);
  window.__tunnelUi.stop();
  window.close();
});

test('no TunnelNative → no DOM changes, no throw', () => {
  const code = read('dist/renderer.js');
  const dom = new JSDOM(fixture('idle.html'), { runScripts: 'outside-only' });
  const before = dom.window.document.documentElement.outerHTML;
  assert.doesNotThrow(() => dom.window.eval(code));
  assert.equal(dom.window.document.documentElement.outerHTML, before);
  assert.equal(dom.window.__tunnelUi, undefined);
});

test('popout / overlay windows get nothing', () => {
  for (const url of ['https://discord.com/popout', 'https://discord.com/overlay/x']) {
    const dom = new JSDOM(fixture('idle.html'), { url });
    dom.window.TunnelNative = fakeNative();
    const before = dom.window.document.documentElement.outerHTML;
    assert.equal(boot({ window: dom.window, document: dom.window.document }), null);
    assert.equal(dom.window.document.documentElement.outerHTML, before);
    assert.equal(dom.window.TunnelNative.calls.length, 0);
  }
});

test('boot: initial getStatus ok → connected with status; events and state update the store', async () => {
  const { window, document, native } = jsdom('voice-panel.html');
  window.TunnelNative = fakeNative();
  const ui = boot({ window, document });
  await flush();
  try {
    assert.equal(ui.store.get().conn, 'connected');
    assert.equal(ui.store.get().status.strategy, 'general (ALT3)');
    assert.equal(document.querySelectorAll('.tunnel-plate').length, 1);
    window.TunnelNative.eventCb({ event: 'status', data: { ...goldenStatus(), strategy: 'general' } });
    assert.equal(ui.store.get().status.strategy, 'general');
    window.TunnelNative.eventCb({ event: 'probeRequest', data: { probeId: 'x' } });
    assert.equal(ui.store.get().status.strategy, 'general');
    window.TunnelNative.stateCb('disconnected');
    assert.equal(ui.store.get().conn, 'disconnected');
    assert.equal(document.querySelector('.tunnel-shield').dataset.dot, 'grey');
    window.TunnelNative.stateCb('connected');
    await flush();
    assert.equal(window.TunnelNative.calls.filter((c) => c[0] === 'getStatus').length, 2, 'refresh on reconnect');
    void native;
  } finally { ui.stop(); window.close(); }
});

test('boot: getStatus notConnected → disconnected', async () => {
  const { window, document } = jsdom('idle.html');
  window.TunnelNative = fakeNative({ ok: false, error: { code: 'notConnected', message: 'x' } });
  const ui = boot({ window, document });
  await flush();
  try {
    assert.equal(ui.store.get().conn, 'disconnected');
    assert.equal(document.querySelector('.tunnel-shield').dataset.dot, 'grey');
  } finally { ui.stop(); window.close(); }
});

test('boot: telemetry reports through reportVoice', async () => {
  const { window, document } = jsdom('voice-panel.html');
  window.TunnelNative = fakeNative();
  const ui = boot({ window, document });
  await flush();
  try {
    const r = window.TunnelNative.calls.find((c) => c[0] === 'reportVoice');
    assert.deepEqual(r[1], { state: 'connected', inCall: true, pingMs: null, source: 'dom' });
  } finally { ui.stop(); window.close(); }
});

test('boot: language follows <html lang>', async () => {
  const { window, document } = jsdom('voice-panel.html'); // lang="ru"
  window.TunnelNative = fakeNative();
  const ui = boot({ window, document });
  await flush();
  try {
    assert.equal(document.querySelector('.tunnel-plate-label').textContent, 'Обход');
    document.documentElement.lang = 'en-US';
    await new Promise((r) => setTimeout(r, 200));
    assert.equal(document.querySelector('.tunnel-plate-label').textContent, 'Bypass');
  } finally { ui.stop(); window.close(); }
});

test('boot: Auto during a call opens a native-looking confirm, Escape declines', async () => {
  const { window, document } = jsdom('voice-panel.html');
  const native = fakeNative();
  native.invoke = (cmd, args) => {
    native.calls.push([cmd, args]);
    if (cmd === 'startProbe') return Promise.resolve({ ok: false, error: { code: 'callActive', message: 'x' } });
    return Promise.resolve({ ok: true, result: goldenStatus() });
  };
  window.TunnelNative = native;
  const ui = boot({ window, document });
  await flush();
  try {
    const p = ui.actions.auto();
    await flush();
    assert.ok(document.querySelector('.tunnel-modal'));
    document.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await p;
    assert.equal(document.querySelector('.tunnel-modal'), null);
    assert.equal(native.calls.filter((c) => c[0] === 'startProbe').length, 1);
  } finally { ui.stop(); window.close(); }
});

test('boot: errors show a toast', async () => {
  const { window, document } = jsdom('idle.html');
  const native = fakeNative();
  native.invoke = (cmd) => Promise.resolve(cmd === 'getStatus' ? { ok: true, result: goldenStatus() } : { ok: false, error: { code: 'rateLimited', message: 'x' } });
  window.TunnelNative = native;
  const ui = boot({ window, document });
  await flush();
  try {
    await ui.actions.toggle();
    assert.match(document.querySelector('.tunnel-toast').textContent, /wait a couple of seconds/);
  } finally { ui.stop(); window.close(); }
});

test('boot: nothing says "service not running" before the first getStatus answer; retries (connecting) do not blink', async () => {
  const { window, document } = jsdom('voice-panel.html');
  const native = fakeNative();
  let answer;
  native.invoke = (cmd, args) => { native.calls.push([cmd, args]); return cmd === 'getStatus' ? new Promise((r) => { answer = r; }) : Promise.resolve({ ok: true }); };
  window.TunnelNative = native;
  const ui = boot({ window, document });
  await flush();
  try {
    assert.equal(ui.store.get().conn, 'connecting');
    assert.equal(document.querySelector('.tunnel-plate-message').textContent, 'Подключение…'); // fixture lang="ru"
    assert.ok(!document.querySelector('.tunnel-shield').title.includes('не запущена'));
    answer({ ok: false, error: { code: 'notConnected', message: 'x' } });
    await flush();
    assert.equal(ui.store.get().conn, 'disconnected');
    assert.equal(document.querySelector('.tunnel-plate-message').textContent, 'Служба не запущена');
    native.stateCb('connecting'); // the pipe client retrying while the service is down
    assert.equal(ui.store.get().conn, 'disconnected');
  } finally { ui.stop(); window.close(); }
});

test('boot: a first getStatus that fails for any other reason ends "connecting" too', async () => {
  for (const reply of [{ ok: false, error: { code: 'internal', message: 'timeout' } }, { ok: false, error: { code: 'badRequest', message: 'x' } }, null]) {
    const { window, document } = jsdom('idle.html');
    window.TunnelNative = fakeNative(reply);
    const ui = boot({ window, document });
    await flush();
    try { assert.equal(ui.store.get().conn, 'disconnected'); } finally { ui.stop(); window.close(); }
  }
});

test('boot: a pipe that connects and is dropped again never shows as connected', async () => {
  const { window, document } = jsdom('idle.html');
  window.TunnelNative = fakeNative({ ok: false, error: { code: 'notConnected', message: 'x' } });
  const ui = boot({ window, document });
  await flush();
  try {
    const seen = [];
    ui.store.subscribe((st) => seen.push(st.conn));
    window.TunnelNative.stateCb('connected'); // main: socket open …
    window.TunnelNative.stateCb('disconnected'); // … and closed by the service at once
    await flush();
    assert.ok(!seen.includes('connected'), seen.join(','));
    assert.equal(ui.store.get().conn, 'disconnected');
  } finally { ui.stop(); window.close(); }
});
