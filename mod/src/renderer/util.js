'use strict';
// Small helpers shared by renderer modules. Nothing here touches the network.

const SVG_NS = 'http://www.w3.org/2000/svg';

function logError(e) {
  try { console.warn('[tunnel]', e); } catch { /* console gone */ }
}

/** Wraps a callback so a throw is logged with [tunnel] and swallowed (never breaks Discord). */
function safe(fn) {
  return function safeCallback(...args) {
    try {
      const r = fn.apply(this, args);
      if (r && typeof r.then === 'function') r.then(undefined, logError);
      return r;
    } catch (e) {
      logError(e);
      return undefined;
    }
  };
}

/**
 * Tiny element builder: h(doc, 'div', { class: 'x', onclick: fn, 'aria-label': '…' }, child, 'text', …).
 * Event handlers are wrapped in safe(). null/false children are skipped.
 */
function h(doc, tag, attrs, ...children) {
  const el = doc.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), safe(v));
    else if (k === 'class') el.className = v;
    else if (k === 'text') el.textContent = v;
    else el.setAttribute(k, v === true ? '' : String(v));
  }
  append(el, children);
  return el;
}

function append(el, children) {
  for (const c of children.flat(Infinity)) {
    if (c === null || c === undefined || c === false) continue;
    el.append(typeof c === 'string' || typeof c === 'number' ? String(c) : c);
  }
  return el;
}

/** Replaces all children of el. */
function setChildren(el, ...children) {
  el.textContent = '';
  return append(el, children);
}

/** "general (ALT3)" → "ALT3"; "general" → "general". Short label for the narrow call-bar plate. */
function shortStrategyName(id) {
  if (typeof id !== 'string') return '';
  const m = /\(([^()]+)\)\s*$/.exec(id);
  return m ? m[1] : id;
}

module.exports = { SVG_NS, logError, safe, h, append, setChildren, shortStrategyName };
