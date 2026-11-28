'use strict';
// Mirror of the C# pipe contracts (src/Tunnel.Contracts/Protocol). The golden messages in contracts/examples
// are the shared truth; mod/test/protocol.test.js fails when the two sides drift.
//
// Main-process only (M6). The renderer bundle (M7) and preload.js must NOT require this file: it uses node:fs
// and pulls in probe-targets.json, whose URLs would land in a bundle that is checked to contain none.
const fs = require('node:fs');
const path = require('node:path');

/** The control pipe as Node's net.connect wants it (C# TunnelConstants.PipeName = "Tunnel"). */
const PIPE_PATH = '\\\\.\\pipe\\Tunnel';

/** Sent as hello.modVersion (C# TunnelConstants.ModVersion, mod/package.json "version", golden req-hello.json). */
const MOD_VERSION = '1.0.0';

/** The one client-side error code; it never travels on the pipe (no connection to the service). */
const NOT_CONNECTED = 'notConnected';

const COMMANDS = Object.freeze({
  hello: 'hello',
  getStatus: 'getStatus',
  setEnabled: 'setEnabled',
  selectStrategy: 'selectStrategy',
  startProbe: 'startProbe',
  setSetting: 'setSetting',
  checkUpdate: 'checkUpdate',
  installUpdate: 'installUpdate',
  buildDiagnostics: 'buildDiagnostics',
  stopConflict: 'stopConflict',
  reportVoice: 'reportVoice',
  reportProbeResult: 'reportProbeResult',
});

const EVENTS = Object.freeze({
  status: 'status',
  probeRequest: 'probeRequest',
});

const VOICE_STATES = Object.freeze({
  unknown: 'unknown',
  none: 'none',
  connecting: 'connecting',
  connected: 'connected',
  disconnected: 'disconnected',
  noRoute: 'noRoute',
});

// status.update.state (C# UpdateState, same order). notConfigured: this build has no approved-versions address,
// the service never checks for zapret updates (TunnelConstants.ApprovedVersionsUrl is empty or invalid).
const UPDATE_STATES = Object.freeze({
  idle: 'idle',
  available: 'available',
  downloading: 'downloading',
  installing: 'installing',
  needsNewerTunnel: 'needsNewerTunnel',
  notApproved: 'notApproved',
  failed: 'failed',
  notConfigured: 'notConfigured',
});

// Same codes as C# ErrorCodes. The mod adds one client-side code that never travels on the pipe: "notConnected".
const ERROR_CODES = Object.freeze({
  badRequest: 'badRequest',
  unknownCommand: 'unknownCommand',
  unknownStrategy: 'unknownStrategy',
  rateLimited: 'rateLimited',
  busy: 'busy',
  callActive: 'callActive',
  notAvailable: 'notAvailable',
  conflict: 'conflict',
  discordNotRunning: 'discordNotRunning',
  internal: 'internal',
  notAllowed: 'notAllowed',
});

// Commands the unelevated Tunnel window may send (C# Commands.AppAllowed); informational for the mod.
const APP_ALLOWED_COMMANDS = Object.freeze([COMMANDS.getStatus, COMMANDS.setEnabled, COMMANDS.buildDiagnostics]);

const COMMAND_NAMES = new Set(Object.values(COMMANDS));

/** One JSON line (no trailing newline): {"id":N,"cmd":"...","args":{...}}; args omitted when undefined. */
function makeRequest(id, cmd, args) {
  if (!Number.isInteger(id)) throw new TypeError(`request id must be an integer: ${id}`);
  if (!COMMAND_NAMES.has(cmd)) throw new TypeError(`unknown command: ${cmd}`);
  return JSON.stringify(args === undefined ? { id, cmd } : { id, cmd, args });
}

/**
 * Parses one line from the service.
 * Reply: {kind:'reply', id, ok, result?, error?}; event: {kind:'event', event, data}.
 * Throws on invalid JSON or a shape that is neither.
 */
function parseMessage(line) {
  const m = JSON.parse(line);
  if (m === null || typeof m !== 'object' || Array.isArray(m)) throw new TypeError('message is not an object');
  if (Number.isInteger(m.id) && typeof m.ok === 'boolean') {
    return { kind: 'reply', id: m.id, ok: m.ok, result: m.result, error: m.error };
  }
  if (typeof m.event === 'string' && 'data' in m) {
    return { kind: 'event', event: m.event, data: m.data };
  }
  throw new TypeError('message is neither a reply nor an event');
}

/** Probe targets (copy of contracts/probe-targets.json written by build.mjs and committed). */
function loadProbeTargets() {
  return JSON.parse(fs.readFileSync(path.join(__dirname, 'probe-targets.json'), 'utf8'));
}

module.exports = {
  PIPE_PATH, MOD_VERSION, NOT_CONNECTED,
  COMMANDS, EVENTS, VOICE_STATES, UPDATE_STATES, ERROR_CODES, APP_ALLOWED_COMMANDS,
  makeRequest, parseMessage, loadProbeTargets,
};
