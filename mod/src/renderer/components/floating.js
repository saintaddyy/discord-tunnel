'use strict';
// Fallback when the user area cannot be found: a fixed 32 px button bottom-left that opens the same popout.
// Discord's user panel is in that corner too (in the current layout it also runs under the server list), so the button
// sits right above the panel; if there is no panel to measure, the stylesheet keeps it above where one would be.
const { h, safe } = require('../util.js');
const { describeStatus } = require('../statusView.js');
const { icon } = require('./icons.js');
const { togglePopout } = require('./popout.js');
const { SELECTORS } = require('../anchors.js');

const GAP = 8;

function mountFloating(document, ctx) {
  const { store, t } = ctx;
  const window = ctx.window || document.defaultView;
  const el = h(document, 'button', {
    type: 'button', class: 'tunnel-floating', 'data-tunnel': 'floating', 'aria-haspopup': 'dialog', 'aria-expanded': 'false',
    onclick: (e) => { e.stopPropagation(); togglePopout(el, ctx); },
  }, icon(document, 'shield', 18));

  // Position through CSSOM (never a style attribute), which a strict style-src CSP still allows.
  const place = safe(() => {
    const panels = document.querySelector(SELECTORS.panels);
    const r = panels ? panels.getBoundingClientRect() : null;
    const vh = (window && window.innerHeight) || document.documentElement.clientHeight || 0;
    if (!r || !(r.width > 0) || !(r.height > 0) || !(vh > 0)) {
      el.style.left = '';
      el.style.bottom = '';
      return;
    }
    el.style.left = Math.round(Math.max(GAP, r.left + GAP)) + 'px';
    el.style.bottom = Math.round(Math.max(GAP, vh - r.top + GAP)) + 'px';
  });

  const render = safe((st) => {
    place(); // the panel grows and shrinks with a call; a status arrives every few seconds
    const d = describeStatus(st.conn, st.status);
    el.dataset.dot = d.dot;
    el.setAttribute('aria-label', t('title'));
    el.title = `${t('title')} — ${t(d.key, d.params)}`;
  });

  document.body.append(el);
  render(store.get());
  const unsubscribe = store.subscribe(render);
  try { window.addEventListener('resize', place); } catch { /* */ }
  return {
    el,
    destroy() {
      unsubscribe();
      try { window.removeEventListener('resize', place); } catch { /* */ }
      if (ctx.ui && ctx.ui.popout && ctx.ui.popout.anchor === el) ctx.ui.popout.destroy();
      el.remove();
    },
  };
}

module.exports = { mountFloating };
