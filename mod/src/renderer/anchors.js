'use strict';
// Every guess about Discord's DOM lives here, so a Discord UI change is a one-file fix.
// Discord's class names are hashed ("panels_a4d4d9"); only the readable prefix is matched.

const SELECTORS = Object.freeze({
  panels: 'section[class*="panels_"]',
  rtcStatus: '[class*="rtcConnectionStatus"]',
  actionButtons: '[class*="actionButtons_"]',
  avatarWrapper: '[class*="avatarWrapper_"]',
  userButtons: '[class*="buttons_"]',
});

/** The voice-connection panel and the element the plate goes in front of (the call buttons), or null. */
function findVoicePanel(document) {
  try {
    // Start from the (cheap, tag-qualified) panels section: this runs on every DOM-mutation tick, and an
    // attribute-substring search over all of Discord's DOM would be the expensive way to find the same element.
    const panels = document.querySelector(SELECTORS.panels);
    if (!panels) return null;
    const status = panels.querySelector(SELECTORS.rtcStatus);
    if (!status) return null;
    let panel = status;
    while (panel.parentElement && !panel.parentElement.matches(SELECTORS.panels)) panel = panel.parentElement;
    if (!panel.parentElement) return null;
    const before = panel.querySelector(SELECTORS.actionButtons) || panel.firstElementChild;
    if (!before) return null;
    return { panel, before };
  } catch {
    return null;
  }
}

/** The mic / headphones / settings button row of the user area, or null. */
function findUserAreaButtons(document) {
  try {
    const panels = document.querySelector(SELECTORS.panels);
    if (!panels) return null;
    for (const avatar of panels.querySelectorAll(SELECTORS.avatarWrapper)) {
      const parent = avatar.parentElement;
      if (!parent) continue;
      for (const sib of parent.children) {
        if (sib !== avatar && sib.matches(SELECTORS.userButtons)) return sib;
      }
    }
    return null;
  } catch {
    return null;
  }
}

module.exports = { SELECTORS, findVoicePanel, findUserAreaButtons };
