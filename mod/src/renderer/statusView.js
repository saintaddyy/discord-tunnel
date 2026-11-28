'use strict';
// Maps (pipe connection state, StatusDto) to what the UI shows: a dot colour and an i18n key with params.

const DOTS = new Set(['green', 'yellow', 'red']);
const REASON_KEYS = new Set(['discordNotRunning', 'manualOff', 'noInternet', 'dnsProblem', 'noWorkingStrategy',
  'conflict', 'filesMissing', 'winwsExited', 'noStrategySelected', 'updateNeedsNewerTunnel']);

const isCount = (n) => Number.isFinite(n) && n >= 0;

function describeStatus(connState, status) {
  // 'connecting' is only the page's first moments, before the first getStatus answer (index.js never goes back
  // to it): neutral text, so "service not running" does not flash on every Discord start.
  if (connState === 'connecting') return { dot: 'grey', key: 'connecting', params: {} };
  if (connState !== 'connected') return { dot: 'grey', key: 'serviceNotRunning', params: {} };
  if (!status || typeof status !== 'object') return { dot: 'grey', key: 'connecting', params: {} };

  const dot = DOTS.has(status.health) ? status.health : 'grey';

  if (status.state === 'probing') {
    const p = status.probe || {};
    return { dot, key: 'probing', params: { done: isCount(p.done) ? p.done : 0, total: isCount(p.total) ? p.total : 0 } };
  }

  if (status.reason === 'ok') {
    if (status.state === 'on') {
      const ping = isCount(status.pingMs) ? Math.round(status.pingMs) : null;
      return ping === null
        ? { dot, key: 'onNoPing', params: { strategy: status.strategy || '' } }
        : { dot, key: 'on', params: { strategy: status.strategy || '', ping } };
    }
    if (status.state === 'starting') return { dot, key: 'starting', params: {} };
    return { dot, key: 'off', params: {} };
  }

  if (status.reason === 'conflict') {
    const names = (Array.isArray(status.conflicts) ? status.conflicts : [])
      .filter((c) => c && typeof c.name === 'string')
      .map((c) => c.name)
      .join(', ');
    return { dot, key: 'conflict', params: { names } };
  }

  if (REASON_KEYS.has(status.reason)) return { dot, key: status.reason, params: {} };
  return { dot, key: 'off', params: {} };
}

module.exports = { describeStatus };
