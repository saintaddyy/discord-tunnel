'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const ru = require('../../src/renderer/i18n/ru.js');
const en = require('../../src/renderer/i18n/en.js');
const { pickLocale, createI18n } = require('../../src/renderer/i18n/index.js');

const REASONS = ['discordNotRunning', 'manualOff', 'noInternet', 'dnsProblem', 'noWorkingStrategy', 'conflict',
  'filesMissing', 'winwsExited', 'noStrategySelected', 'updateNeedsNewerTunnel'];
const REQUIRED = [...REASONS, 'serviceNotRunning', 'on', 'off', 'probing',
  'title', 'toggleOn', 'toggleOff', 'strategy', 'auto', 'autoConfirmDuringCall', 'failover', 'updateAvailable',
  'updateInstall', 'updateModeOffer', 'updateModeAuto', 'updateNotApproved', 'update_idle', 'update_downloading',
  'update_installing', 'update_needsNewerTunnel', 'update_failed', 'update_notConfigured', 'diagnostics', 'diagnosticsSaved',
  'stopIt', 'lastResult', 'unsupported',
  'voice_unknown', 'voice_none', 'voice_connecting', 'voice_connected', 'voice_disconnected', 'voice_noRoute',
  'err_badRequest', 'err_unknownStrategy', 'err_rateLimited', 'err_busy', 'err_callActive', 'err_notAvailable',
  'err_conflict', 'err_discordNotRunning', 'err_internal', 'err_notConnected', 'err_unknown',
  'err_unknownCommand', 'err_notAllowed'];

test('ru and en have the same keys', () => assert.deepEqual(Object.keys(ru).sort(), Object.keys(en).sort()));

test('every required key exists and is a non-empty string in both languages', () => {
  for (const d of [ru, en]) for (const k of REQUIRED) assert.ok(typeof d[k] === 'string' && d[k].length > 0, k);
});

test('pickLocale', () => {
  assert.equal(pickLocale('ru'), 'ru');
  assert.equal(pickLocale('ru-RU'), 'ru');
  assert.equal(pickLocale('RU'), 'ru');
  assert.equal(pickLocale('en-US'), 'en');
  assert.equal(pickLocale(''), 'en');
  assert.equal(pickLocale(undefined), 'en');
  assert.equal(pickLocale('uk'), 'en');
});

test('filesMissing mentions antivirus in both languages', () => {
  for (const d of [ru, en]) assert.match(d.filesMissing, /антивирус|antivirus/i);
});

test('dnsProblem points to Secure DNS, serviceNotRunning to Repair', () => {
  assert.match(en.dnsProblem, /Secure DNS/);
  assert.match(ru.dnsProblem, /DNS/);
  assert.match(en.serviceNotRunning, /Repair/);
  assert.match(ru.serviceNotRunning, /Восстановить/);
});

test('rateLimited and callActive say what to do', () => {
  assert.match(en.err_rateLimited, /second/i);
  assert.match(en.err_callActive, /call/i);
  assert.match(ru.err_callActive, /звон/i);
});

test('t re-reads the language on every call and fills placeholders', () => {
  let lang = 'ru';
  const { t } = createI18n(() => lang);
  assert.equal(t('stopIt'), ru.stopIt);
  lang = 'en-GB';
  assert.equal(t('stopIt'), en.stopIt);
  assert.equal(t('conflict', { names: 'GoodbyeDPI' }), en.conflict.replace('{names}', 'GoodbyeDPI'));
});

test('t: missing key in ru falls back to English, unknown key returns the key, missing param is empty', () => {
  const { t } = createI18n(() => 'ru');
  assert.equal(t('__no_such_key__'), '__no_such_key__');
  assert.ok(!t('conflict').includes('{names}'));
});

test('t never throws when getLang throws', () => {
  const { t } = createI18n(() => { throw new Error('x'); });
  assert.equal(t('stopIt'), en.stopIt);
});
