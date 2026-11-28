'use strict';
const ru = require('./ru.js');
const en = require('./en.js');

const DICTS = { ru, en };

/** Discord's locale (document.documentElement.lang) → 'ru' | 'en'. */
function pickLocale(lang) {
  return typeof lang === 'string' && lang.toLowerCase().startsWith('ru') ? 'ru' : 'en';
}

/** getLang is re-read on every t() call, so a language switch in Discord applies on the next render. */
function createI18n(getLang) {
  function locale() {
    try { return pickLocale(getLang()); } catch { return 'en'; }
  }
  function t(key, params) {
    const dict = DICTS[locale()];
    let s = Object.prototype.hasOwnProperty.call(dict, key) ? dict[key]
      : Object.prototype.hasOwnProperty.call(en, key) ? en[key] : String(key);
    return s.replace(/\{(\w+)\}/g, (_, name) => {
      const v = params ? params[name] : undefined;
      return v === undefined || v === null ? '' : String(v);
    });
  }
  return { t, locale };
}

module.exports = { pickLocale, createI18n };
