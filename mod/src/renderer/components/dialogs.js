'use strict';
// Discord-looking toast and confirm modal (instead of the browser's alert/confirm boxes).
const { h, safe } = require('../util.js');
const { icon } = require('./icons.js');
const { button } = require('./controls.js');

function createToaster(document, window, { durationMs = 4000 } = {}) {
  let layer = null;
  /** kind 'error' gets Discord's failure look (red mark) and is announced at once; anything else is a plain notice. */
  return function toast(message, kind) {
    const error = kind === 'error';
    if (!layer || !layer.isConnected) {
      layer = h(document, 'div', { class: 'tunnel-layer tunnel-toasts', 'aria-live': 'polite' });
      document.body.append(layer);
    }
    const el = h(document, 'div', { class: 'tunnel-toast' + (error ? ' tunnel-toast--error' : ''), role: error ? 'alert' : 'status' },
      h(document, 'span', { class: 'tunnel-toast-icon' }, error ? icon(document, 'cross', 12) : icon(document, 'shield', 16)),
      h(document, 'span', { text: String(message) }));
    layer.append(el);
    while (layer.children.length > 3) layer.firstChild.remove();
    window.setTimeout(safe(() => {
      el.classList.add('tunnel-toast--leaving');
      window.setTimeout(safe(() => { el.remove(); if (layer && !layer.firstChild) { layer.remove(); layer = null; } }), 200);
    }), durationMs);
  };
}

/** confirm(message) → Promise<boolean>; Escape / backdrop = no, Enter = yes. */
function createConfirm(document, t) {
  return function confirm(message) {
    return new Promise((resolve) => {
      let done = false;
      const finish = (v) => {
        if (done) return;
        done = true;
        document.removeEventListener('keydown', onKey, true);
        layer.remove();
        resolve(v);
      };
      const onKey = safe((e) => {
        if (e.key === 'Escape') { e.stopPropagation(); e.preventDefault(); finish(false); }
        else if (e.key === 'Enter') { e.stopPropagation(); e.preventDefault(); finish(true); }
      });
      const yes = button(document, { role: 'confirmYes', look: 'brand', text: t('confirmYes'), onClick: () => finish(true) });
      const modal = h(document, 'div', { class: 'tunnel-modal', role: 'alertdialog', 'aria-modal': 'true', 'aria-label': t('title') },
        h(document, 'div', { class: 'tunnel-modal-body' },
          h(document, 'h2', { class: 'tunnel-modal-title' }, icon(document, 'shield', 20), h(document, 'span', { text: t('title') })),
          h(document, 'p', { class: 'tunnel-modal-text', text: String(message) })),
        h(document, 'div', { class: 'tunnel-modal-footer' },
          button(document, { role: 'confirmNo', look: 'link', text: t('confirmNo'), onClick: () => finish(false) }), yes));
      const backdrop = h(document, 'div', { class: 'tunnel-backdrop', onclick: () => finish(false) });
      const layer = h(document, 'div', { class: 'tunnel-layer tunnel-layer--modal' }, backdrop, modal);
      document.body.append(layer);
      document.addEventListener('keydown', onKey, true);
      try { yes.focus(); } catch { /* */ }
    });
  };
}

module.exports = { createToaster, createConfirm };
