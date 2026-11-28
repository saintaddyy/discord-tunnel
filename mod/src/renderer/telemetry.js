'use strict';
// Voice telemetry for failover. Sources, in order: a read-only lookup of Discord's RTC connection store, then the
// class prefix of the connection-status element. Visible text is never read (it is localized). If neither source
// gives a definite answer the report is "unknown", which the service treats as "voice trigger off".
const { logError } = require('./util.js');

const CONNECTING = new Set(['AWAITING_ENDPOINT', 'AUTHENTICATING', 'CONNECTING', 'RTC_CONNECTING', 'ICE_CHECKING', 'DTLS_CONNECTING']);

function mapRtcState(rtcState, channelId) {
  if (channelId === null || channelId === undefined) return { state: 'none', inCall: false };
  let state = 'unknown';
  if (rtcState === 'RTC_CONNECTED') state = 'connected';
  else if (rtcState === 'NO_ROUTE') state = 'noRoute';
  else if (rtcState === 'RTC_DISCONNECTED' || rtcState === 'DISCONNECTED') state = 'disconnected';
  else if (CONNECTING.has(rtcState)) state = 'connecting';
  return { state, inCall: true };
}

/** A finite number ≥ 0 → rounded integer; anything else → null (the pipe's strict JSON refuses fractions). */
function toPing(v) {
  return typeof v === 'number' && Number.isFinite(v) && v >= 0 ? Math.round(v) : null;
}

function isRtcStore(x) {
  return !!x && (typeof x === 'object' || typeof x === 'function')
    && typeof x.getState === 'function' && typeof x.getChannelId === 'function'
    && (typeof x.getLastPing === 'function' || typeof x.getPings === 'function');
}

function lastPingOf(store) {
  if (typeof store.getLastPing === 'function') return toPing(store.getLastPing());
  const pings = store.getPings();
  if (!Array.isArray(pings) || pings.length === 0) return null;
  const last = pings[pings.length - 1];
  return toPing(last && typeof last === 'object' ? last.value : last);
}

const MAX_EXPORT_KEYS = 32;
const REQUIRES = new WeakMap(); // webpack chunk array → { req }

/**
 * Read-only lookup of Discord's RTC connection store through webpack's module cache.
 * Returns a thin wrapper (never the store itself, never assigns to anything found), or null.
 */
function findRtcStore(window) {
  try {
    const chunk = window && window.webpackChunkdiscord_app;
    if (!chunk || typeof chunk.push !== 'function') return null;
    // One empty chunk per page is enough to be handed webpack's require; later lookups reuse it. (If webpack's
    // runtime has not started yet, it calls the callback when it does.)
    let holder = REQUIRES.get(chunk);
    if (!holder) {
      holder = { req: null };
      REQUIRES.set(chunk, holder);
      const h = holder;
      chunk.push([[Symbol('tunnel')], {}, (r) => { h.req = r; }]);
    }
    const cache = holder.req && holder.req.c;
    if (!cache || typeof cache !== 'object') return null;
    for (const id of Object.keys(cache)) {
      let found = null;
      try {
        const exp = cache[id] && cache[id].exports;
        if (!exp || (typeof exp !== 'object' && typeof exp !== 'function')) continue;
        if (exp === window || exp === window.document) continue;
        if (isRtcStore(exp)) found = exp;
        else if (typeof exp === 'object') {
          // Discord's bundler renames exports (default, Z, ZP, A, Ay, … — it changes between builds), so every
          // export of the module is looked at, capped, each read on its own: a getter that throws skips one key.
          let n = 0;
          for (const key of Object.keys(exp)) {
            if (++n > MAX_EXPORT_KEYS) break;
            let cand = null;
            try { cand = exp[key]; } catch { continue; }
            if (isRtcStore(cand)) { found = cand; break; }
          }
        }
      } catch { continue; }
      if (found) {
        const store = found;
        return {
          getState: () => store.getState(),
          getChannelId: () => store.getChannelId(),
          getLastPing: () => lastPingOf(store),
        };
      }
    }
    return null;
  } catch {
    return null;
  }
}

/** State from the connection-status element's class prefixes, or null when there is no such element. */
function readDomState(document) {
  try {
    const el = document.querySelector('[class*="rtcConnectionStatus"]');
    if (!el) return null;
    for (const c of el.classList) {
      if (c.startsWith('rtcConnectionStatusConnected')) return { state: 'connected', inCall: true };
      if (c.startsWith('rtcConnectionStatusConnecting')) return { state: 'connecting', inCall: true };
      if (c.startsWith('rtcConnectionStatusError')) return { state: 'noRoute', inCall: true };
    }
    return { state: 'unknown', inCall: true };
  } catch {
    return null;
  }
}

const RELOOKUP_MS = 60000;

function createVoiceTelemetry({ window, document, report, setInterval, clearInterval, intervalMs = 5000, now = () => Date.now() }) {
  let store = null;
  let lastLookup = -Infinity;
  let timer = null;
  let last = '';

  function sample() {
    if (!store && now() - lastLookup >= RELOOKUP_MS) {
      lastLookup = now();
      store = findRtcStore(window);
    }
    if (store) {
      try {
        const m = mapRtcState(store.getState(), store.getChannelId());
        let pingMs = null;
        try { pingMs = m.inCall ? toPing(store.getLastPing()) : null; } catch { pingMs = null; }
        return { state: m.state, inCall: m.inCall, pingMs, source: 'store' };
      } catch {
        // the store changed shape this tick: fall through to the DOM
      }
    }
    const dom = readDomState(document);
    if (dom) return { state: dom.state, inCall: dom.inCall, pingMs: null, source: 'dom' };
    return { state: 'unknown', inCall: false, pingMs: null, source: 'none' };
  }

  function tick() {
    try {
      const v = sample();
      const key = JSON.stringify(v);
      if (key === last && !v.inCall) return;
      last = key;
      const r = report(v);
      if (r && typeof r.then === 'function') r.then(undefined, logError);
    } catch (e) {
      logError(e);
    }
  }

  return {
    start() {
      if (timer !== null) return;
      tick();
      timer = setInterval(tick, intervalMs);
    },
    stop() {
      if (timer !== null) clearInterval(timer);
      timer = null;
    },
  };
}

module.exports = { mapRtcState, findRtcStore, readDomState, createVoiceTelemetry };
