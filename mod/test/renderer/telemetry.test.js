'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { jsdom } = require('./helpers.js');
const { mapRtcState, findRtcStore, readDomState, createVoiceTelemetry } = require('../../src/renderer/telemetry.js');

test('mapRtcState table', () => {
  assert.deepEqual(mapRtcState('RTC_CONNECTED', '1'), { state: 'connected', inCall: true });
  assert.deepEqual(mapRtcState('SOMETHING_NEW', '1'), { state: 'unknown', inCall: true });
  assert.deepEqual(mapRtcState(null, null), { state: 'none', inCall: false });
  assert.deepEqual(mapRtcState('RTC_CONNECTED', null), { state: 'none', inCall: false });
  assert.deepEqual(mapRtcState('NO_ROUTE', '1'), { state: 'noRoute', inCall: true });
  for (const s of ['RTC_DISCONNECTED', 'DISCONNECTED']) assert.deepEqual(mapRtcState(s, '1'), { state: 'disconnected', inCall: true });
  for (const s of ['AWAITING_ENDPOINT', 'AUTHENTICATING', 'CONNECTING', 'RTC_CONNECTING', 'ICE_CHECKING', 'DTLS_CONNECTING']) {
    assert.deepEqual(mapRtcState(s, '1'), { state: 'connecting', inCall: true });
  }
  assert.deepEqual(mapRtcState(undefined, '1'), { state: 'unknown', inCall: true });
});

function fakeWebpack(modules) {
  const chunk = [];
  chunk.push = function push(entry) {
    const runtime = entry[2];
    if (typeof runtime === 'function') runtime({ c: modules });
    return Array.prototype.push.call(this, entry);
  };
  return chunk;
}

test('store found through fake webpack chunk, never mutated', () => {
  const store = Object.freeze({ getState: () => 'RTC_CONNECTED', getChannelId: () => '42', getLastPing: () => 51.6 });
  const other = Object.freeze({ getState: () => 'x' });
  const window = { webpackChunkdiscord_app: fakeWebpack({
    1: { exports: { default: other } },
    2: { exports: null },
    3: { exports: { Z: store } },
  }) };
  const found = findRtcStore(window);
  assert.equal(found.getState(), 'RTC_CONNECTED');
  assert.equal(found.getChannelId(), '42');
  assert.equal(found.getLastPing(), 52);
});

test('store with getPings is found and last ping is read', () => {
  const store = { getState: () => 'RTC_CONNECTED', getChannelId: () => '1', getPings: () => [{ time: 1, value: 40 }, { time: 2, value: 61 }] };
  const window = { webpackChunkdiscord_app: fakeWebpack({ 7: { exports: store } }) };
  assert.equal(findRtcStore(window).getLastPing(), 61);
});

test('findRtcStore: no webpack, throwing getter, or no match → null', () => {
  assert.equal(findRtcStore({}), null);
  assert.equal(findRtcStore(null), null);
  const evil = {};
  Object.defineProperty(evil, 'default', { enumerable: true, get() { throw new Error('nope'); } });
  assert.equal(findRtcStore({ webpackChunkdiscord_app: fakeWebpack({ 1: { exports: evil } }) }), null);
  assert.equal(findRtcStore({ webpackChunkdiscord_app: { push() { throw new Error('x'); } } }), null);
});

test('store is found under any export name, next to exports whose getters throw', () => {
  const store = { getState: () => 'RTC_CONNECTING', getChannelId: () => '7', getLastPing: () => 12 };
  const exp = {};
  Object.defineProperty(exp, 'a', { enumerable: true, get() { throw new ReferenceError('not initialised yet'); } });
  Object.defineProperty(exp, 'Ay', { enumerable: true, get: () => store });
  const window = { webpackChunkdiscord_app: fakeWebpack({ 1: { exports: { x: 1, y: null, z: 'str' } }, 2: { exports: exp } }) };
  window.document = {};
  const found = findRtcStore(window);
  assert.equal(found.getState(), 'RTC_CONNECTING');
  assert.equal(found.getLastPing(), 12);
});

test('findRtcStore skips window / document exports', () => {
  const window = { getState() {}, getChannelId() {}, getLastPing() {} };
  window.document = { getState() {}, getChannelId() {}, getLastPing() {} };
  window.webpackChunkdiscord_app = fakeWebpack({ 1: { exports: window }, 2: { exports: window.document } });
  assert.equal(findRtcStore(window), null);
});

test('webpack runtime not started yet: one queued entry, the store is found once the runtime has run it', () => {
  const chunk = []; // plain array: what the page has before webpack's runtime replaces push
  const window = { webpackChunkdiscord_app: chunk, document: {} };
  assert.equal(findRtcStore(window), null);
  assert.equal(findRtcStore(window), null);
  assert.equal(chunk.length, 1);
  const store = { getState: () => 'NO_ROUTE', getChannelId: () => '3', getLastPing: () => null };
  chunk[0][2]({ c: { 5: { exports: { ZP: store } } } }); // the runtime processing the queue
  assert.equal(findRtcStore(window).getState(), 'NO_ROUTE');
});

test('DOM fallback by class prefix only', () => {
  const { document } = jsdom('voice-panel.html');
  assert.deepEqual(readDomState(document), { state: 'connected', inCall: true });
  const el = document.querySelector('[class*="rtcConnectionStatus"]');
  el.className = 'rtcConnectionStatus_f2d9c4 rtcConnectionStatusConnecting_f2d9c4';
  assert.deepEqual(readDomState(document), { state: 'connecting', inCall: true });
  el.className = 'rtcConnectionStatus_f2d9c4 rtcConnectionStatusError_f2d9c4';
  assert.deepEqual(readDomState(document), { state: 'noRoute', inCall: true });
  el.className = 'rtcConnectionStatus_f2d9c4';
  el.textContent = 'Voice Connected'; // visible text is never read
  assert.deepEqual(readDomState(document), { state: 'unknown', inCall: true });
  assert.equal(readDomState(jsdom('idle.html').document), null);
});

function fakeTimers() {
  const t = { fns: [], setInterval(fn) { t.fns.push(fn); return t.fns.length; }, clearInterval() { t.fns = []; }, tick() { for (const f of t.fns) f(); } };
  return t;
}

test('Telemetry_NoSource_ReportsUnknown', () => {
  const { document } = jsdom('idle.html');
  const reports = [];
  const timers = fakeTimers();
  const tel = createVoiceTelemetry({ window: {}, document, report: (v) => reports.push(v), setInterval: timers.setInterval, clearInterval: timers.clearInterval });
  tel.start();
  assert.deepEqual(reports, [{ state: 'unknown', inCall: false, source: 'none', pingMs: null }]);
  timers.tick();
  assert.equal(reports.length, 1, 'no change and not in a call → no repeat');
  tel.stop();
});

test('reports on change and every tick in call', () => {
  const { document } = jsdom('idle.html');
  let state = 'RTC_CONNECTING';
  let channel = '5';
  let ping = 33.4;
  const store = { getState: () => state, getChannelId: () => channel, getLastPing: () => ping };
  const window = { webpackChunkdiscord_app: fakeWebpack({ 1: { exports: { default: store } } }) };
  const reports = [];
  const timers = fakeTimers();
  const tel = createVoiceTelemetry({ window, document, report: (v) => reports.push(v), setInterval: timers.setInterval, clearInterval: timers.clearInterval });
  tel.start();
  assert.deepEqual(reports[0], { state: 'connecting', inCall: true, pingMs: 33, source: 'store' });
  timers.tick();
  assert.equal(reports.length, 2, 'in call → every tick');
  state = 'RTC_CONNECTED';
  ping = Number.NaN;
  timers.tick();
  assert.deepEqual(reports[2], { state: 'connected', inCall: true, pingMs: null, source: 'store' });
  channel = null;
  timers.tick();
  assert.deepEqual(reports[3], { state: 'none', inCall: false, pingMs: null, source: 'store' });
  timers.tick();
  assert.equal(reports.length, 4, 'out of call and unchanged → silent');
  tel.stop();
  timers.tick();
  assert.equal(reports.length, 4);
});

test('pingMs is always an integer or null', () => {
  const { document } = jsdom('idle.html');
  for (const [raw, want] of [[-1, null], ['42', null], [Infinity, null], [undefined, null], [0, 0], [12.5, 13]]) {
    const store = { getState: () => 'RTC_CONNECTED', getChannelId: () => '1', getLastPing: () => raw };
    const reports = [];
    const timers = fakeTimers();
    createVoiceTelemetry({ window: { webpackChunkdiscord_app: fakeWebpack({ 1: { exports: store } }) }, document,
      report: (v) => reports.push(v), setInterval: timers.setInterval, clearInterval: timers.clearInterval }).start();
    assert.equal(reports[0].pingMs, want, String(raw));
  }
});

test('store getState throwing falls back to DOM', () => {
  const { document } = jsdom('voice-panel.html');
  const store = { getState: () => { throw new Error('changed'); }, getChannelId: () => '1', getLastPing: () => 10 };
  const window = { webpackChunkdiscord_app: fakeWebpack({ 1: { exports: store } }) };
  const reports = [];
  const timers = fakeTimers();
  createVoiceTelemetry({ window, document, report: (v) => reports.push(v), setInterval: timers.setInterval, clearInterval: timers.clearInterval }).start();
  assert.deepEqual(reports[0], { state: 'connected', inCall: true, pingMs: null, source: 'dom' });
});

test('missing store is looked up again only after 60 s, with a single chunk push', () => {
  const { document } = jsdom('idle.html');
  let pushes = 0;
  const modules = {};
  const chunk = fakeWebpack(modules);
  const push = chunk.push;
  chunk.push = function (e) { pushes++; return push.call(this, e); };
  let now = 1000;
  const timers = fakeTimers();
  const reports = [];
  createVoiceTelemetry({ window: { webpackChunkdiscord_app: chunk }, document, now: () => now, report: (v) => reports.push(v),
    setInterval: timers.setInterval, clearInterval: timers.clearInterval }).start();
  timers.tick();
  assert.equal(pushes, 1);
  modules[9] = { exports: { getState: () => 'RTC_CONNECTED', getChannelId: () => '1', getLastPing: () => 20 } };
  now += 30000;
  timers.tick();
  assert.notEqual(reports.at(-1).source, 'store', 'not looked up again before 60 s');
  now += 31000;
  timers.tick();
  assert.equal(reports.at(-1).source, 'store');
  assert.equal(pushes, 1, 'webpack is asked for its require once per page, not on every lookup');
});

test('a throwing or rejecting report never breaks the loop', async () => {
  const { document } = jsdom('voice-panel.html');
  const timers = fakeTimers();
  let n = 0;
  const tel = createVoiceTelemetry({ window: {}, document, report: () => { n++; if (n === 1) throw new Error('x'); return Promise.reject(new Error('y')); },
    setInterval: timers.setInterval, clearInterval: timers.clearInterval });
  const warn = console.warn; console.warn = () => {};
  try {
    assert.doesNotThrow(() => tel.start());
    assert.doesNotThrow(() => timers.tick());
    await new Promise((r) => setImmediate(r));
  } finally { console.warn = warn; }
  assert.equal(n, 2);
});
