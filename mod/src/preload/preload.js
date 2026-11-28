'use strict';
// Tunnel preload. Self-contained on purpose: a sandboxed preload cannot load other files, so this file may
// require only 'electron' and repeats the allowed origins (mod/src/main/origins.js) here.
// Exposes window.TunnelNative per the plan index, "Renderer bridge contract". Nothing on it ever rejects.

const ALLOWED_ORIGINS = ['https://discord.com', 'https://ptb.discord.com', 'https://canary.discord.com'];
const ORIGINAL_ARG = '--tunnel-original-preload=';

function install({ contextBridge, ipcRenderer, window, location }) {
  try {
    if (!window || window.top !== window) return false;
    if (!location || !ALLOWED_ORIGINS.includes(location.origin)) return false;

    const internal = (e) => ({ ok: false, error: { code: 'internal', message: String((e && e.message) || e || 'IPC failed') } });

    contextBridge.exposeInMainWorld('TunnelNative', {
      invoke(cmd, args) {
        try {
          return Promise.resolve(ipcRenderer.invoke('tunnel:invoke', cmd, args)).then((r) => r, internal);
        } catch (e) {
          return Promise.resolve(internal(e));
        }
      },
      onEvent(cb) {
        ipcRenderer.on('tunnel:event', (_event, message) => {
          try { cb({ event: message && message.event, data: message && message.data }); } catch { /* renderer's problem */ }
        });
      },
      onState(cb) {
        ipcRenderer.on('tunnel:state', (_event, state) => {
          try { cb(state); } catch { /* renderer's problem */ }
        });
      },
    });
    return true;
  } catch (e) {
    try { console.error('[tunnel] preload failed', e); } catch { /* ignore */ }
    return false;
  }
}

// BrowserWindow-wrap fallback (preloadRegistration.js): Discord's own preload was replaced by this file and
// its path passed as an argument; load it first so Discord keeps working.
try {
  const argv = typeof process !== 'undefined' && Array.isArray(process.argv) ? process.argv : [];
  const arg = argv.find((a) => typeof a === 'string' && a.startsWith(ORIGINAL_ARG));
  if (arg) {
    const originalPreload = arg.slice(ORIGINAL_ARG.length);
    require(originalPreload);
  }
} catch (e) {
  try { console.error('[tunnel] original preload failed', e); } catch { /* ignore */ }
}

try {
  const electron = require('electron');
  if (electron && electron.contextBridge && electron.ipcRenderer && typeof window !== 'undefined') {
    install({ contextBridge: electron.contextBridge, ipcRenderer: electron.ipcRenderer, window, location: window.location });
  }
} catch { /* not in Electron (tests) */ }

if (typeof module !== 'undefined' && module.exports) module.exports = { install };
