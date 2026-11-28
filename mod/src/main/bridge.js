'use strict';
const { ERROR_CODES } = require('../shared/protocol.js');
const { validateArgs } = require('./validate.js');
const { isAllowedSender } = require('./origins.js');

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };

/** Commands the renderer may send. hello and reportProbeResult are main-process only. */
const RENDERER_COMMANDS = Object.freeze(['getStatus', 'setEnabled', 'selectStrategy', 'startProbe', 'setSetting',
  'checkUpdate', 'installUpdate', 'buildDiagnostics', 'stopConflict', 'reportVoice']);

const DIAG_NAME = /^Tunnel-diagnostics-[0-9T-]+\.zip$/;

const fail = (code, message) => ({ ok: false, error: { code: String(code), message: String(message) } });

/**
 * Renderer → main → pipe. The 'tunnel:invoke' handler never throws and never rejects: it resolves with
 * { ok: true, result? } or { ok: false, error: { code, message } } (plan index, "Renderer bridge contract").
 */
function createBridge({ ipcMain, client, fs, path, desktopDir, programDataDir }) {
  const contents = new Set();
  const diagDir = path.resolve(path.join(programDataDir, 'Tunnel', 'diagnostics'));

  async function copyDiagnostics(result) {
    const zipPath = result && result.zipPath;
    if (typeof zipPath !== 'string' || !path.isAbsolute(zipPath)) return fail(ERROR_CODES.badRequest, 'Unexpected diagnostics path');
    const resolved = path.resolve(zipPath);
    const name = path.basename(resolved);
    if (path.dirname(resolved).toLowerCase() !== diagDir.toLowerCase() || !DIAG_NAME.test(name)) {
      return fail(ERROR_CODES.badRequest, 'Unexpected diagnostics path');
    }
    const desktopPath = path.join(desktopDir, name);
    try {
      await fs.promises.copyFile(resolved, desktopPath);
    } catch (e) {
      return fail(ERROR_CODES.internal, `Could not copy diagnostics to the desktop: ${e && e.message}`);
    }
    return { ok: true, result: { desktopPath } };
  }

  async function handle(event, cmd, args) {
    if (!isAllowedSender(event)) return fail(ERROR_CODES.badRequest, 'Sender not allowed');
    if (typeof cmd !== 'string' || !RENDERER_COMMANDS.includes(cmd)) return fail(ERROR_CODES.badRequest, 'Command not allowed');
    if (!validateArgs(cmd, args)) return fail(ERROR_CODES.badRequest, 'Invalid arguments');
    const forwarded = args === undefined || Object.keys(args).length === 0 ? undefined : args;
    let result;
    try {
      result = await client.request(cmd, forwarded);
    } catch (e) {
      const code = e && typeof e.code === 'string' ? e.code : ERROR_CODES.internal;
      const message = e && typeof e.message === 'string' ? e.message : String(e);
      return fail(code, message);
    }
    if (cmd === 'buildDiagnostics') return copyDiagnostics(result);
    return result === undefined ? { ok: true } : { ok: true, result };
  }

  ipcMain.handle('tunnel:invoke', async (event, cmd, args) => {
    try {
      return await handle(event, cmd, args);
    } catch (e) {
      log('bridge handler failed', e);
      return fail(ERROR_CODES.internal, (e && e.message) || 'Internal error');
    }
  });

  function broadcast(channel, payload) {
    for (const wc of contents) {
      try {
        if (typeof wc.isDestroyed === 'function' && wc.isDestroyed()) { contents.delete(wc); continue; }
        wc.send(channel, payload);
      } catch (e) {
        log('broadcast failed', e && e.message);
      }
    }
  }

  return {
    broadcastEvent(message) {
      try { broadcast('tunnel:event', { event: message.event, data: message.data }); } catch (e) { log('broadcastEvent failed', e); }
    },
    broadcastState(state) { broadcast('tunnel:state', state); },
    addWebContents(wc) {
      try {
        if (!wc) return;
        if (!contents.has(wc)) {
          contents.add(wc);
          wc.once('destroyed', () => contents.delete(wc));
        }
        // Called after every injection (also after a page reload). States are otherwise sent only on change, so a
        // change that fell between the page's first getStatus and this call would be lost; a repeated state is a
        // no-op for the renderer.
        const state = client && client.state;
        if (typeof state === 'string') wc.send('tunnel:state', state);
      } catch (e) { log('addWebContents failed', e); }
    },
  };
}

module.exports = { createBridge, RENDERER_COMMANDS };
