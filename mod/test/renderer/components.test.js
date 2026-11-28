'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { jsdom, goldenStatus } = require('./helpers.js');
const { createStore } = require('../../src/renderer/store.js');
const { createActions } = require('../../src/renderer/actions.js');
const { createI18n } = require('../../src/renderer/i18n/index.js');
const { mountPlate } = require('../../src/renderer/components/plate.js');
const { mountShield } = require('../../src/renderer/components/shield.js');
const { mountPopout, togglePopout } = require('../../src/renderer/components/popout.js');
const { mountFloating } = require('../../src/renderer/components/floating.js');
const en = require('../../src/renderer/i18n/en.js');

const flush = () => new Promise((r) => setImmediate(r));

/** Fake bridge: replies come from `responder(cmd, args)` (default: ok + current status). */
function fakeNative(responder) {
  const calls = [];
  return {
    calls,
    invoke(cmd, args) {
      calls.push(args === undefined ? [cmd] : [cmd, args]);
      return Promise.resolve(responder ? responder(cmd, args, calls.length) : { ok: true, result: goldenStatus() });
    },
  };
}

function setup({ status = goldenStatus(), conn = 'connected', responder, confirmAnswer = true, file = 'voice-panel.html' } = {}) {
  const { window, document } = jsdom(file);
  const store = createStore();
  store.set({ conn, status });
  const i18n = createI18n(() => document.documentElement.lang);
  const native = fakeNative(responder);
  const toasts = [];
  const confirms = [];
  const confirm = (msg) => { confirms.push(msg); return Promise.resolve(confirmAnswer); };
  const toast = (msg) => toasts.push(msg);
  const actions = createActions({ native, store, confirm, toast, t: i18n.t });
  const ctx = { document, window, store, actions, t: i18n.t, ui: {} };
  document.documentElement.lang = 'en-US';
  return { window, document, store, native, toasts, confirms, actions, ctx };
}

// ---- actions ----

test('toggle sends setEnabled with inverse of status.enabled', async () => {
  const s = setup();
  await s.actions.toggle();
  assert.deepEqual(s.native.calls, [['setEnabled', { enabled: false }]]);
  s.store.set({ status: { ...goldenStatus(), enabled: false } });
  await s.actions.toggle();
  assert.deepEqual(s.native.calls[1], ['setEnabled', { enabled: true }]);
});

test('selecting a strategy sends selectStrategy by id', async () => {
  const s = setup();
  await s.actions.select('general (ALT3)');
  assert.deepEqual(s.native.calls, [['selectStrategy', { strategyId: 'general (ALT3)' }]]);
});

test('Auto outside a call sends startProbe without confirm', async () => {
  const s = setup();
  await s.actions.auto();
  assert.deepEqual(s.native.calls, [['startProbe', { confirmDuringCall: false }]]);
  assert.equal(s.confirms.length, 0);
});

test('Auto during call asks, then retries with confirmDuringCall', async () => {
  const s = setup({ responder: (cmd, args, n) => (n === 1
    ? { ok: false, error: { code: 'callActive', message: 'in a call' } }
    : { ok: true, result: goldenStatus() }) });
  await s.actions.auto();
  assert.deepEqual(s.confirms, [en.autoConfirmDuringCall]);
  assert.deepEqual(s.native.calls, [['startProbe', { confirmDuringCall: false }], ['startProbe', { confirmDuringCall: true }]]);
  assert.deepEqual(s.toasts, []);
});

test('Auto during call, user declines → no second call', async () => {
  const s = setup({ confirmAnswer: false, responder: () => ({ ok: false, error: { code: 'callActive', message: 'x' } }) });
  await s.actions.auto();
  assert.equal(s.native.calls.length, 1);
  assert.deepEqual(s.toasts, []);
});

test('error envelope → toast err_<code>, unknown code → err_unknown, a rejecting invoke → err_internal', async () => {
  let reply;
  const s = setup({ responder: () => reply });
  reply = { ok: false, error: { code: 'rateLimited', message: 'x' } };
  await s.actions.select('general');
  reply = { ok: false, error: { code: 'brandNewCode', message: 'x' } };
  await s.actions.select('general');
  reply = Promise.reject(new Error('ipc died'));
  await s.actions.select('general');
  reply = undefined;
  await s.actions.select('general');
  assert.deepEqual(s.toasts, [en.err_rateLimited, en.err_unknown, en.err_internal, en.err_internal]);
});

test('a throwing invoke → err_internal, never throws', async () => {
  const s = setup();
  s.actions = createActions({ native: { invoke() { throw new Error('sync'); } }, store: s.store,
    confirm: async () => true, toast: (m) => s.toasts.push(m), t: s.ctx.t });
  await assert.doesNotReject(s.actions.toggle());
  assert.deepEqual(s.toasts, [en.err_internal]);
});

test('ok envelope with a StatusDto result updates the store', async () => {
  const next = { ...goldenStatus(), strategy: 'general', enabled: false };
  const s = setup({ responder: () => ({ ok: true, result: next }) });
  await s.actions.select('general');
  assert.equal(s.store.get().status.strategy, 'general');
  assert.equal(s.store.get().busy, false);
});

test('notConnected marks the store disconnected', async () => {
  const s = setup({ responder: () => ({ ok: false, error: { code: 'notConnected', message: 'x' } }) });
  await s.actions.toggle();
  assert.equal(s.store.get().conn, 'disconnected');
  assert.deepEqual(s.toasts, [en.err_notConnected]);
});

test('settings, updates, conflicts and diagnostics send the right commands', async () => {
  const s = setup({ responder: (cmd) => (cmd === 'buildDiagnostics'
    ? { ok: true, result: { desktopPath: 'C:\\Users\\x\\Desktop\\d.zip' } }
    : { ok: true, result: goldenStatus() }) });
  await s.actions.setFailover(false);
  await s.actions.setUpdateMode('auto');
  await s.actions.checkUpdate();
  await s.actions.installUpdate();
  await s.actions.stopConflict('service:GoodbyeDPI');
  const before = s.store.get().status;
  await s.actions.diagnostics();
  assert.deepEqual(s.native.calls, [
    ['setSetting', { key: 'failover', value: false }],
    ['setSetting', { key: 'updateMode', value: 'auto' }],
    ['checkUpdate'], ['installUpdate'],
    ['stopConflict', { conflictId: 'service:GoodbyeDPI' }],
    ['buildDiagnostics'],
  ]);
  assert.equal(s.store.get().status, before, 'diagnostics result is not a status');
  assert.deepEqual(s.toasts, [en.diagnosticsSaved]);
});

test('install refused during a call → err_callActive toast', async () => {
  const s = setup({ responder: () => ({ ok: false, error: { code: 'callActive', message: 'x' } }) });
  await s.actions.installUpdate();
  assert.deepEqual(s.toasts, [en.err_callActive]);
  assert.equal(s.confirms.length, 0);
});

// ---- components ----

function plateIn(s) {
  const panel = s.document.querySelector('[class*="wrapper_e131a9"]');
  const before = panel.querySelector('[class*="actionButtons_"]');
  return mountPlate(panel, before, s.ctx);
}

test('plate: switch, strategy select with Auto first, dot and ping', () => {
  const s = setup();
  const h = plateIn(s);
  const el = h.el;
  assert.ok(el.nextElementSibling.className.startsWith('actionButtons_'));
  const sw = el.querySelector('[role="switch"]');
  assert.equal(sw.getAttribute('aria-checked'), 'true');
  const opts = [...el.querySelectorAll('select option')];
  assert.equal(opts[0].textContent, en.auto);
  assert.equal(el.querySelector('select').value, 'general (ALT3)');
  assert.match(el.querySelector('.tunnel-ping').textContent, /48/);
  assert.equal(el.querySelector('.tunnel-dot').dataset.dot, 'yellow');
  h.destroy();
  assert.equal(el.isConnected, false);
});

test('unsupported strategies are disabled options', () => {
  const s = setup();
  const el = plateIn(s).el;
  const alt5 = [...el.querySelectorAll('option')].find((o) => o.value === 'general (ALT5)');
  assert.equal(alt5.disabled, true);
  const alt3 = [...el.querySelectorAll('option')].find((o) => o.value === 'general (ALT3)');
  assert.equal(alt3.disabled, false);
});

test('plate: toggle click and select change call actions; Auto option calls auto()', async () => {
  const s = setup();
  const el = plateIn(s).el;
  el.querySelector('[role="switch"]').click();
  await flush();
  const sel = el.querySelector('select');
  sel.value = 'general';
  sel.dispatchEvent(new s.window.Event('change'));
  await flush();
  sel.value = '__auto__';
  sel.dispatchEvent(new s.window.Event('change'));
  await flush();
  assert.deepEqual(s.native.calls.map((c) => c[0]), ['setEnabled', 'selectStrategy', 'startProbe']);
  assert.deepEqual(s.native.calls[1][1], { strategyId: 'general' });
});

test('plate follows store updates', () => {
  const s = setup();
  const el = plateIn(s).el;
  s.store.set({ status: { ...goldenStatus(), enabled: false, pingMs: 99, health: 'green' } });
  assert.equal(el.querySelector('[role="switch"]').getAttribute('aria-checked'), 'false');
  assert.match(el.querySelector('.tunnel-ping').textContent, /99/);
  assert.equal(el.querySelector('.tunnel-dot').dataset.dot, 'green');
});

test('shield colour follows status dot', () => {
  const s = setup();
  const buttons = s.document.querySelector('[class*="buttons_"]');
  const h = mountShield(buttons, s.ctx);
  assert.equal(buttons.firstElementChild, h.el);
  assert.equal(h.el.getAttribute('aria-label'), en.title);
  assert.equal(h.el.dataset.dot, 'yellow');
  s.store.set({ status: { ...goldenStatus(), health: 'red' } });
  assert.equal(h.el.dataset.dot, 'red');
  s.store.set({ conn: 'disconnected' });
  assert.equal(h.el.dataset.dot, 'grey');
  h.destroy();
  assert.equal(h.el.isConnected, false);
});

test('shield click toggles the popout', () => {
  const s = setup();
  const h = mountShield(s.document.querySelector('[class*="buttons_"]'), s.ctx);
  h.el.click();
  assert.equal(s.document.querySelectorAll('.tunnel-popout').length, 1);
  h.el.click();
  assert.equal(s.document.querySelectorAll('.tunnel-popout').length, 0);
});

test('popout: toggle, strategy list with last result, auto progress, failover, update, diagnostics', async () => {
  const s = setup();
  const anchor = s.document.querySelector('[class*="buttons_"]');
  const p = mountPopout(anchor, s.ctx);
  const el = p.el;
  assert.equal(el.querySelector('[role="switch"][data-role="enabled"]').getAttribute('aria-checked'), 'true');
  const rows = [...el.querySelectorAll('.tunnel-strategy')];
  assert.equal(rows.length, 3);
  assert.match(rows[0].textContent, /3\/5 · 310 ms/);
  assert.match(rows[1].textContent, /5\/5 · 180 ms/);
  assert.equal(rows[1].getAttribute('aria-checked'), 'true');
  assert.match(rows[2].textContent, new RegExp(en.unsupported));
  assert.equal(rows[2].disabled, true);
  assert.match(el.querySelector('[data-role="auto"]').textContent, /2\/21/);
  assert.equal(el.querySelector('[role="switch"][data-role="failover"]').getAttribute('aria-checked'), 'true');
  assert.match(el.textContent, /1\.10\.5/);
  assert.ok(el.querySelector('[data-role="install"]'));

  assert.ok(rows.every((r) => r.disabled), 'no switching while a probe runs');
  s.store.set({ status: { ...goldenStatus(), state: 'on', probe: { running: false, done: 21, total: 21 } } });
  el.querySelector('.tunnel-strategy[data-id="general"]').click(); await flush();
  el.querySelector('[data-role="failover"]').click(); await flush();
  el.querySelector('[data-role="install"]').click(); await flush();
  el.querySelector('[data-role="diagnostics"]').click(); await flush();
  const mode = el.querySelector('select[data-role="updateMode"]');
  mode.value = 'auto';
  mode.dispatchEvent(new s.window.Event('change')); await flush();
  assert.deepEqual(s.native.calls, [
    ['selectStrategy', { strategyId: 'general' }],
    ['setSetting', { key: 'failover', value: false }],
    ['installUpdate'],
    ['buildDiagnostics'],
    ['setSetting', { key: 'updateMode', value: 'auto' }],
  ]);
  p.destroy();
});

test('popout: no install button in auto mode or without an available update', () => {
  const s = setup({ status: { ...goldenStatus(), settings: { autoOn: true, failover: true, updateMode: 'auto' } } });
  const p = mountPopout(s.document.body, s.ctx);
  assert.equal(p.el.querySelector('[data-role="install"]'), null);
  s.store.set({ status: { ...goldenStatus(), update: { state: 'notApproved', availableVersion: '1.11.0' } } });
  assert.equal(p.el.querySelector('[data-role="install"]'), null);
  assert.ok(p.el.textContent.includes(en.updateNotApproved.replace('{version}', '1.11.0')));
  p.destroy();
});

test('popout: updates not configured shows the notice and neither Check, Install nor the mode list', () => {
  const s = setup({ status: { ...goldenStatus(), update: { state: 'notConfigured' } } });
  const p = mountPopout(s.document.body, s.ctx);
  const part = p.el.querySelector('.tunnel-part--update');
  assert.equal(part.querySelector('[data-role="updateNotConfigured"]').textContent, en.update_notConfigured);
  assert.ok(part.textContent.includes(en.zapretVersion.replace('{version}', '1.10.4')));
  for (const role of ['checkUpdate', 'install', 'updateMode']) assert.equal(part.querySelector(`[data-role="${role}"]`), null, role);
  // back to a configured build's status: the controls return
  s.store.set({ status: goldenStatus() });
  assert.ok(part.querySelector('[data-role="checkUpdate"]'));
  assert.ok(part.querySelector('select[data-role="updateMode"]'));
  assert.equal(part.querySelector('[data-role="updateNotConfigured"]'), null);
  p.destroy();
});

test('popout shows Stop it per conflict and sends stopConflict id', async () => {
  const s = setup();
  const p = mountPopout(s.document.body, s.ctx);
  const btns = [...p.el.querySelectorAll('[data-role="stopConflict"]')];
  assert.equal(btns.length, 1);
  assert.equal(btns[0].textContent, en.stopIt);
  btns[0].click(); await flush();
  assert.deepEqual(s.native.calls, [['stopConflict', { conflictId: 'process:winws.exe:1234' }]]);
  p.destroy();
});

test('popout closes on Escape and on outside click, not on inside click', () => {
  const s = setup();
  const anchor = s.document.querySelector('[class*="buttons_"]');
  togglePopout(anchor, s.ctx);
  const pop = () => s.document.querySelector('.tunnel-popout');
  pop().dispatchEvent(new s.window.MouseEvent('mousedown', { bubbles: true }));
  assert.ok(pop());
  s.document.dispatchEvent(new s.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
  assert.equal(pop(), null);
  togglePopout(anchor, s.ctx);
  s.document.querySelector('#app-mount').dispatchEvent(new s.window.MouseEvent('mousedown', { bubbles: true }));
  assert.equal(pop(), null);
});

test('popout re-renders text when the language changes', () => {
  const s = setup();
  const p = mountPopout(s.document.body, s.ctx);
  assert.ok(p.el.textContent.includes(en.diagnostics));
  s.document.documentElement.lang = 'ru';
  s.store.set({ locale: 'ru' });
  assert.ok(p.el.textContent.includes('Диагностика'));
  p.destroy();
});

test('render with status null (service down) shows serviceNotRunning text and no controls throw', async () => {
  const s = setup({ status: null, conn: 'disconnected', responder: () => ({ ok: false, error: { code: 'notConnected', message: 'x' } }) });
  const plate = plateIn(s);
  const shield = mountShield(s.document.querySelector('[class*="buttons_"]'), s.ctx);
  const pop = mountPopout(s.document.body, s.ctx);
  assert.ok(pop.el.textContent.includes(en.serviceNotRunning));
  assert.ok(plate.el.textContent.length > 0);
  for (const b of [...plate.el.querySelectorAll('button, select'), ...pop.el.querySelectorAll('button, select')]) {
    assert.doesNotThrow(() => b.click());
  }
  await flush();
  assert.equal(shield.el.dataset.dot, 'grey');
  const pop2 = mountPopout(s.document.body, s.ctx); // the plate shield click above replaced the first popout
  assert.equal(pop2.el.querySelector('.tunnel-strategy'), null);
  s.store.set({ conn: 'connected', status: goldenStatus() });
  assert.ok(pop2.el.querySelector('.tunnel-strategy'), 'popout fills in once the service is back');
  pop2.destroy();
});

test('floating button is fixed bottom-left and opens the popout', () => {
  const s = setup({ file: 'no-user-area.html' });
  const h = mountFloating(s.document, s.ctx);
  assert.ok(h.el.classList.contains('tunnel-floating'));
  assert.equal(h.el.parentElement, s.document.body);
  h.el.click();
  assert.equal(s.document.querySelectorAll('.tunnel-popout').length, 1);
  h.destroy();
  assert.equal(s.document.querySelectorAll('.tunnel-popout, .tunnel-floating').length, 0, 'popout anchored to it closes too');
});

test('a throwing store subscriber does not stop others', () => {
  const store = createStore();
  const seen = [];
  const warn = console.warn; console.warn = () => {};
  store.subscribe(() => { throw new Error('x'); });
  store.subscribe((st) => seen.push(st.conn));
  store.set({ conn: 'connected' });
  console.warn = warn;
  assert.deepEqual(seen, ['connected']);
});

// ---- styles ----

test('styles: tunnel- prefixed classes, Discord variables, no url( or @import', () => {
  const css = fs.readFileSync(path.join(__dirname, '..', '..', 'src', 'renderer', 'styles.css'), 'utf8');
  assert.ok(!css.includes('url('));
  assert.ok(!/@import/i.test(css));
  const noComments = css.replace(/\/\*[\s\S]*?\*\//g, '');
  for (const m of noComments.matchAll(/\.(-?[_a-zA-Z][\w-]*)/g)) {
    if (/^\d/.test(m[1])) continue;
    assert.ok(m[1].startsWith('tunnel-') || m[1].startsWith('theme-'), 'class not prefixed: ' + m[1]);
  }
  for (const v of ['--background-floating', '--text-normal', '--brand-500', '--status-positive', '--font-primary']) {
    assert.ok(css.includes(v), v);
  }
  // colour literals only as fallbacks inside var()
  const stripped = noComments.replace(/var\([^()]*(\([^()]*\)[^()]*)*\)/g, 'VAR');
  assert.ok(!/#[0-9a-fA-F]{3,8}\b|rgba?\(/.test(stripped), 'raw colour outside var(): ' + (stripped.match(/#[0-9a-fA-F]{3,8}\b|rgba?\([^)]*\)/) || [])[0]);
});

test('components never use network APIs', () => {
  const dir = path.join(__dirname, '..', '..', 'src', 'renderer');
  const files = [];
  const walk = (d) => { for (const f of fs.readdirSync(d, { withFileTypes: true })) {
    if (f.isDirectory()) { if (f.name !== 'preview') walk(path.join(d, f.name)); } else if (f.name.endsWith('.js')) files.push(path.join(d, f.name));
  } };
  walk(dir);
  for (const f of files) {
    const src = fs.readFileSync(f, 'utf8');
    for (const bad of ['fetch(', 'XMLHttpRequest', 'WebSocket', 'EventSource', 'protocol.js', 'innerHTML']) {
      assert.ok(!src.includes(bad), `${path.basename(f)} uses ${bad}`);
    }
  }
});

test('before the first answer (conn connecting) plate, shield and popout say "connecting", not "service not running"', () => {
  const s = setup({ status: null, conn: 'connecting' });
  const plate = plateIn(s);
  const shield = mountShield(s.document.querySelector('[class*="buttons_"]'), s.ctx);
  const pop = mountPopout(s.document.body, s.ctx);
  assert.equal(plate.el.querySelector('.tunnel-plate-message').textContent, en.connectingShort);
  assert.ok(pop.el.textContent.includes(en.connecting));
  for (const el of [plate.el, shield.el, pop.el]) assert.ok(!el.textContent.includes(en.serviceDownShort) && !el.title.includes('Repair'));
  assert.equal(shield.el.dataset.dot, 'grey');
  pop.destroy();
});

test('plate: a refused selection puts the dropdown back on the active strategy', async () => {
  const s = setup({ responder: () => ({ ok: false, error: { code: 'rateLimited', message: 'x' } }) });
  const sel = plateIn(s).el.querySelector('select');
  assert.equal(sel.value, 'general (ALT3)');
  sel.value = 'general';
  sel.dispatchEvent(new s.window.Event('change'));
  await flush(); await flush();
  assert.equal(sel.value, 'general (ALT3)');
  assert.equal(s.toasts.length, 1);
});

test('popout closes when focus moves to something of Discord, stays for focus inside it or on its anchor', () => {
  const s = setup();
  const anchor = s.document.querySelector('[class*="buttons_"]');
  const outside = s.document.createElement('input');
  s.document.querySelector('#app-mount').append(outside);
  const pop = () => s.document.querySelector('.tunnel-popout');
  togglePopout(anchor, s.ctx);
  pop().querySelector('button').focus();
  assert.ok(pop(), 'focus inside keeps it open');
  anchor.dispatchEvent(new s.window.FocusEvent('focusin', { bubbles: true }));
  assert.ok(pop(), 'focus on the anchor keeps it open');
  outside.focus();
  assert.equal(pop(), null);
  outside.blur(); outside.focus(); // listener is gone: nothing throws, nothing reopens
  assert.equal(pop(), null);
});
