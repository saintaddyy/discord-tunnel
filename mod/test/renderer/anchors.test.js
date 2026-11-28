'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { dom, jsdom, fixture, sleep } = require('./helpers.js');
const { findVoicePanel, findUserAreaButtons, SELECTORS } = require('../../src/renderer/anchors.js');
const { createMounter } = require('../../src/renderer/mount.js');

test('finds voice panel and action buttons', () => {
  const d = dom('voice-panel.html');
  const r = findVoicePanel(d);
  assert.ok(r.before.className.startsWith('actionButtons_'));
  assert.ok(r.panel.className.startsWith('wrapper_'));
  assert.ok(r.panel.parentElement.matches(SELECTORS.panels));
});

test('voice panel without action buttons → before is the panel first child', () => {
  const d = dom('voice-panel.html');
  d.querySelector('[class*="actionButtons_"]').remove();
  const r = findVoicePanel(d);
  assert.equal(r.before, r.panel.firstElementChild);
});

test('no voice panel when not in call', () => assert.equal(findVoicePanel(dom('idle.html')), null));

test('finds user-area buttons', () => assert.ok(findUserAreaButtons(dom('idle.html')).className.startsWith('buttons_')));

test('no user area → null', () => assert.equal(findUserAreaButtons(dom('no-user-area.html')), null));

test('anchors never throw on a broken document', () => {
  assert.equal(findVoicePanel(null), null);
  assert.equal(findUserAreaButtons({}), null);
});

// ---- mounter ----

function fakeMounts(document) {
  const calls = { plate: 0, shield: 0, floating: 0 };
  const mk = (kind, parentFn) => (...a) => {
    calls[kind]++;
    const el = document.createElement('div');
    el.className = 'tunnel-' + kind;
    parentFn(el, ...a);
    return { el, destroy() { el.remove(); } };
  };
  return {
    calls,
    mountPlate: mk('plate', (el, container, before) => before.parentNode.insertBefore(el, before)),
    mountShield: mk('shield', (el, container) => container.prepend(el)),
    mountFloating: mk('floating', (el) => document.body.append(el)),
  };
}

const VOICE_SNIPPET = () => {
  const html = fixture('voice-panel.html');
  return html.slice(html.indexOf('<div class="wrapper_e131a9">'), html.indexOf('<div class="container_37e49d">'));
};

test('mounter: plate appears when call starts, disappears when it ends, never duplicated', async () => {
  const { window, document } = jsdom('idle.html');
  const m = fakeMounts(document);
  const mounter = createMounter({ document, window, ...m });
  mounter.start();
  try {
    assert.equal(document.querySelectorAll('.tunnel-shield').length, 1);
    assert.equal(document.querySelectorAll('.tunnel-plate').length, 0);

    document.querySelector('section[class*="panels_"]').insertAdjacentHTML('afterbegin', VOICE_SNIPPET());
    await sleep(200);
    assert.equal(document.querySelectorAll('.tunnel-plate').length, 1);
    const plate = document.querySelector('.tunnel-plate');
    assert.ok(plate.nextElementSibling.className.startsWith('actionButtons_'));

    // unrelated mutations do not add a second plate or shield
    document.body.append(document.createElement('span'));
    document.querySelector('[class*="rtcConnectionStatus"]').append(document.createElement('i'));
    await sleep(200);
    assert.equal(document.querySelectorAll('.tunnel-plate').length, 1);
    assert.equal(document.querySelectorAll('.tunnel-shield').length, 1);
    assert.equal(m.calls.plate, 1);

    document.querySelector('[class*="wrapper_e131a9"]').remove();
    await sleep(200);
    assert.equal(document.querySelectorAll('.tunnel-plate').length, 0);
  } finally { mounter.stop(); }
});

test('mounter: re-mounts the shield when Discord re-renders the user area', async () => {
  const { window, document } = jsdom('idle.html');
  const m = fakeMounts(document);
  const mounter = createMounter({ document, window, ...m });
  mounter.start();
  try {
    const container = document.querySelector('[class*="container_"]');
    const html = container.outerHTML.replace(/<div class="tunnel-shield"><\/div>/, '');
    container.outerHTML = html;
    await sleep(200);
    assert.equal(document.querySelectorAll('.tunnel-shield').length, 1);
    assert.ok(document.querySelector('[class*="buttons_"]').firstElementChild.classList.contains('tunnel-shield'));
    assert.equal(m.calls.shield, 2);
  } finally { mounter.stop(); }
});

test('mounter: floating fallback when no user area, removed when anchor appears', async () => {
  const { window, document } = jsdom('no-user-area.html');
  const m = fakeMounts(document);
  const mounter = createMounter({ document, window, ...m, fallbackDelayMs: 150 });
  mounter.start();
  try {
    assert.equal(document.querySelectorAll('.tunnel-floating').length, 0, 'not before the delay');
    await sleep(350);
    assert.equal(document.querySelectorAll('.tunnel-floating').length, 1);

    const idle = fixture('idle.html');
    const section = idle.slice(idle.indexOf('<section'), idle.indexOf('</section>') + '</section>'.length);
    document.querySelector('#app-mount').insertAdjacentHTML('beforeend', section);
    await sleep(200);
    assert.equal(document.querySelectorAll('.tunnel-floating').length, 0);
    assert.equal(document.querySelectorAll('.tunnel-shield').length, 1);
  } finally { mounter.stop(); }
});

test('mountPlate throwing does not break the observer', async () => {
  const { window, document } = jsdom('voice-panel.html');
  const m = fakeMounts(document);
  let plateCalls = 0;
  const warn = console.warn;
  console.warn = () => {};
  const mounter = createMounter({ document, window, ...m, mountPlate: () => { plateCalls++; throw new Error('boom'); } });
  try {
    assert.doesNotThrow(() => mounter.start());
    assert.equal(document.querySelectorAll('.tunnel-shield').length, 1, 'shield still mounted');
    document.body.append(document.createElement('span'));
    await sleep(200);
    assert.ok(plateCalls >= 2, 'observer kept running after the throw');
  } finally { mounter.stop(); console.warn = warn; }
});

test('mounter: stop() disconnects and removes everything it mounted', async () => {
  const { window, document } = jsdom('voice-panel.html');
  const m = fakeMounts(document);
  const mounter = createMounter({ document, window, ...m });
  mounter.start();
  assert.equal(document.querySelectorAll('.tunnel-plate, .tunnel-shield').length, 2);
  mounter.stop();
  assert.equal(document.querySelectorAll('.tunnel-plate, .tunnel-shield').length, 0);
  document.body.append(document.createElement('span'));
  await sleep(200);
  assert.equal(document.querySelectorAll('.tunnel-plate, .tunnel-shield').length, 0);
});

test('mounter: onTick hook runs on mutations (used for language changes)', async () => {
  const { window, document } = jsdom('idle.html');
  const m = fakeMounts(document);
  let ticks = 0;
  const mounter = createMounter({ document, window, ...m, onTick: () => { ticks++; } });
  mounter.start();
  try {
    const before = ticks;
    document.documentElement.setAttribute('lang', 'ru');
    await sleep(200);
    assert.ok(ticks > before);
  } finally { mounter.stop(); }
});
