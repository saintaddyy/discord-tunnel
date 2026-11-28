'use strict';
const { logError } = require('./util.js');

/**
 * UI state: { conn: 'connecting'|'connected'|'disconnected', status: StatusDto|null, busy: boolean, locale: string }.
 * `locale` only exists so a language switch re-renders the components.
 */
function createStore(initial) {
  let state = { conn: 'connecting', status: null, busy: false, locale: '', ...initial };
  const subs = new Set();
  return {
    get: () => state,
    set(partial) {
      state = { ...state, ...partial };
      for (const fn of [...subs]) {
        try { fn(state); } catch (e) { logError(e); }
      }
    },
    subscribe(fn) {
      subs.add(fn);
      return () => subs.delete(fn);
    },
  };
}

module.exports = { createStore };
