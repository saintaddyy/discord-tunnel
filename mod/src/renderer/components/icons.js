'use strict';
// Inline SVG icons (24×24 grid, currentColor). Built with createElementNS — nothing is ever fetched.
const { SVG_NS } = require('../util.js');

const ICONS = {
  // Shield with a check cut out (even-odd fill), the Tunnel mark.
  shield: { fill: ['M12 2.2 4.5 5.1v5.7c0 4.9 3.2 9.4 7.5 10.9 4.3-1.5 7.5-6 7.5-10.9V5.1L12 2.2Z'
    + 'M10.6 15.6 7.3 12.3l1.4-1.4 1.9 1.9 4.7-4.7 1.4 1.4-6.1 6.1Z'], evenodd: true },
  chevron: { stroke: ['M7 10l5 5 5-5'] },
  close: { stroke: ['M6.5 6.5l11 11M17.5 6.5l-11 11'] },
  check: { stroke: ['M6 12.5l3.8 3.8L18 8'] },
  cross: { stroke: ['M8 8l8 8M16 8l-8 8'] },
  bolt: { fill: ['M13.2 2 4.8 13.4h6.1L10 22l8.4-11.4h-6.1L13.2 2Z'] },
  refresh: { stroke: ['M19.5 12a7.5 7.5 0 1 1-2.2-5.3', 'M19.5 4.5v4.2h-4.2'] },
  download: { stroke: ['M12 4v11', 'M7.5 10.5 12 15l4.5-4.5', 'M5 19.5h14'] },
  pulse: { stroke: ['M3 12h4l2.5-6 5 12 2.5-6h4'] },
  stop: { fill: ['M7 7h10v10H7z'] },
};

function icon(document, name, size = 20, cls) {
  const def = ICONS[name] || ICONS.shield;
  const svg = document.createElementNS(SVG_NS, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', String(size));
  svg.setAttribute('height', String(size));
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('focusable', 'false');
  svg.setAttribute('class', 'tunnel-icon' + (cls ? ' ' + cls : ''));
  for (const d of def.fill || []) {
    const p = document.createElementNS(SVG_NS, 'path');
    p.setAttribute('d', d);
    p.setAttribute('fill', 'currentColor');
    if (def.evenodd) p.setAttribute('fill-rule', 'evenodd');
    svg.append(p);
  }
  for (const d of def.stroke || []) {
    const p = document.createElementNS(SVG_NS, 'path');
    p.setAttribute('d', d);
    p.setAttribute('fill', 'none');
    p.setAttribute('stroke', 'currentColor');
    p.setAttribute('stroke-width', '2');
    p.setAttribute('stroke-linecap', 'round');
    p.setAttribute('stroke-linejoin', 'round');
    svg.append(p);
  }
  return svg;
}

module.exports = { icon, ICON_NAMES: Object.keys(ICONS) };
