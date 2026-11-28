'use strict';
// Renderer entry (bundled to dist/renderer.js, injected by main with executeJavaScript on dom-ready).
// Talks to main only through window.TunnelNative (plan index, "Renderer bridge contract").
const { createStore } = require('./store.js');
const { createI18n } = require('./i18n/index.js');
const { createActions } = require('./actions.js');
const { createMounter } = require('./mount.js');
const { createVoiceTelemetry } = require('./telemetry.js');
const { mountPlate } = require('./components/plate.js');
const { mountShield } = require('./components/shield.js');
const { mountFloating } = require('./components/floating.js');
const { createToaster, createConfirm } = require('./components/dialogs.js');
const { safe, logError } = require('./util.js');

const CONN_STATES = new Set(['connecting', 'connected', 'disconnected']);

function boot({ window, document }) {
  try {
    if (!window || !document) return null;
    if (window.__tunnelUi) return window.__tunnelUi;
    const native = window.TunnelNative;
    if (!native || typeof native.invoke !== 'function') return null;
    const pathname = (window.location && window.location.pathname) || '';
    if (pathname.startsWith('/popout') || pathname.startsWith('/overlay')) return null;

    const getLang = () => (document.documentElement && document.documentElement.lang) || '';
    const { t } = createI18n(getLang);
    const store = createStore({ locale: getLang() });
    const toast = createToaster(document, window);
    const confirm = createConfirm(document, t);
    const actions = createActions({ native, store, confirm, toast, t });
    const ctx = { document, window, store, actions, t, ui: {} };

    const mounter = createMounter({
      document, window,
      mountPlate: (container, before) => mountPlate(container, before, ctx),
      mountShield: (container) => mountShield(container, ctx),
      mountFloating: () => mountFloating(document, ctx),
      onTick: () => {
        const lang = getLang();
        if (lang !== store.get().locale) store.set({ locale: lang });
      },
    });

    const telemetry = createVoiceTelemetry({
      window, document,
      setInterval: (fn, ms) => window.setInterval(fn, ms),
      clearInterval: (id) => window.clearInterval(id),
      report: (v) => native.invoke('reportVoice', v),
    });

    let stopped = false;
    async function refresh() {
      let r;
      try { r = await native.invoke('getStatus'); } catch { r = null; }
      if (stopped) return;
      if (r && r.ok === true && r.result && typeof r.result === 'object') store.set({ conn: 'connected', status: r.result });
      else if (r && r.ok === false && r.error && r.error.code === 'notConnected') store.set({ conn: 'disconnected' });
      // Any other failure of the very first request (timeout, refused): do not sit on "connecting" forever.
      else if (store.get().conn === 'connecting') store.set({ conn: 'disconnected' });
    }

    const ui = {
      store, actions, ctx,
      stop() {
        stopped = true;
        try { mounter.stop(); } catch (e) { logError(e); }
        try { telemetry.stop(); } catch (e) { logError(e); }
        try { if (ctx.ui.popout) ctx.ui.popout.destroy(); } catch (e) { logError(e); }
        if (window.__tunnelUi === ui) delete window.__tunnelUi;
      },
    };
    window.__tunnelUi = ui;

    if (typeof native.onEvent === 'function') {
      native.onEvent(safe((msg) => {
        if (stopped || !msg || msg.event !== 'status' || !msg.data || typeof msg.data !== 'object') return;
        store.set({ status: msg.data, conn: 'connected' });
      }));
    }
    if (typeof native.onState === 'function') {
      native.onState(safe((state) => {
        if (stopped || !CONN_STATES.has(state)) return;
        // The pipe client passes through 'connecting' on every retry while the service is down. Showing that would
        // make the panel blink between "connecting" and "service not running", so only the two definite states count.
        if (state === 'connecting') return;
        if (state === 'connected') {
          // "Connected" is shown once the service has answered (refresh sets it together with the status): a pipe
          // that opens and is dropped again right away must not flip the panel back and forth.
          if (store.get().conn !== 'connected') refresh();
          return;
        }
        store.set({ conn: 'disconnected' });
      }));
    }

    mounter.start();
    telemetry.start();
    refresh();
    return ui;
  } catch (e) {
    logError(e);
    return null;
  }
}

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  // eslint-disable-next-line no-undef
  boot({ window, document });
}

module.exports = { boot };
