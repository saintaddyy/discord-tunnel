'use strict';
// Tunnel entry point, required by the patch line in Discord's discord_desktop_core\index.js.
// Must never throw and never delay Discord.
try {
  if (!global.__tunnelLoaded) {
    global.__tunnelLoaded = true;
    require('./main/start.js').start(require('electron'));
  }
} catch (e) {
  try { console.error('[tunnel]', e); } catch { /* ignore */ }
}
