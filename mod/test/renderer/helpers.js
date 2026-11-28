'use strict';
// Shared test helpers (no tests here).
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const FIXTURES = path.join(__dirname, 'fixtures');

function fixture(name) {
  return fs.readFileSync(path.join(FIXTURES, name), 'utf8');
}

/** A fresh jsdom for a fixture file; returns { window, document }. */
function jsdom(name, opts) {
  const d = new JSDOM(name ? fixture(name) : '<!doctype html><html lang="en"><body></body></html>', { pretendToBeVisual: true, ...opts });
  return { window: d.window, document: d.window.document, dom: d };
}

/** Just the document of a fixture. */
function dom(name) {
  return jsdom(name).document;
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const GOLDEN = path.join(__dirname, '..', '..', '..', 'contracts', 'examples');
function goldenStatus() {
  return JSON.parse(fs.readFileSync(path.join(GOLDEN, 'event-status.json'), 'utf8')).data;
}

module.exports = { fixture, jsdom, dom, sleep, goldenStatus };
