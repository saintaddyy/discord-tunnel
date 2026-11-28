'use strict';

/** Discord web origins whose top frame may use the Tunnel bridge. preload.js keeps its own copy of this list. */
const ALLOWED_ORIGINS = Object.freeze(['https://discord.com', 'https://ptb.discord.com', 'https://canary.discord.com']);

function originOf(url) {
  try { return new URL(url).origin; } catch { return null; }
}

function isAllowedOrigin(url) {
  const o = typeof url === 'string' ? originOf(url) : null;
  return o !== null && ALLOWED_ORIGINS.includes(o);
}

/**
 * A window that gets the panel: allowed origin, and not Discord's call pop-out or overlay windows
 * (same origin, but no user area).
 */
function isAllowedUrl(url) {
  if (!isAllowedOrigin(url)) return false;
  const p = new URL(url).pathname;
  return !(p.startsWith('/popout') || p.startsWith('/overlay'));
}

/**
 * Same frame? Electron hands out one WebFrameMain object per frame, so identity is the normal case. The ids are
 * compared too, so a second wrapper object for the very same frame would not get every command refused.
 */
function isSameFrame(a, b) {
  if (!a || !b) return false;
  if (a === b) return true;
  return Number.isInteger(a.frameTreeNodeId) && a.frameTreeNodeId === b.frameTreeNodeId
    && Number.isInteger(a.processId) && a.processId === b.processId
    && Number.isInteger(a.routingId) && a.routingId === b.routingId;
}

/** IPC sender check: the message comes from the top frame of a Discord page. */
function isAllowedSender(event) {
  try {
    const frame = event && event.senderFrame;
    if (!frame) return false;
    if (!event.sender || !isSameFrame(frame, event.sender.mainFrame)) return false;
    return isAllowedOrigin(frame.url);
  } catch {
    return false;
  }
}

module.exports = { ALLOWED_ORIGINS, isAllowedUrl, isAllowedSender };
