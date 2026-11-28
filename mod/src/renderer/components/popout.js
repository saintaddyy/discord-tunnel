'use strict';
// The full panel, opened from the user-area shield (or the plate shield / floating button).
// Sections re-render only when their own data changes, so hover and keyboard focus survive ping updates.
const { h, safe, setChildren, logError } = require('../util.js');
const { describeStatus } = require('../statusView.js');
const { icon } = require('./icons.js');
const { createSwitch, createSelect, button, dot } = require('./controls.js');

const WIDTH = 320;
const GAP = 8;
const MARGIN = 8;

const isCount = (n) => Number.isFinite(n) && n >= 0;

function lastResultText(t, r) {
  if (!r || typeof r !== 'object' || !isCount(r.passed) || !isCount(r.total)) return t('notTested');
  return isCount(r.latencyMs)
    ? t('lastResult', { passed: r.passed, total: r.total, latency: Math.round(r.latencyMs) })
    : t('lastResultNoLatency', { passed: r.passed, total: r.total });
}

/** Width is set through CSSOM (never a style attribute), which a strict style-src CSP still allows. */
function progressFill(document, probe) {
  const fill = h(document, 'span', { class: 'tunnel-probe-fill' });
  const pct = isCount(probe.done) && isCount(probe.total) && probe.total > 0 ? Math.min(100, Math.round((probe.done / probe.total) * 100)) : 0;
  fill.style.width = pct + '%';
  return fill;
}

function outcomeOf(r) {
  if (!r || typeof r !== 'object') return 'none';
  return ['ok', 'partial', 'fail', 'unsupported'].includes(r.outcome) ? r.outcome : 'none';
}

function mountPopout(anchorEl, ctx) {
  const { document, window, store, actions, t } = ctx;
  if (!ctx.ui) ctx.ui = {};
  if (ctx.ui.popout) ctx.ui.popout.destroy();

  const el = h(document, 'div', { class: 'tunnel-popout', role: 'dialog', 'data-tunnel': 'popout', tabindex: '-1' });
  const parts = {};
  const sigs = {};

  // ---------- section builders: (st, live, s, d) → Node | null ----------

  const sections = [
    ['header', (st, live, s, d) => [st.locale, st.conn, d.dot, d.key, JSON.stringify(d.params), live && s.voice],
      (st, live, s, d) => h(document, 'div', { class: 'tunnel-popout-header' },
        h(document, 'div', { class: 'tunnel-popout-title' },
          h(document, 'span', { class: 'tunnel-popout-mark', 'data-dot': d.dot }, icon(document, 'shield', 20)),
          h(document, 'span', { class: 'tunnel-popout-name', text: t('title') })),
        h(document, 'div', { class: 'tunnel-popout-status', role: 'status' },
          dot(document, d.dot), h(document, 'span', { text: t(d.key, d.params) })),
        live && typeof s.voice === 'string' && s.voice !== 'none'
          ? h(document, 'div', { class: 'tunnel-popout-sub', text: `${t('voice')}: ${t('voice_' + s.voice)}` })
          : null)],

    ['main', (st, live, s) => [st.locale, live, live && s.enabled, live && s.strategy, live && s.state],
      (st, live, s) => {
        if (!live) return null;
        const on = s.enabled === true;
        const sw = createSwitch(document, { role: 'enabled', label: t(on ? 'toggleOff' : 'toggleOn'), onToggle: () => actions.toggle() });
        sw.update(on, { label: t(on ? 'toggleOff' : 'toggleOn') });
        return h(document, 'div', { class: 'tunnel-row tunnel-row--main' },
          h(document, 'div', { class: 'tunnel-row-text' },
            h(document, 'div', { class: 'tunnel-row-title', text: t('plateLabel') }),
            s.strategy ? h(document, 'div', { class: 'tunnel-row-hint', text: s.strategy }) : null),
          sw.el);
      }],

    ['strategies', (st, live, s) => [st.locale, live, live && s.strategy, live && JSON.stringify(s.strategies), live && JSON.stringify(s.probe), live && s.state],
      (st, live, s) => {
        if (!live) return null;
        const probe = s.probe && s.probe.running ? s.probe : null;
        const autoBtn = probe
          ? h(document, 'div', { class: 'tunnel-probe', 'data-role': 'auto', role: 'progressbar',
            'aria-valuemin': '0', 'aria-valuemax': String(isCount(probe.total) ? probe.total : 0), 'aria-valuenow': String(isCount(probe.done) ? probe.done : 0) },
          h(document, 'span', { class: 'tunnel-probe-text', text: t('autoRunning', { done: isCount(probe.done) ? probe.done : 0, total: isCount(probe.total) ? probe.total : 0 }) }),
          h(document, 'span', { class: 'tunnel-probe-bar' },
            progressFill(document, probe)))
          : button(document, { role: 'auto', look: 'brand', small: true, iconName: 'bolt', text: t('auto'), title: t('autoHint'), onClick: () => actions.auto() });
        const list = h(document, 'div', { class: 'tunnel-strategies', role: 'radiogroup', 'aria-label': t('strategy') });
        for (const x of Array.isArray(s.strategies) ? s.strategies : []) {
          if (!x || typeof x.id !== 'string') continue;
          const selected = x.id === s.strategy;
          const supported = x.supported !== false;
          const running = probe && probe.current === x.id;
          const row = h(document, 'button', {
            type: 'button', role: 'radio', class: 'tunnel-strategy', 'data-role': 'strategy', 'data-id': x.id,
            'aria-checked': selected ? 'true' : 'false', disabled: !supported || !!probe, title: x.id,
            'data-outcome': supported ? outcomeOf(x.lastResult) : 'unsupported',
            onclick: () => { if (!selected) actions.select(x.id); },
          },
          h(document, 'span', { class: 'tunnel-radio', 'aria-hidden': 'true' }),
          h(document, 'span', { class: 'tunnel-strategy-name', text: x.id }),
          h(document, 'span', { class: 'tunnel-strategy-result' + (running ? ' tunnel-strategy-result--running' : ''),
            text: supported ? lastResultText(t, x.lastResult) : t('unsupported') }));
          if (!supported || probe) row.disabled = true;
          list.append(row);
        }
        return h(document, 'div', { class: 'tunnel-section' },
          h(document, 'div', { class: 'tunnel-section-head' }, h(document, 'h3', { class: 'tunnel-section-title', text: t('strategy') }), autoBtn),
          list);
      }],

    ['failover', (st, live, s) => [st.locale, live, live && s.settings && s.settings.failover],
      (st, live, s) => {
        if (!live) return null;
        const on = !!(s.settings && s.settings.failover === true);
        const sw = createSwitch(document, { role: 'failover', label: t('failover'), onToggle: () => actions.setFailover(!on) });
        sw.update(on, { label: t('failover') });
        return h(document, 'div', { class: 'tunnel-row' },
          h(document, 'div', { class: 'tunnel-row-text' },
            h(document, 'div', { class: 'tunnel-row-title', text: t('failover') }),
            h(document, 'div', { class: 'tunnel-row-hint', text: t('failoverHint') })),
          sw.el);
      }],

    ['conflicts', (st, live, s) => [st.locale, live, live && JSON.stringify(s.conflicts)],
      (st, live, s) => {
        const list = live && Array.isArray(s.conflicts) ? s.conflicts.filter((c) => c && typeof c.id === 'string') : [];
        if (!list.length) return null;
        return h(document, 'div', { class: 'tunnel-section tunnel-section--danger' },
          h(document, 'div', { class: 'tunnel-section-head' }, h(document, 'h3', { class: 'tunnel-section-title', text: t('conflicts') })),
          list.map((c) => h(document, 'div', { class: 'tunnel-conflict' },
            h(document, 'span', { class: 'tunnel-conflict-name', text: typeof c.name === 'string' ? c.name : c.id }),
            button(document, { role: 'stopConflict', look: 'danger', small: true, text: t('stopIt'), onClick: () => actions.stopConflict(c.id) }))));
      }],

    ['update', (st, live, s) => [st.locale, live, live && JSON.stringify(s.update), live && s.zapretVersion, live && s.settings && s.settings.updateMode],
      (st, live, s) => {
        if (!live) return null;
        const u = s.update && typeof s.update === 'object' ? s.update : { state: 'idle' };
        const mode = s.settings && s.settings.updateMode === 'auto' ? 'auto' : 'offer';
        if (u.state === 'notConfigured') {
          // This build has no approved-versions address: the service never checks, so "Check" and the mode would do nothing.
          return h(document, 'div', { class: 'tunnel-section' },
            h(document, 'div', { class: 'tunnel-section-head' }, h(document, 'h3', { class: 'tunnel-section-title', text: t('updates') })),
            h(document, 'div', { class: 'tunnel-row-hint', text: s.zapretVersion ? t('zapretVersion', { version: s.zapretVersion }) : t('zapretVersionUnknown') }),
            h(document, 'div', { class: 'tunnel-row-hint', 'data-role': 'updateNotConfigured', text: t('update_notConfigured') }));
        }
        let line = null;
        if (u.state === 'available' && u.availableVersion) {
          line = h(document, 'div', { class: 'tunnel-update-available' },
            h(document, 'span', { text: t('updateAvailable', { version: u.availableVersion }) }),
            mode === 'offer'
              ? button(document, { role: 'install', look: 'brand', small: true, iconName: 'download', text: t('updateInstall'), onClick: () => actions.installUpdate() })
              : null);
        } else if (u.state === 'notApproved') {
          line = h(document, 'div', { class: 'tunnel-row-hint', text: t('updateNotApproved', { version: u.availableVersion || '' }) });
        } else if (['downloading', 'installing', 'needsNewerTunnel', 'failed', 'idle'].includes(u.state)) {
          line = h(document, 'div', { class: 'tunnel-row-hint' + (u.state === 'failed' ? ' tunnel-text-danger' : ''), text: t('update_' + u.state) });
        }
        const sel = createSelect(document, { role: 'updateMode', label: t('updateMode'), onChange: (v) => actions.setUpdateMode(v) });
        setChildren(sel.select,
          h(document, 'option', { value: 'offer', text: t('updateModeOffer') }),
          h(document, 'option', { value: 'auto', text: t('updateModeAuto') }));
        sel.select.value = mode;
        return h(document, 'div', { class: 'tunnel-section' },
          h(document, 'div', { class: 'tunnel-section-head' },
            h(document, 'h3', { class: 'tunnel-section-title', text: t('updates') }),
            button(document, { role: 'checkUpdate', look: 'ghost', small: true, iconName: 'refresh', text: t('updateCheck'), onClick: () => actions.checkUpdate() })),
          h(document, 'div', { class: 'tunnel-row-hint', text: s.zapretVersion ? t('zapretVersion', { version: s.zapretVersion }) : t('zapretVersionUnknown') }),
          line,
          h(document, 'div', { class: 'tunnel-row tunnel-row--compact' },
            h(document, 'div', { class: 'tunnel-row-title tunnel-row-title--small', text: t('updateMode') }), sel.el));
      }],

    ['footer', (st, live, s) => [st.locale, live, live && s.serviceVersion],
      (st, live, s) => {
        if (!live) return null;
        return h(document, 'div', { class: 'tunnel-popout-footer' },
          button(document, { role: 'diagnostics', look: 'secondary', small: true, iconName: 'pulse', text: t('diagnostics'), onClick: () => actions.diagnostics() }),
          s.serviceVersion ? h(document, 'span', { class: 'tunnel-popout-version', text: t('serviceVersion', { version: s.serviceVersion }) }) : null);
      }],
  ];

  for (const [name] of sections) {
    parts[name] = h(document, 'div', { class: `tunnel-part tunnel-part--${name}` });
    el.append(parts[name]);
  }

  function render(st) {
    const s = st.status;
    const live = st.conn === 'connected' && !!s && typeof s === 'object';
    const d = describeStatus(st.conn, s);
    el.setAttribute('aria-busy', st.busy ? 'true' : 'false');
    el.setAttribute('aria-label', t('title'));
    for (const [name, sigFn, build] of sections) {
      let sig;
      try { sig = JSON.stringify(sigFn(st, live, s, d)); } catch { sig = String(Math.random()); }
      if (sigs[name] === sig) continue;
      sigs[name] = sig;
      const part = parts[name];
      const focused = part.contains(document.activeElement) ? document.activeElement : null;
      const focusKey = focused ? [focused.getAttribute('data-role'), focused.getAttribute('data-id')] : null;
      try {
        setChildren(part, build(st, live, s, d));
      } catch (e) {
        logError(e);
        setChildren(part);
      }
      part.hidden = !part.firstChild;
      if (focusKey && focusKey[0]) {
        const again = [...part.querySelectorAll(`[data-role="${focusKey[0]}"]`)].find((x) => x.getAttribute('data-id') === focusKey[1]);
        if (again) try { again.focus(); } catch { /* */ }
      }
    }
  }

  function position() {
    try {
      const vw = window.innerWidth || document.documentElement.clientWidth || 1024;
      const vh = window.innerHeight || document.documentElement.clientHeight || 768;
      const r = anchorEl && anchorEl.isConnected ? anchorEl.getBoundingClientRect() : { left: MARGIN, top: vh - MARGIN, width: 0 };
      const width = Math.min(WIDTH, vw - 2 * MARGIN);
      const left = Math.max(MARGIN, Math.min(r.left + r.width / 2 - width / 2, vw - width - MARGIN));
      const bottom = Math.max(MARGIN, vh - r.top + GAP);
      el.style.width = width + 'px';
      el.style.left = Math.round(left) + 'px';
      el.style.bottom = Math.round(bottom) + 'px';
      el.style.maxHeight = Math.max(160, vh - bottom - MARGIN) + 'px';
    } catch (e) { logError(e); }
  }

  const inLayer = (target) => !!(target && target.closest && target.closest('.tunnel-layer'));
  const onDown = safe((e) => {
    const target = e.target;
    if (el.contains(target) || (anchorEl && anchorEl.contains && anchorEl.contains(target)) || inLayer(target)) return;
    handle.destroy();
  });
  const onKey = safe((e) => {
    if (e.key !== 'Escape' || document.querySelector('.tunnel-layer--modal')) return;
    e.stopPropagation();
    handle.destroy();
  });
  // The popout sits on the level of Discord's own popout layer (styles.css). When Discord puts focus somewhere else
  // (a modal or the quick switcher opened from the keyboard), close instead of staying on top of it.
  const onFocusIn = safe((e) => {
    const target = e.target;
    if (!target || target === document.body || target === document.documentElement) return;
    if (el.contains(target) || (anchorEl && anchorEl.contains && anchorEl.contains(target)) || inLayer(target)) return;
    handle.destroy();
  });
  const onResize = safe(position);

  let unsubscribe = () => {};
  let destroyed = false;
  const handle = {
    el,
    anchor: anchorEl,
    destroy() {
      if (destroyed) return;
      destroyed = true;
      unsubscribe();
      document.removeEventListener('mousedown', onDown, true);
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('focusin', onFocusIn, true);
      try { window.removeEventListener('resize', onResize); } catch { /* */ }
      el.remove();
      if (anchorEl && anchorEl.setAttribute) anchorEl.setAttribute('aria-expanded', 'false');
      if (ctx.ui.popout === handle) ctx.ui.popout = null;
    },
  };

  safe(render)(store.get());
  document.body.append(el);
  position();
  unsubscribe = store.subscribe(safe(render));
  document.addEventListener('mousedown', onDown, true);
  document.addEventListener('keydown', onKey, true);
  try { window.addEventListener('resize', onResize); } catch { /* */ }
  if (anchorEl && anchorEl.setAttribute) anchorEl.setAttribute('aria-expanded', 'true');
  ctx.ui.popout = handle;
  try { el.focus({ preventScroll: true }); } catch { /* */ }
  document.addEventListener('focusin', onFocusIn, true); // after our own focus() above
  return handle;
}

/** Opens the popout at anchorEl, or closes it if it is already open there. */
function togglePopout(anchorEl, ctx) {
  if (!ctx.ui) ctx.ui = {};
  const open = ctx.ui.popout;
  if (open && open.anchor === anchorEl) {
    open.destroy();
    return null;
  }
  return mountPopout(anchorEl, ctx);
}

module.exports = { mountPopout, togglePopout };
