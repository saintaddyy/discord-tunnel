'use strict';
// Call-bar plate, right above the call buttons:  [shield] Bypass [switch] [ALT3 ▾] ● 42 ms
const { h, safe, setChildren, shortStrategyName } = require('../util.js');
const { describeStatus } = require('../statusView.js');
const { icon } = require('./icons.js');
const { createSwitch, createSelect, dot } = require('./controls.js');
const { togglePopout } = require('./popout.js');

const AUTO = '__auto__';
const NONE = '__none__';

function mountPlate(container, before, ctx) {
  const { document, store, actions, t } = ctx;

  const shieldBtn = h(document, 'button', { type: 'button', class: 'tunnel-plate-shield', onclick: () => togglePopout(el, ctx) },
    icon(document, 'shield', 16));
  const label = h(document, 'span', { class: 'tunnel-plate-label' });
  const sw = createSwitch(document, { role: 'enabled', small: true, label: '', onToggle: () => actions.toggle() });
  const sel = createSelect(document, {
    role: 'strategy', label: '', cls: 'tunnel-plate-select',
    onChange: (value) => {
      const s = store.get().status;
      if (value === AUTO) {
        sel.select.value = (s && s.strategy) || NONE; // the dropdown shows the strategy, not "Auto"
        actions.auto();
      } else if (value !== NONE) {
        // A refused selection (rate limit, service gone) must not leave the dropdown on a strategy that is not active.
        const resync = safe(() => {
          const now = store.get().status;
          const ids = now && Array.isArray(now.strategies) ? now.strategies.map((x) => x && x.id) : [];
          sel.select.value = now && ids.includes(now.strategy) ? now.strategy : NONE;
        });
        Promise.resolve(actions.select(value)).then(resync, resync);
      }
    },
  });
  const statusDot = dot(document, 'grey');
  const ping = h(document, 'span', { class: 'tunnel-ping' });
  const message = h(document, 'span', { class: 'tunnel-plate-message' });
  const controls = h(document, 'div', { class: 'tunnel-plate-controls' }, sw.el, sel.el);
  const el = h(document, 'div', { class: 'tunnel-plate', 'data-tunnel': 'plate' },
    shieldBtn, label, controls, message, h(document, 'span', { class: 'tunnel-plate-status' }, statusDot, ping));

  let optionsSig = '';
  function renderOptions(s) {
    const strategies = (s && Array.isArray(s.strategies) ? s.strategies : []).filter((x) => x && typeof x.id === 'string');
    const sig = JSON.stringify([store.get().locale, t('auto'), t('unsupported'), s && s.strategy,
      strategies.map((x) => [x.id, x.supported])]);
    if (sig === optionsSig) return;
    optionsSig = sig;
    const opts = [h(document, 'option', { value: AUTO, text: t('auto') })];
    const current = s && s.strategy;
    if (!current || !strategies.some((x) => x.id === current)) {
      opts.push(h(document, 'option', { value: NONE, disabled: true, hidden: true, text: current ? shortStrategyName(current) : '—' }));
    }
    for (const x of strategies) {
      const o = h(document, 'option', { value: x.id, text: shortStrategyName(x.id) + (x.supported === false ? ` (${t('unsupported')})` : ''), title: x.id });
      if (x.supported === false) o.disabled = true;
      opts.push(o);
    }
    setChildren(sel.select, opts);
    sel.select.value = current && strategies.some((x) => x.id === current) ? current : NONE;
  }

  function render(st) {
    const s = st.status;
    const d = describeStatus(st.conn, s);
    const live = st.conn === 'connected' && !!s;
    label.textContent = t('plateLabel');
    shieldBtn.setAttribute('aria-label', t('title'));
    shieldBtn.title = t('title');
    shieldBtn.dataset.dot = d.dot;
    statusDot.dataset.dot = d.dot;
    el.title = t(d.key, d.params);
    el.classList.toggle('tunnel-plate--down', !live);
    el.setAttribute('aria-busy', st.busy ? 'true' : 'false');
    if (!live) {
      message.textContent = d.key === 'serviceNotRunning' ? t('serviceDownShort')
        : d.key === 'connecting' ? t('connectingShort') : t(d.key, d.params);
      ping.textContent = '';
      return;
    }
    message.textContent = '';
    const on = s.enabled === true;
    sw.update(on, { label: t(on ? 'toggleOff' : 'toggleOn') });
    sel.select.setAttribute('aria-label', t('strategy'));
    sel.select.disabled = s.state === 'probing';
    renderOptions(s);
    ping.textContent = Number.isFinite(s.pingMs) && s.pingMs >= 0 ? t('pingMs', { ms: Math.round(s.pingMs) }) : '';
  }

  const onState = safe(render);
  if (before && before.parentNode) before.parentNode.insertBefore(el, before);
  else container.insertBefore(el, container.firstChild);
  onState(store.get());
  const unsubscribe = store.subscribe(onState);

  return {
    el,
    destroy() {
      unsubscribe();
      if (ctx.ui && ctx.ui.popout && ctx.ui.popout.anchor === el) ctx.ui.popout.destroy();
      el.remove();
    },
  };
}

module.exports = { mountPlate };
