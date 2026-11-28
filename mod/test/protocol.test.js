'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {
  PIPE_PATH, MOD_VERSION, NOT_CONNECTED,
  COMMANDS, EVENTS, VOICE_STATES, UPDATE_STATES, ERROR_CODES, APP_ALLOWED_COMMANDS,
  makeRequest, parseMessage, loadProbeTargets,
} = require('../src/shared/protocol.js');

const EXAMPLES = path.join(__dirname, '..', '..', 'contracts', 'examples');
const read = (f) => fs.readFileSync(path.join(EXAMPLES, f), 'utf8');

test('every C# command name exists', () => {
  const golden = fs.readdirSync(EXAMPLES).filter(f => f.startsWith('req-'));
  for (const f of golden) assert.ok(Object.values(COMMANDS).includes(JSON.parse(read(f)).cmd), f);
});

test('makeRequest matches golden byte-for-byte', () => {
  const g = read('req-setEnabled.json').trim();
  const o = JSON.parse(g);
  assert.equal(makeRequest(o.id, o.cmd, o.args), g);
});

test('makeRequest rejects unknown command', () => assert.throws(() => makeRequest(1, 'runShell'), TypeError));

test('parseMessage reads golden reply and event', () => {
  assert.equal(parseMessage(read('reply-error-rateLimited.json')).error.code, 'rateLimited');
  assert.equal(parseMessage(read('event-status.json')).data.mode, 'zapret');
});

test('probe targets loaded', () => assert.equal(loadProbeTargets().filter(t => !t.isControl).length, 5));

test('shared probe-targets.json equals the contracts copy', () => assert.deepEqual(loadProbeTargets(), JSON.parse(fs.readFileSync(path.join(EXAMPLES, '..', 'probe-targets.json'), 'utf8'))));

test('error codes mirror C#', () => assert.deepEqual(Object.values(ERROR_CODES).sort(), ['badRequest', 'busy', 'callActive', 'conflict', 'discordNotRunning', 'internal', 'notAllowed', 'notAvailable', 'rateLimited', 'unknownCommand', 'unknownStrategy']));

// --- additions beyond the plan's tests ---

test('makeRequest matches every golden request byte-for-byte', () => {
  for (const f of fs.readdirSync(EXAMPLES).filter(n => n.startsWith('req-'))) {
    const g = read(f).trim();
    const o = JSON.parse(g);
    assert.equal(makeRequest(o.id, o.cmd, o.args), g, f);
  }
});

test('the twelve commands, events and voice states', () => {
  assert.equal(Object.keys(COMMANDS).length, 12);
  assert.ok(Object.isFrozen(COMMANDS) && Object.isFrozen(EVENTS) && Object.isFrozen(VOICE_STATES) && Object.isFrozen(ERROR_CODES));
  assert.deepEqual(Object.values(EVENTS).sort(), ['probeRequest', 'status']);
  assert.deepEqual(Object.values(VOICE_STATES), ['unknown', 'none', 'connecting', 'connected', 'disconnected', 'noRoute']);
});

// C# ProtocolGoldenTests.UpdateStates_AreTheEightTheModKnows pins the same list on the other side.
test('update states mirror C# UpdateState', () => {
  assert.ok(Object.isFrozen(UPDATE_STATES));
  assert.deepEqual(Object.values(UPDATE_STATES),
    ['idle', 'available', 'downloading', 'installing', 'needsNewerTunnel', 'notApproved', 'failed', 'notConfigured']);
  for (const [k, v] of Object.entries(UPDATE_STATES)) assert.equal(k, v);
});

test('every golden status carries a known update state; the notConfigured one has no version', () => {
  const statuses = fs.readdirSync(EXAMPLES).filter(n => /status/.test(n) && !n.startsWith('req-'))
    .map(f => { const m = JSON.parse(read(f)); return [f, m.result || m.data]; });
  assert.ok(statuses.length >= 3);
  for (const [f, s] of statuses) assert.ok(Object.values(UPDATE_STATES).includes(s.update.state), f);
  const nc = JSON.parse(read('reply-ok-status-updateNotConfigured.json')).result.update;
  assert.deepEqual(nc, { state: UPDATE_STATES.notConfigured });
});

test('app-allowed commands mirror C# Commands.AppAllowed', () =>
  assert.deepEqual([...APP_ALLOWED_COMMANDS].sort(), ['buildDiagnostics', 'getStatus', 'setEnabled']));

test('parseMessage classifies every golden reply and event', () => {
  for (const f of fs.readdirSync(EXAMPLES).filter(n => !n.startsWith('req-'))) {
    const m = parseMessage(read(f));
    assert.equal(m.kind, f.startsWith('reply-') ? 'reply' : 'event', f);
  }
  assert.equal(parseMessage(read('reply-ok-empty.json')).result, undefined);
  assert.equal(parseMessage(read('event-probeRequest.json')).data.reuseSession, false);
});

test('parseMessage rejects invalid JSON and unknown shapes', () => {
  assert.throws(() => parseMessage('{not json'));
  assert.throws(() => parseMessage('{"foo":1}'));
  assert.throws(() => parseMessage('[1,2]'));
  assert.throws(() => parseMessage('null'));
  assert.throws(() => parseMessage('{"id":"1","ok":true}'));
  assert.throws(() => parseMessage('{"event":5,"data":{}}'));
});

test('makeRequest without args omits the args field', () =>
  assert.equal(makeRequest(2, 'getStatus'), read('req-getStatus.json').trim()));

test('makeRequest rejects a non-integer id', () => assert.throws(() => makeRequest(1.5, 'getStatus'), TypeError));

// --- names shared with the C# side (TunnelConstants) ---

test('pipe path is \\\\.\\pipe\\Tunnel', () => assert.equal(PIPE_PATH, String.raw`\\.\pipe\Tunnel`));

test('MOD_VERSION equals package.json and the golden hello', () => {
  // C# GoldenHello_CarriesTheCurrentModVersion ties TunnelConstants.ModVersion to the same golden file.
  assert.equal(MOD_VERSION, require('../package.json').version);
  assert.equal(MOD_VERSION, JSON.parse(read('req-hello.json')).args.modVersion);
});

test('notConnected is client-side only, never a pipe error code', () => {
  assert.equal(NOT_CONNECTED, 'notConnected');
  assert.ok(!Object.values(ERROR_CODES).includes(NOT_CONNECTED));
});

test('every command the service answers with a status or diagnostics has a golden request the mirror can build', () => {
  const golden = new Set(fs.readdirSync(EXAMPLES).filter(n => n.startsWith('req-')).map(f => JSON.parse(read(f)).cmd));
  assert.deepEqual([...golden].sort(), Object.values(COMMANDS).sort());
});
