'use strict';
// Shield button in the user area, first in the mic / headphones / settings row. Colour = status dot.
const { h, safe } = require('../util.js');
const { describeStatus } = require('../statusView.js');
const { icon } = require('./icons.js');
const { togglePopout } = require('./popout.js');

function mountShield(container, ctx) {
  const { document, store, t } = ctx;
  const el = h(document, 'button', {
    type: 'button', class: 'tunnel-shield', 'data-tunnel': 'shield', 'aria-haspopup': 'dialog', 'aria-expanded': 'false',
    onclick: (e) => { e.stopPropagation(); togglePopout(el, ctx); },
  }, icon(document, 'shield', 20), h(document, 'span', { class: 'tunnel-shield-badge', 'aria-hidden': 'true' }));

  const render = safe((st) => {
    const d = describeStatus(st.conn, st.status);
    el.dataset.dot = d.dot;
    el.dataset.probing = st.status && st.status.state === 'probing' ? 'true' : 'false';
    el.setAttribute('aria-label', t('title'));
    el.title = `${t('title')} — ${t(d.key, d.params)}`;
  });

  container.insertBefore(el, container.firstChild);
  render(store.get());
  const unsubscribe = store.subscribe(render);
  return {
    el,
    destroy() {
      unsubscribe();
      if (ctx.ui && ctx.ui.popout && ctx.ui.popout.anchor === el) ctx.ui.popout.destroy();
      el.remove();
    },
  };
}

module.exports = { mountShield };
