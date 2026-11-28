'use strict';
const { findVoicePanel, findUserAreaButtons } = require('./anchors.js');
const { logError } = require('./util.js');

/**
 * Keeps our elements in Discord's DOM: exactly one plate while a voice panel exists, exactly one shield in the
 * user area, and a floating button if the user area has not been found fallbackDelayMs after start.
 * mount* callbacks return { el, destroy() } (or anything with .el); a throw is logged and retried on the next tick.
 */
function createMounter({ document, window, mountPlate, mountShield, mountFloating, onTick,
  fallbackDelayMs = 10000, coalesceMs = 100 }) {
  const setT = (fn, ms) => window.setTimeout(fn, ms);
  const clearT = (id) => window.clearTimeout(id);

  let observer = null;
  let pending = null;
  let fallbackTimer = null;
  let startedAt = 0;
  let running = false;
  let plate = null; // { handle, panel }
  let shield = null; // { handle, container }
  let floating = null; // { handle }

  const destroy = (h) => {
    try {
      if (h && typeof h.destroy === 'function') h.destroy();
      else if (h && h.el) h.el.remove();
    } catch (e) { logError(e); }
  };
  const alive = (h, inside) => !!(h && h.el && h.el.isConnected && (!inside || inside.contains(h.el)));

  function tick() {
    pending = null;
    if (!running) return;

    try {
      const vp = findVoicePanel(document);
      if (vp) {
        if (!plate || plate.panel !== vp.panel || !alive(plate.handle, vp.panel)) {
          if (plate) destroy(plate.handle);
          plate = null;
          const handle = mountPlate(vp.panel, vp.before);
          if (handle) plate = { handle, panel: vp.panel };
        }
      } else if (plate) {
        destroy(plate.handle);
        plate = null;
      }
    } catch (e) { logError(e); }

    try {
      const buttons = findUserAreaButtons(document);
      if (buttons) {
        if (!shield || shield.container !== buttons || !alive(shield.handle, buttons)) {
          if (shield) destroy(shield.handle);
          shield = null;
          const handle = mountShield(buttons);
          if (handle) shield = { handle, container: buttons };
        }
        if (floating) { destroy(floating.handle); floating = null; }
      } else {
        if (shield) { destroy(shield.handle); shield = null; }
        const due = Date.now() - startedAt >= fallbackDelayMs;
        if (due && (!floating || !alive(floating.handle))) {
          if (floating) destroy(floating.handle);
          floating = null;
          const handle = mountFloating();
          if (handle) floating = { handle };
        }
      }
    } catch (e) { logError(e); }

    if (onTick) {
      try { onTick(); } catch (e) { logError(e); }
    }
  }

  function schedule() {
    if (!running || pending !== null) return;
    pending = setT(tick, coalesceMs);
  }

  return {
    start() {
      if (running) return;
      running = true;
      startedAt = Date.now();
      try {
        observer = new window.MutationObserver(schedule);
        observer.observe(document.body, { childList: true, subtree: true });
        // Discord's locale lives on <html lang>; the same observer re-renders on a language switch.
        observer.observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
      } catch (e) { logError(e); }
      fallbackTimer = setT(() => { fallbackTimer = null; schedule(); }, fallbackDelayMs);
      tick();
    },
    stop() {
      running = false;
      try { if (observer) observer.disconnect(); } catch (e) { logError(e); }
      observer = null;
      if (pending !== null) clearT(pending);
      if (fallbackTimer !== null) clearT(fallbackTimer);
      pending = fallbackTimer = null;
      for (const s of [plate, shield, floating]) if (s) destroy(s.handle);
      plate = shield = floating = null;
    },
    /** Forces a re-check soon (e.g. after the popout closes). */
    refresh: schedule,
  };
}

module.exports = { createMounter };
