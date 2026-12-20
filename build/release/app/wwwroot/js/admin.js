import { t } from './i18n.js';
import { h, boot, clearNotice, showError } from './common.js';
import { onWs, onReconnect } from './ws.js';
import { store, loadControllers, needsSend, openSendDialog } from './adm-controllers.js';

const me = await boot();

const PAGES = ['cards', 'residents', 'visits', 'log', 'controllers', 'users', 'settings'];
const loaders = {
  cards: () => import('./adm-cards.js'),
  residents: () => import('./adm-residents.js'),
  visits: () => import('./adm-visits.js'),
  log: () => import('./adm-log.js'),
  controllers: () => import('./adm-controllers.js'),
  users: () => import('./adm-users.js'),
  settings: () => import('./adm-settings.js'),
};

const nav = document.getElementById('nav');
const content = document.getElementById('content');
nav.append(...PAGES.map((p) => h('a', { href: '#' + p, dataset: { page: p } }, t('nav.' + p))));

let current = null;       // { name, api, unsubs }
let nextParams = null;
let seq = 0;

const ctx = {
  me,
  // subscribe to WebSocket messages for the lifetime of the current page
  on(fn) {
    const off = onWs(fn);
    if (current) current.unsubs.push(off);
    return off;
  },
  go(page, params) {
    nextParams = params || null;
    if (location.hash === '#' + page) show(page); else location.hash = page;
  },
};

async function show(name) {
  if (!PAGES.includes(name)) name = 'cards';
  const my = ++seq;
  if (current) {
    current.unsubs.forEach((f) => f());
    if (current.api && current.api.destroy) current.api.destroy();
  }
  current = null;
  clearNotice();
  nav.querySelectorAll('a').forEach((a) => {
    if (a.dataset.page === name) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
  });
  content.replaceChildren();
  const params = nextParams;
  nextParams = null;
  let mod;
  try { mod = await loaders[name](); } catch (e) { console.error(e); showError(e); return; }
  if (my !== seq) return;
  current = { name, api: null, unsubs: [] };
  current.api = mod.mount(content, ctx, params) || null;
}
window.addEventListener('hashchange', () => show(location.hash.slice(1)));

/* ---- pending banner ---- */
const banner = document.getElementById('pending-banner');
const paintBanner = () => { banner.hidden = !needsSend(); };
store.listeners.add(paintBanner);
document.getElementById('pending-send').addEventListener('click', () => openSendDialog());

onReconnect(() => {
  loadControllers().catch(() => {});
  if (current && current.api && current.api.reload) current.api.reload();
});

loadControllers().catch(showError);
show(location.hash.slice(1));
