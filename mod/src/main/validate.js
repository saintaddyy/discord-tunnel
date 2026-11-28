'use strict';
const { VOICE_STATES } = require('../shared/protocol.js');

const VOICE = new Set(Object.values(VOICE_STATES));
const SOURCES = new Set(['store', 'dom', 'none']);

const isPlain = (v) => v !== null && typeof v === 'object' && !Array.isArray(v) && Object.getPrototypeOf(v) === Object.prototype;
const hasExactKeys = (o, keys) => {
  const own = Object.keys(o);
  return own.length === keys.length && keys.every(k => Object.prototype.hasOwnProperty.call(o, k));
};
const shortString = (v) => typeof v === 'string' && v.length > 0 && v.length <= 128;

const SHAPES = {
  setEnabled: a => hasExactKeys(a, ['enabled']) && typeof a.enabled === 'boolean',
  selectStrategy: a => hasExactKeys(a, ['strategyId']) && shortString(a.strategyId),
  startProbe: a => hasExactKeys(a, ['confirmDuringCall']) && typeof a.confirmDuringCall === 'boolean',
  setSetting: a => {
    if (!hasExactKeys(a, ['key', 'value'])) return false;
    if (a.key === 'autoOn' || a.key === 'failover') return typeof a.value === 'boolean';
    if (a.key === 'updateMode') return a.value === 'offer' || a.value === 'auto';
    return false;
  },
  stopConflict: a => hasExactKeys(a, ['conflictId']) && shortString(a.conflictId) && /^(service|process):/.test(a.conflictId),
  reportVoice: a => hasExactKeys(a, ['state', 'inCall', 'pingMs', 'source'])
    && VOICE.has(a.state) && typeof a.inCall === 'boolean'
    && (a.pingMs === null || Number.isInteger(a.pingMs)) && SOURCES.has(a.source),
};

const NO_ARGS = new Set(['getStatus', 'checkUpdate', 'installUpdate', 'buildDiagnostics']);

/** Checks renderer-supplied arguments for one renderer command. Unknown commands and extra keys → false. */
function validateArgs(cmd, args) {
  if (typeof cmd !== 'string') return false;
  if (NO_ARGS.has(cmd)) return args === undefined || (isPlain(args) && Object.keys(args).length === 0);
  if (!Object.prototype.hasOwnProperty.call(SHAPES, cmd)) return false;
  return isPlain(args) && SHAPES[cmd](args);
}

module.exports = { validateArgs };
