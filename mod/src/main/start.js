'use strict';
const nodeFs = require('node:fs');
const nodeNet = require('node:net');
const nodePath = require('node:path');
const { MOD_VERSION, EVENTS, COMMANDS } = require('../shared/protocol.js');
const { createPipeClient } = require('./pipeClient.js');
const { createBridge } = require('./bridge.js');
const { createProbeRunner } = require('./probeRunner.js');
const { registerPreload } = require('./preloadRegistration.js');
const { attachInjection } = require('./inject.js');
const { isAllowedUrl } = require('./origins.js');

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };

function variantFromExecPath(execPath) {
  const name = typeof execPath === 'string' ? nodePath.win32.basename(execPath).toLowerCase() : '';
  if (name === 'discordptb.exe') return 'ptb';
  if (name === 'discordcanary.exe') return 'canary';
  return 'stable';
}

const str = (fn) => { try { const v = fn(); return typeof v === 'string' ? v : (v == null ? '' : String(v)); } catch { return ''; } };

function readOptional(fs, file) {
  try { return fs.readFileSync(file, 'utf8'); } catch { return null; }
}

/**
 * Main-process wiring. Called once by loader.js inside Discord's main process.
 * Order matters: the preload is registered synchronously before core.asar creates the main window.
 * Returns { client, bridge } (for tests) or null when not in the main process.
 */
function start(electron, deps = {}) {
  const {
    processType = process.type, execPath = process.execPath, env = process.env,
    fs = nodeFs, net = nodeNet, path = nodePath, baseDir = nodePath.join(__dirname, '..'), pipePath,
  } = deps;
  const make = {
    createPipeClient: deps.createPipeClient || createPipeClient,
    createBridge: deps.createBridge || createBridge,
    createProbeRunner: deps.createProbeRunner || createProbeRunner,
    registerPreload: deps.registerPreload || registerPreload,
    attachInjection: deps.attachInjection || attachInjection,
  };
  if (processType !== 'browser') return null;
  const { app, session, ipcMain } = electron;

  const rendererJs = readOptional(fs, path.join(baseDir, 'dist', 'renderer.js'));
  const rendererCss = readOptional(fs, path.join(baseDir, 'dist', 'renderer.css'));
  const ui = rendererJs !== null && rendererCss !== null;
  if (!ui) log('renderer files missing; panel disabled this session, probing still works');

  // 1. Preload first and synchronously (when the app is already ready).
  if (ui) {
    try {
      const r = make.registerPreload({ app, session, preloadPath: path.join(baseDir, 'preload', 'preload.js'), electron });
      if (r && typeof r.then === 'function') r.then((m) => log('preload:', m), () => {});
      else log('preload:', r);
    } catch (e) { log('registerPreload failed', e); }
  }

  const variant = variantFromExecPath(execPath);
  let bridge = null;
  let probeRunner = null; // created on the first probe request: keeps startup free of extra sync I/O

  const client = make.createPipeClient({
    net,
    ...(pipePath ? { pipePath } : {}),
    hello: () => ({
      variant,
      discordVersion: str(() => app.getVersion()),
      locale: str(() => app.getLocale()),
      modVersion: MOD_VERSION,
    }),
    onEvent: (message) => {
      if (message && message.event === EVENTS.probeRequest) {
        Promise.resolve()
          .then(() => {
            if (!probeRunner) probeRunner = make.createProbeRunner({ session });
            return probeRunner.run(message.data);
          })
          .then((result) => client.request(COMMANDS.reportProbeResult, result))
          .catch((e) => log('probe failed', e && (e.code || e.message)));
        return;
      }
      if (bridge) bridge.broadcastEvent(message);
    },
    onState: (state) => { if (bridge) bridge.broadcastState(state); },
  });

  try {
    let desktopDir = str(() => app.getPath('desktop'));
    if (!desktopDir) desktopDir = path.join(env.USERPROFILE || '', 'Desktop');
    bridge = make.createBridge({
      ipcMain, client, fs, path, desktopDir,
      programDataDir: env.ProgramData || 'C:\\ProgramData',
    });
  } catch (e) { log('bridge failed', e); }

  // 2. Renderer injection.
  if (ui && bridge) {
    try {
      make.attachInjection({ app, rendererJs, rendererCss, isAllowedUrl, onInjected: (wc) => bridge.addWebContents(wc) });
    } catch (e) { log('attachInjection failed', e); }
  }

  // 3. Pipe client (also serves probe requests without any UI).
  try { client.start(); } catch (e) { log('client start failed', e); }

  return { client, bridge };
}

module.exports = { start, variantFromExecPath };
