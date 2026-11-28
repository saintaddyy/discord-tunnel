'use strict';
// User actions → window.TunnelNative.invoke. The bridge always resolves with an envelope
// ({ ok: true, result } | { ok: false, error: { code, message } }); a throw/rejection anyway is treated as "internal".
// Command names and error codes are literal strings: the renderer never requires the main-process protocol module.

const KNOWN_ERRORS = new Set(['badRequest', 'unknownCommand', 'unknownStrategy', 'rateLimited', 'busy', 'callActive',
  'notAvailable', 'conflict', 'discordNotRunning', 'internal', 'notAllowed', 'notConnected']);

const INTERNAL = { ok: false, error: { code: 'internal', message: 'invoke failed' } };

function isStatus(x) {
  return !!x && typeof x === 'object' && typeof x.state === 'string' && Array.isArray(x.strategies);
}

function createActions({ native, store, confirm, toast, t }) {
  let inFlight = 0;

  async function call(cmd, args, { silentCodes = [] } = {}) {
    inFlight++;
    store.set({ busy: true });
    let r;
    try {
      r = await (args === undefined ? native.invoke(cmd) : native.invoke(cmd, args));
    } catch {
      r = INTERNAL;
    } finally {
      inFlight--;
      if (inFlight === 0) store.set({ busy: false });
    }
    if (!r || typeof r !== 'object' || typeof r.ok !== 'boolean') r = INTERNAL;
    if (r.ok) {
      if (isStatus(r.result)) store.set({ status: r.result, conn: 'connected' });
      return r;
    }
    const code = r.error && typeof r.error.code === 'string' ? r.error.code : 'internal';
    if (code === 'notConnected') store.set({ conn: 'disconnected' });
    if (!silentCodes.includes(code)) say(t('err_' + (KNOWN_ERRORS.has(code) ? code : 'unknown')), 'error');
    return { ok: false, error: { code, message: r.error && r.error.message } };
  }

  function say(msg, kind) {
    try { toast(msg, kind); } catch { /* toast must never break an action */ }
  }

  async function ask(msg) {
    try { return (await confirm(msg)) === true; } catch { return false; }
  }

  const status = () => store.get().status;

  return {
    async toggle() {
      const s = status();
      await call('setEnabled', { enabled: !(s && s.enabled === true) });
    },
    async select(id) {
      await call('selectStrategy', { strategyId: String(id) });
    },
    async auto() {
      const r = await call('startProbe', { confirmDuringCall: false }, { silentCodes: ['callActive'] });
      if (r.ok || r.error.code !== 'callActive') return;
      if (await ask(t('autoConfirmDuringCall'))) await call('startProbe', { confirmDuringCall: true });
    },
    async setFailover(b) {
      await call('setSetting', { key: 'failover', value: b === true });
    },
    async setUpdateMode(m) {
      await call('setSetting', { key: 'updateMode', value: m === 'auto' ? 'auto' : 'offer' });
    },
    async checkUpdate() {
      await call('checkUpdate');
    },
    async installUpdate() {
      await call('installUpdate');
    },
    async diagnostics() {
      const r = await call('buildDiagnostics');
      if (r.ok) say(t('diagnosticsSaved'));
    },
    async stopConflict(id) {
      await call('stopConflict', { conflictId: String(id) });
    },
  };
}

module.exports = { createActions };
