'use strict';

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };

/**
 * Injects the renderer bundle into Discord windows on every dom-ready (also after a reload).
 * Leaves CSP and webRequest alone (spec 7.3). Never throws.
 */
function attachInjection({ app, rendererJs, rendererCss, isAllowedUrl, onInjected }) {
  app.on('web-contents-created', (_event, wc) => {
    try {
      wc.on('dom-ready', () => {
        (async () => {
          if (!isAllowedUrl(wc.getURL())) return;
          if (rendererCss) await wc.insertCSS(rendererCss);
          await wc.executeJavaScript(rendererJs);
          if (onInjected) onInjected(wc);
        })().catch((e) => log('injection failed', e && e.message));
      });
    } catch (e) {
      log('dom-ready hook failed', e);
    }
  });
}

module.exports = { attachInjection };
