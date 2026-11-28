'use strict';
// Shared building blocks styled like Discord's own controls.
const { h } = require('../util.js');
const { icon } = require('./icons.js');

/** Discord-style switch: <button role="switch" aria-checked> with a knob that shows ✓ / ✕. */
function createSwitch(document, { role, label, onToggle, small }) {
  const knob = h(document, 'span', { class: 'tunnel-switch-knob' },
    icon(document, 'check', 14, 'tunnel-switch-on'), icon(document, 'cross', 14, 'tunnel-switch-off'));
  const el = h(document, 'button', {
    type: 'button', role: 'switch', class: 'tunnel-switch' + (small ? ' tunnel-switch--small' : ''),
    'data-role': role, 'aria-checked': 'false', 'aria-label': label, onclick: onToggle,
  }, knob);
  return {
    el,
    update(checked, { disabled = false, label: l } = {}) {
      el.setAttribute('aria-checked', checked ? 'true' : 'false');
      el.disabled = !!disabled;
      if (l) { el.setAttribute('aria-label', l); el.title = l; }
    },
  };
}

/** Styled native <select> with a chevron overlay (no background-image: the CSS may contain no url()). */
function createSelect(document, { role, label, onChange, cls }) {
  const select = h(document, 'select', { class: 'tunnel-select', 'data-role': role, 'aria-label': label });
  select.addEventListener('change', (e) => {
    try { onChange(select.value, e); } catch (err) { try { console.warn('[tunnel]', err); } catch { /* */ } }
  });
  const wrap = h(document, 'span', { class: 'tunnel-select-wrap' + (cls ? ' ' + cls : '') }, select,
    h(document, 'span', { class: 'tunnel-select-chevron' }, icon(document, 'chevron', 14)));
  return { el: wrap, select };
}

/** Discord button: look = 'brand' | 'secondary' | 'danger' | 'ghost'. */
function button(document, { role, look = 'secondary', text, iconName, onClick, title, disabled, small }) {
  return h(document, 'button', {
    type: 'button', class: `tunnel-btn tunnel-btn--${look}` + (small ? ' tunnel-btn--small' : ''),
    'data-role': role, title, disabled: !!disabled, onclick: onClick,
  }, iconName ? icon(document, iconName, small ? 14 : 16) : null, text ? h(document, 'span', { text }) : null);
}

function dot(document, kind) {
  return h(document, 'span', { class: 'tunnel-dot', 'data-dot': kind, 'aria-hidden': 'true' });
}

module.exports = { createSwitch, createSelect, button, dot };
