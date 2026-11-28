'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { registerPreload } = require('../../src/main/preloadRegistration.js');

const OURS = 'C:\\p\\preload.js';

function fakeSession({ register = false, setPreloads = false, existing = [], throwOnRegister = false } = {}) {
  const ses = { registered: [], preloads: [...existing] };
  if (register) ses.registerPreloadScript = (s) => { if (throwOnRegister) throw new Error('nope'); ses.registered.push(s); return 'id'; };
  if (setPreloads) { ses.getPreloads = () => [...ses.preloads]; ses.setPreloads = (p) => { ses.preloads = p; }; }
  return ses;
}

function fakeElectron(opts = {}, { ready = true } = {}) {
  const app = new EventEmitter();
  app.ready = ready;
  app.isReady = () => app.ready;
  app.whenReady = () => new Promise(r => app.once('ready', r));
  const defaultSession = fakeSession(opts);
  class BrowserWindow { constructor(o) { this.options = o; } static getAllWindows() { return []; } }
  const electron = { app, BrowserWindow, ipcMain: { tag: 'ipc' } };
  const session = {};
  Object.defineProperty(session, 'defaultSession', { get() { if (!app.ready) throw new Error('not ready'); return defaultSession; } });
  electron.session = session;
  const moduleCache = { electron: { exports: electron } };
  return { app, session, preloadPath: OURS, electron, moduleCache, electronId: 'electron', defaultSession };
}

test('app already ready → registered synchronously, before registerPreload returns', () => {
  const f = fakeElectron({ register: true });
  const r = registerPreload(f);
  assert.equal(f.defaultSession.registered.length, 1);
  assert.equal(r, 'registerPreloadScript');
});

test('uses registerPreloadScript when available', async () => {
  const f = fakeElectron({ register: true, setPreloads: true });
  assert.equal(await registerPreload(f), 'registerPreloadScript');
  assert.deepEqual(f.defaultSession.registered[0], { type: 'frame', id: 'tunnel', filePath: OURS });
  assert.deepEqual(f.defaultSession.preloads, []);
});

test('falls back to setPreloads and keeps existing', async () => {
  const f = fakeElectron({ setPreloads: true, existing: ['discord.js'] });
  assert.equal(await registerPreload(f), 'setPreloads');
  assert.deepEqual(f.defaultSession.preloads, ['discord.js', OURS]);
});

test('registers on later sessions too', async () => {
  const f = fakeElectron({ register: true });
  await registerPreload(f);
  const later = fakeSession({ register: true });
  f.app.emit('session-created', later);
  assert.deepEqual(later.registered, [{ type: 'frame', id: 'tunnel', filePath: OURS }]);
  const old = fakeSession({ setPreloads: true, existing: ['a.js'] });
  f.app.emit('session-created', old);
  assert.deepEqual(old.preloads, ['a.js', OURS]);
});

test('not ready yet → waits for ready', async () => {
  const f = fakeElectron({ register: true }, { ready: false });
  const p = registerPreload(f);
  assert.equal(f.defaultSession.registered.length, 0);
  f.app.ready = true; f.app.emit('ready');
  assert.equal(await p, 'registerPreloadScript');
  assert.equal(f.defaultSession.registered.length, 1);
});

test('never throws', async () => {
  const f = fakeElectron({ register: true, throwOnRegister: true });
  assert.equal(await registerPreload(f), 'none');
  assert.equal(await registerPreload({}), 'none');
  const g = fakeElectron({ register: true });
  g.app.on = () => { throw new Error('x'); };
  assert.doesNotThrow(() => registerPreload(g));
});

test('wrap fallback swaps preload and passes original', () => {
  const f = fakeElectron({});
  assert.equal(registerPreload(f), 'browserWindowWrap');
  const wrapped = f.moduleCache.electron.exports;
  assert.notEqual(wrapped, f.electron);
  assert.equal(wrapped.ipcMain, f.electron.ipcMain);
  assert.equal(wrapped.app, f.electron.app);
  const w = new wrapped.BrowserWindow({ webPreferences: { preload: 'd.js', additionalArguments: ['--x'] } });
  assert.ok(w instanceof f.electron.BrowserWindow);
  assert.equal(w.options.webPreferences.preload, OURS);
  assert.deepEqual(w.options.webPreferences.additionalArguments, ['--x', '--tunnel-original-preload=d.js']);
  const plain = new wrapped.BrowserWindow({ width: 10 });
  assert.deepEqual(plain.options, { width: 10 });
  assert.equal(typeof wrapped.BrowserWindow.getAllWindows, 'function');
});

test('wrap fallback without a cache entry → none', () => {
  const f = fakeElectron({});
  f.moduleCache = {};
  assert.equal(registerPreload(f), 'none');
});
