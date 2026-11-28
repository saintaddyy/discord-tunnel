'use strict';
const nodeCrypto = require('node:crypto');
const { loadProbeTargets } = require('../shared/protocol.js');

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };

/**
 * Runs probe checks through Chromium's network stack (Electron session.fetch), so they see what Discord sees (spec 7.1).
 * Electron never frees a session made by fromPartition, so strategy probes use one fresh in-memory partition per run
 * and health checks share one partition for the runner's lifetime; closeAllConnections() before every check forces
 * a new connection each time.
 *
 * Privacy: no check sends or keeps cookies (credentials: 'omit'), and the control sites (ya.ru, gstatic) are asked from
 * a partition of their own whose user agent has the "discord/x" and "Electron/x" tokens removed, so a third party that
 * is asked once a minute does not learn that the request comes from a Discord client.
 */
function createProbeRunner({ session, targets = loadProbeTargets(), randomUUID = nodeCrypto.randomUUID, now = Date.now }) {
  const byId = new Map((Array.isArray(targets) ? targets : []).map(t => [t.id, t]));
  const healthId = randomUUID();
  const healthSessions = { main: null, control: null };

  /** The session's user agent as a plain Chrome would send it; null when it cannot be read. */
  function plainUserAgent(ses) {
    try {
      const ua = typeof ses.getUserAgent === 'function' ? ses.getUserAgent() : null;
      if (typeof ua !== 'string' || ua === '') return null;
      const plain = ua.split(' ').filter(tok => !/^(discord[\w-]*|electron)\//i.test(tok)).join(' ');
      return plain === '' ? null : plain;
    } catch { return null; }
  }

  function openSession(prefix, id, control) {
    const ses = session.fromPartition(prefix + (control ? 'control-' : '') + id);
    if (control) {
      try {
        const ua = plainUserAgent(ses);
        if (ua && typeof ses.setUserAgent === 'function') ses.setUserAgent(ua);
      } catch (e) { log('probe user agent not changed', e && e.message); }
    }
    return ses;
  }

  /** One pair of sessions per run (made on first use): Discord's targets and the control sites never share one. */
  function sessionsFor(reuseSession) {
    const own = reuseSession === true ? healthSessions : { main: null, control: null };
    const prefix = reuseSession === true ? 'tunnel-health-' : 'tunnel-probe-';
    const id = reuseSession === true ? healthId : randomUUID();
    return (target) => {
      const key = target.isControl === true ? 'control' : 'main';
      if (!own[key]) own[key] = openSession(prefix, id, key === 'control');
      return own[key];
    };
  }

  async function check(ses, target, timeoutMs) {
    const result = { targetId: target.id, ok: false, latencyMs: null, bytes: 0, error: null };
    const controller = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; controller.abort(); }, Math.max(1, Number(timeoutMs) || 1));
    const minBytes = Number.isInteger(target.minBytes) && target.minBytes > 0 ? target.minBytes : 0;
    const counter = { bytes: 0 };
    try {
      try { await ses.closeAllConnections(); } catch (e) { log('closeAllConnections failed', e && e.message); }
      const started = now();
      const res = await ses.fetch(target.modUrl ?? target.url,
        { cache: 'no-store', redirect: 'follow', credentials: 'omit', signal: controller.signal });
      result.latencyMs = Math.max(0, Math.round(now() - started));
      if (target.kind === 'webSocketHello') {
        // Any HTTP answer from the gateway host means the TLS/HTTP path works; the body is irrelevant.
        try { if (res.body && typeof res.body.cancel === 'function') await res.body.cancel(); } catch { /* ignore */ }
        result.ok = true;
      } else {
        const body = res.body;
        if (body && typeof body.getReader === 'function') {
          // Count bytes as they arrive so a timeout in the middle still reports what came.
          const reader = body.getReader();
          try {
            for (;;) {
              const { done, value } = await reader.read();
              if (done) break;
              counter.bytes += value ? value.byteLength : 0;
              if (minBytes > 0 && counter.bytes >= minBytes) {
                // Never read a big download to the end.
                try { await reader.cancel(); } catch { /* ignore */ }
                break;
              }
            }
          } finally {
            result.bytes = counter.bytes;
          }
        }
        result.ok = res.status < 500 && result.bytes >= minBytes;
      }
      if (minBytes > 0) controller.abort(); // drop the rest of a big download
    } catch (e) {
      result.ok = false;
      result.bytes = counter.bytes;
      result.error = timedOut ? 'timeout' : String((e && e.name) || 'Error');
      if (timedOut) result.latencyMs = null;
    } finally {
      clearTimeout(timer);
    }
    return result;
  }

  return {
    async run(request) {
      const { probeId, targetIds, timeoutMs, reuseSession } = request && typeof request === 'object' ? request : {};
      const out = { probeId: typeof probeId === 'string' ? probeId : '', checks: [] };
      const wanted = (Array.isArray(targetIds) ? targetIds : []).map(id => byId.get(id)).filter(Boolean);
      if (wanted.length === 0) return out;
      const sessionOf = sessionsFor(reuseSession);
      for (const target of wanted) {
        let ses = null;
        try { ses = sessionOf(target); } catch (e) { log('probe session failed', e && e.message); }
        if (!ses) {
          out.checks.push({ targetId: target.id, ok: false, latencyMs: null, bytes: 0, error: 'SessionError' });
          continue;
        }
        try {
          out.checks.push(await check(ses, target, timeoutMs));
        } catch (e) {
          out.checks.push({ targetId: target.id, ok: false, latencyMs: null, bytes: 0, error: String((e && e.name) || 'Error') });
        }
      }
      return out;
    },
  };
}

module.exports = { createProbeRunner };
