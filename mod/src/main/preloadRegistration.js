'use strict';

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };

const ORIGINAL_ARG = '--tunnel-original-preload=';

function defaultElectronId() {
  try { return require.resolve('electron'); } catch { return 'electron'; }
}

/** Adds our preload to one session. Returns the method used. Throws on failure (callers catch). */
function addToSession(ses, preloadPath) {
  if (typeof ses.registerPreloadScript === 'function') {
    ses.registerPreloadScript({ type: 'frame', id: 'tunnel', filePath: preloadPath });
    return 'registerPreloadScript';
  }
  if (typeof ses.setPreloads === 'function' && typeof ses.getPreloads === 'function') {
    const current = ses.getPreloads() || [];
    if (!current.includes(preloadPath)) ses.setPreloads([...current, preloadPath]);
    return 'setPreloads';
  }
  return null;
}

/**
 * BetterDiscord-style fallback for an Electron that has neither registerPreloadScript nor setPreloads:
 * replaces the cached 'electron' module with a copy whose BrowserWindow puts our preload in place of the
 * page's one and passes the original path on, so preload.js can load it first.
 */
function wrapBrowserWindow({ electron, preloadPath, moduleCache, electronId }) {
  const entry = moduleCache && moduleCache[electronId];
  if (!entry || !entry.exports) return false;
  const real = entry.exports;
  const Base = real.BrowserWindow || (electron && electron.BrowserWindow);
  if (typeof Base !== 'function') return false;

  class TunnelBrowserWindow extends Base {
    constructor(options, ...rest) {
      let opts = options;
      try {
        const wp = options && options.webPreferences;
        if (wp && wp.preload) {
          const extra = Array.isArray(wp.additionalArguments) ? wp.additionalArguments : [];
          opts = {
            ...options,
            webPreferences: { ...wp, preload: preloadPath, additionalArguments: [...extra, ORIGINAL_ARG + wp.preload] },
          };
        }
      } catch (e) {
        log('preload swap failed', e);
        opts = options;
      }
      super(opts, ...rest);
    }
  }

  // Shallow copy with lazy getters: Electron's exports are getters, touching all of them would load every module.
  const copy = {};
  for (const key of Object.getOwnPropertyNames(real)) {
    if (key === 'BrowserWindow') continue;
    Object.defineProperty(copy, key, { enumerable: true, configurable: true, get: () => real[key] });
  }
  Object.defineProperty(copy, 'BrowserWindow', { enumerable: true, configurable: true, value: TunnelBrowserWindow });
  entry.exports = copy;
  if (entry.exports !== copy) return false;
  return true;
}

/**
 * Registers preload.js for Discord's pages. Never throws.
 * App ready (the normal case) → done synchronously and the method name is returned; otherwise a Promise
 * of the method name is returned and the work happens on 'ready'.
 */
function registerPreload({ app, session, preloadPath, electron, moduleCache = require.cache, electronId = defaultElectronId() } = {}) {
  function apply() {
    let method;
    try {
      method = addToSession(session.defaultSession, preloadPath);
    } catch (e) {
      log('preload registration failed', e);
      return 'none';
    }
    if (method) {
      try {
        app.on('session-created', (ses) => {
          try { addToSession(ses, preloadPath); } catch (e) { log('preload registration on new session failed', e); }
        });
      } catch (e) { log('session-created hook failed', e); }
      return method;
    }
    try {
      if (wrapBrowserWindow({ electron, preloadPath, moduleCache, electronId })) return 'browserWindowWrap';
    } catch (e) { log('BrowserWindow wrap failed', e); }
    log('no way to add the preload; panel absent this session');
    return 'none';
  }

  try {
    if (!app || !session) return 'none';
    if (app.isReady()) return apply();
    return new Promise((resolve) => {
      try {
        app.once('ready', () => { try { resolve(apply()); } catch { resolve('none'); } });
      } catch (e) { log('ready hook failed', e); resolve('none'); }
    });
  } catch (e) {
    log('registerPreload failed', e);
    return 'none';
  }
}

module.exports = { registerPreload, ORIGINAL_ARG };
