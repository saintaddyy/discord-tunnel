'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { attachInjection } = require('../../src/main/inject.js');
const { isAllowedUrl } = require('../../src/main/origins.js');

function fakeWc(url, { failJs = false } = {}) {
  const wc = new EventEmitter();
  wc.calls = [];
  wc.getURL = () => url;
  wc.insertCSS = async (css) => { wc.calls.push(['css', css]); return 'key'; };
  wc.executeJavaScript = async (js) => { wc.calls.push(['js', js]); if (failJs) throw new Error('boom'); };
  return wc;
}

const flush = () => new Promise(r => setImmediate(r));

function setup() {
  const app = new EventEmitter();
  const injected = [];
  attachInjection({ app, rendererJs: 'JS', rendererCss: 'CSS', isAllowedUrl, onInjected: wc => injected.push(wc) });
  return { app, injected };
}

test('popout and overlay urls are not injected', () => {
  assert.equal(isAllowedUrl('https://discord.com/popout'), false);
  assert.equal(isAllowedUrl('https://discord.com/overlay'), false);
  assert.equal(isAllowedUrl('https://ptb.discord.com/popout/123'), false);
  assert.equal(isAllowedUrl('https://discord.com/channels/@me'), true);
});

test('inject only on allowed url', async () => {
  const { app, injected } = setup();
  const good = fakeWc('https://discord.com/app');
  const evil = fakeWc('https://evil.example/');
  const pop = fakeWc('https://discord.com/popout');
  for (const wc of [good, evil, pop]) { app.emit('web-contents-created', {}, wc); wc.emit('dom-ready'); }
  await flush();
  assert.deepEqual(good.calls, [['css', 'CSS'], ['js', 'JS']]);
  assert.deepEqual(evil.calls, []);
  assert.deepEqual(pop.calls, []);
  assert.deepEqual(injected, [good]);
});

test('re-injects after a reload (each dom-ready)', async () => {
  const { app } = setup();
  const wc = fakeWc('https://canary.discord.com/channels/@me');
  app.emit('web-contents-created', {}, wc);
  wc.emit('dom-ready'); await flush(); wc.emit('dom-ready'); await flush();
  assert.equal(wc.calls.filter(c => c[0] === 'js').length, 2);
});

test('errors swallowed', async () => {
  const { app, injected } = setup();
  const wc = fakeWc('https://discord.com/app', { failJs: true });
  app.emit('web-contents-created', {}, wc);
  assert.doesNotThrow(() => wc.emit('dom-ready'));
  await flush();
  assert.deepEqual(injected, []);
  const broken = new EventEmitter(); broken.getURL = () => { throw new Error('x'); };
  app.emit('web-contents-created', {}, broken);
  assert.doesNotThrow(() => broken.emit('dom-ready'));
});
