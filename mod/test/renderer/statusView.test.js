'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { describeStatus } = require('../../src/renderer/statusView.js');

const golden = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', '..', 'contracts', 'examples', 'reply-ok-status.json'), 'utf8')).result;
const status = (over) => ({ ...golden, ...over });

test('disconnected → grey service-not-running', () =>
  assert.deepEqual(describeStatus('disconnected', null), { dot: 'grey', key: 'serviceNotRunning', params: {} }));

test('connecting (first moments of the page) → neutral grey "connecting", never service-not-running', () => {
  assert.deepEqual(describeStatus('connecting', null), { dot: 'grey', key: 'connecting', params: {} });
  assert.equal(describeStatus('connecting', golden).key, 'connecting');
});

test('connected without status yet → grey connecting', () =>
  assert.deepEqual(describeStatus('connected', null), { dot: 'grey', key: 'connecting', params: {} }));

test('ok + on → health dot, strategy and ping', () => {
  const d = describeStatus('connected', golden);
  assert.equal(d.dot, 'green');
  assert.equal(d.key, 'on');
  assert.deepEqual(d.params, { strategy: 'general (ALT3)', ping: 42 });
});

test('ok + on without ping → onNoPing', () =>
  assert.equal(describeStatus('connected', status({ pingMs: undefined })).key, 'onNoPing'));

test('ok + off → off; ok + starting → starting', () => {
  assert.equal(describeStatus('connected', status({ state: 'off', enabled: false })).key, 'off');
  assert.equal(describeStatus('connected', status({ state: 'starting' })).key, 'starting');
});

test('conflict lists names', () =>
  assert.equal(describeStatus('connected', status({ reason: 'conflict', health: 'red',
    conflicts: [{ id: 'service:GoodbyeDPI', kind: 'service', name: 'GoodbyeDPI' }] })).params.names, 'GoodbyeDPI'));

test('conflict joins several names', () =>
  assert.equal(describeStatus('connected', status({ reason: 'conflict', health: 'red', conflicts: [
    { id: 'service:zapret', kind: 'service', name: 'zapret' }, null,
    { id: 'process:winws.exe:1', kind: 'process', name: 'winws.exe' }] })).params.names, 'zapret, winws.exe'));

test('every reason maps to its own key', () => {
  for (const reason of ['discordNotRunning', 'manualOff', 'noInternet', 'dnsProblem', 'noWorkingStrategy',
    'filesMissing', 'winwsExited', 'noStrategySelected', 'updateNeedsNewerTunnel']) {
    const d = describeStatus('connected', status({ reason, health: 'red', state: 'error' }));
    assert.equal(d.key, reason);
    assert.equal(d.dot, 'red');
  }
});

test('probing wins over reason, with progress', () => {
  const d = describeStatus('connected', status({ state: 'probing', health: 'yellow',
    probe: { running: true, done: 2, total: 21, current: 'general (ALT4)' } }));
  assert.deepEqual(d, { dot: 'yellow', key: 'probing', params: { done: 2, total: 21 } });
});

test('unknown health or reason does not throw', () => {
  const d = describeStatus('connected', status({ health: 'purple', reason: 'somethingNew' }));
  assert.equal(d.dot, 'grey');
  assert.equal(typeof d.key, 'string');
});
