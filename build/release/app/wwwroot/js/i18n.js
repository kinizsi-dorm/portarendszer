let dict = {};
let en = {};
export let lang = 'en';

async function load(l) {
  const r = await fetch('/i18n/' + l + '.json', { cache: 'no-cache' });
  if (!r.ok) throw new Error('i18n ' + l);
  return r.json();
}

export function storedLang() {
  try { return localStorage.getItem('lang') || 'en'; } catch (e) { return 'en'; }
}
export function storeLang(l) {
  try { localStorage.setItem('lang', l); } catch (e) { /* ignore */ }
}

export async function loadI18n(l) {
  lang = l === 'hu' ? 'hu' : 'en';
  en = await load('en');
  dict = lang === 'en' ? en : await load(lang);
  document.documentElement.lang = lang;
}

function fmt(s, params) {
  return s.replace(/(\s*:?\s*)\{(\w+)\}/g, (m, pre, name) => {
    const v = params ? params[name] : undefined;
    if (v === undefined || v === null || v === '') return '';
    return pre + v;
  });
}

// lookup: user language, then English, then the key itself
export function t(key, params) {
  return fmt(dict[key] ?? en[key] ?? key, params);
}
// always English (Admin Log page)
export function tEn(key, params) {
  return fmt(en[key] ?? key, params);
}
export function hasKey(key) {
  return key in dict || key in en;
}

export function apply(root = document) {
  document.title = t('app.title');
  root.querySelectorAll('[data-i18n]').forEach((n) => { n.textContent = t(n.dataset.i18n); });
  root.querySelectorAll('[data-i18n-placeholder]').forEach((n) => { n.placeholder = t(n.dataset.i18nPlaceholder); });
  root.querySelectorAll('[data-i18n-title]').forEach((n) => { n.title = t(n.dataset.i18nTitle); });
  root.querySelectorAll('[data-i18n-label]').forEach((n) => { n.setAttribute('aria-label', t(n.dataset.i18nLabel)); });
}
