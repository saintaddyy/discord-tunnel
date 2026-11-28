'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { EventEmitter } = require('node:events');

const PRELOAD = path.join(__dirname, '..', '..', 'src', 'preload', 'preload.js');
const { install } = require(PRELOAD);

function setup({ origin = 'https://discord.com', top = true, invoke } = {}) {
  const exposed = {};
  const contextBridge = { exposeInMainWorld(name, api) { exposed[name] = api; } };
  const ipcRenderer = new EventEmitter();
  ipcRenderer.invokes = [];
  ipcRenderer.invoke = invoke ?? (async (...a) => { ipcRenderer.invokes.push(a); return { ok: true, result: { state: 'on' } }; });
  const window = {}; window.top = top ? window : {};
  install({ contextBridge, ipcRenderer, window, location: { origin } });
  return { exposed, ipcRenderer };
}

test('preload.js requires nothing but electron', () => {
  const src = fs.readFileSync(PRELOAD, 'utf8');
  assert.ok(!/require\(\s*['"]\./.test(src), 'relative require');
  const literals = [...src.matchAll(/require\(\s*(['"])([^'"]+)\1\s*\)/g)].map(m => m[2]);
  assert.deepEqual([...new Set(literals)], ['electron']);
  assert.ok(!src.includes('protocol'));
});

test('preload exposes only in allowed top frame', () => {
  assert.deepEqual(setup({ top: false }).exposed, {});
  assert.deepEqual(setup({ origin: 'https://evil.example' }).exposed, {});
  assert.deepEqual(setup({ origin: 'http://discord.com' }).exposed, {});
  assert.ok(setup({ origin: 'https://ptb.discord.com' }).exposed.TunnelNative);
});

test('preload exposes exactly invoke/onEvent/onState', () => {
  const { exposed } = setup();
  assert.deepEqual(Object.keys(exposed), ['TunnelNative']);
  assert.deepEqual(Object.keys(exposed.TunnelNative).sort(), ['invoke', 'onEvent', 'onState']);
});

test('preload invoke returns the envelope and uses the tunnel:invoke channel', async () => {
  const { exposed, ipcRenderer } = setup();
  assert.deepEqual(await exposed.TunnelNative.invoke('setEnabled', { enabled: true }), { ok: true, result: { state: 'on' } });
  assert.deepEqual(ipcRenderer.invokes, [['tunnel:invoke', 'setEnabled', { enabled: true }]]);
});

test('preload invoke never rejects', async () => {
  const { exposed } = setup({ invoke: async () => { throw new Error('ipc gone'); } });
  const r = await exposed.TunnelNative.invoke('getStatus');
  assert.equal(r.ok, false); assert.equal(r.error.code, 'internal'); assert.equal(typeof r.error.message, 'string');
  const s = setup({ invoke: () => { throw new Error('sync'); } });
  assert.equal((await s.exposed.TunnelNative.invoke('getStatus')).error.code, 'internal');
});

test('preload onEvent passes { event, data } only, onState the state string', () => {
  const { exposed, ipcRenderer } = setup();
  const events = []; const states = [];
  assert.equal(exposed.TunnelNative.onEvent(m => events.push(m)), undefined);
  assert.equal(exposed.TunnelNative.onState(s => states.push(s)), undefined);
  const electronEvent = { sender: ipcRenderer, ports: [] };
  ipcRenderer.emit('tunnel:event', electronEvent, { event: 'status', data: { state: 'on' } });
  ipcRenderer.emit('tunnel:state', electronEvent, 'connected');
  assert.deepEqual(events, [{ event: 'status', data: { state: 'on' } }]);
  assert.deepEqual(states, ['connected']);
});

test('throwing callback does not break later deliveries', () => {
  const { exposed, ipcRenderer } = setup();
  let n = 0;
  exposed.TunnelNative.onState(() => { n++; throw new Error('cb'); });
  ipcRenderer.emit('tunnel:state', {}, 'connected');
  ipcRenderer.emit('tunnel:state', {}, 'disconnected');
  assert.equal(n, 2);
});
