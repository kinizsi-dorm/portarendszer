import { api, ApiError } from './api.js';
import { t, apply, loadI18n, storeLang, lang } from './i18n.js';
import { onWs, startWs } from './ws.js';

/* ---------- DOM helper ---------- */
export function h(tag, props, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') e.className = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'text') e.textContent = v;
    else if (k === 'dataset') Object.assign(e.dataset, v);
    else if (v === true) e.setAttribute(k, '');
    else if (k in e && k !== 'list' && k !== 'form') { try { e[k] = v; } catch (x) { e.setAttribute(k, v); } }
    else e.setAttribute(k, v);
  }
  add(e, kids);
  return e;
}
function add(e, kids) {
  for (const c of kids) {
    if (c === null || c === undefined || c === false) continue;
    if (Array.isArray(c)) add(e, c);
    else e.append(c instanceof Node ? c : document.createTextNode(String(c)));
  }
}
export const $ = (sel, root = document) => root.querySelector(sel);

/* ---------- dates ---------- */
const p2 = (n) => String(n).padStart(2, '0');
export function fmtDate(d) { return d.getFullYear() + '-' + p2(d.getMonth() + 1) + '-' + p2(d.getDate()); }
export function fmtLocal(d) { return fmtDate(d) + ' ' + p2(d.getHours()) + ':' + p2(d.getMinutes()); }
export function fmtFull(d) { return fmtLocal(d) + ':' + p2(d.getSeconds()); }
export const todayStr = () => fmtDate(new Date());
export const nowStr = () => fmtLocal(new Date());
export const dt16 = (s) => (s ? String(s).slice(0, 16) : '');
export const toInput = (s) => (s ? String(s).slice(0, 16).replace(' ', 'T') : '');
export const fromInput = (s) => (s ? s.replace('T', ' ').slice(0, 16) : null);
export function addDaysStr(s, n) {
  const d = new Date(s.replace(' ', 'T'));
  d.setDate(d.getDate() + n);
  return s.length > 10 ? fmtLocal(d) : fmtDate(d);
}
export function addMonthStr(dateStr, n) {
  const [y, m, d] = dateStr.split('-').map(Number);
  const target = new Date(y, m - 1 + n, 1);
  const last = new Date(target.getFullYear(), target.getMonth() + 1, 0).getDate();
  target.setDate(Math.min(d, last));
  return fmtDate(target);
}
export function norm(s) {
  return String(s ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
}

/* ---------- errors, notices ---------- */
export function errText(e, tr = t) {
  if (e instanceof ApiError) {
    let detail = e.detail;
    if (e.error === 'error.setting_invalid' && detail) detail = tr('setting.' + detail);
    return tr(e.error, { detail });
  }
  console.error(e);
  return tr('error.unknown');
}

let noticeTimer = null;
export function showNotice(text, ok = false) {
  const slot = document.getElementById('notice');
  if (!slot) return;
  clearTimeout(noticeTimer);
  slot.replaceChildren(h('div', { class: 'notice' + (ok ? ' ok' : ''), role: ok ? 'status' : 'alert' },
    h('span', {}, text),
    h('button', { class: 'btn link', type: 'button', onclick: () => slot.replaceChildren() }, t('common.dismiss'))));
  noticeTimer = setTimeout(() => slot.replaceChildren(), 10000);
}
export function clearNotice() {
  const slot = document.getElementById('notice');
  if (slot) slot.replaceChildren();
}
export const showError = (e) => showNotice(errText(e));

/* ---------- popups ---------- */
const popups = new Set();
export function popup(trigger, panel, { onOpen } = {}) {
  const p = {
    trigger, panel,
    isOpen: () => !panel.hidden,
    open() { closeAllPopups(p); panel.hidden = false; trigger.setAttribute('aria-expanded', 'true'); if (onOpen) onOpen(); },
    close() { panel.hidden = true; trigger.setAttribute('aria-expanded', 'false'); },
    destroy() { popups.delete(p); },
  };
  panel.hidden = true;
  trigger.setAttribute('aria-expanded', 'false');
  trigger.addEventListener('click', (ev) => { ev.stopPropagation(); p.isOpen() ? p.close() : p.open(); });
  popups.add(p);
  return p;
}
export function closeAllPopups(except) {
  popups.forEach((p) => { if (p !== except && p.isOpen()) p.close(); });
}
document.addEventListener('click', (ev) => {
  popups.forEach((p) => {
    if (p.isOpen() && !p.panel.contains(ev.target) && !p.trigger.contains(ev.target)) p.close();
  });
});

/* ---------- dialogs ---------- */
const dialogStack = [];
document.addEventListener('keydown', (ev) => {
  if (ev.key !== 'Escape') return;
  let any = false;
  popups.forEach((p) => { if (p.isOpen()) { p.close(); any = true; } });
  if (any) return;
  const top = dialogStack[dialogStack.length - 1];
  if (top) top.cancel();
});

let dlgId = 0;
// buttons: [{label, kind:'primary'|'danger'|'plain', onClick(dlg), id}]; default Cancel is added by caller
export function openDialog({ title, content, buttons, wide, onClose }) {
  const id = 'dlg' + (++dlgId);
  const err = h('div', { class: 'dlg-err err-text', role: 'alert', hidden: true });
  const btnEls = new Map();
  const dlg = {
    el: null,
    err,
    error(msg) { err.textContent = msg || ''; err.hidden = !msg; },
    setButton(bid, props) {
      const b = btnEls.get(bid);
      if (!b) return;
      if ('label' in props) b.textContent = props.label;
      if ('disabled' in props) b.disabled = props.disabled;
    },
    close() {
      const i = dialogStack.indexOf(dlg);
      if (i >= 0) dialogStack.splice(i, 1);
      overlay.remove();
      if (onClose) onClose();
    },
    cancel() {
      const c = buttons.find((b) => b.cancel);
      if (c) c.el.click(); else dlg.close();
    },
  };
  buttons.forEach((b) => {
    const el = h('button', {
      type: 'button', class: 'btn' + (b.kind && b.kind !== 'primary' ? ' ' + b.kind : ''),
      onclick: async () => {
        if (el.disabled) return;
        el.disabled = true;
        let keep = false;
        try {
          dlg.error('');
          keep = (await b.onClick(dlg)) === 'lock';
        } catch (e) {
          dlg.error(errText(e));
        } finally {
          el.disabled = keep;
        }
      },
    }, b.label);
    b.el = el;
    btnEls.set(b.id || b.label, el);
  });
  const box = h('div', { class: 'dlg' + (wide ? ' wide' : ''), role: 'dialog', 'aria-modal': 'true', 'aria-labelledby': id },
    h('h2', { class: 'dlg-title', id }, title),
    h('div', { class: 'dlg-body' }, content, err),
    h('div', { class: 'dlg-btns' }, buttons.map((b) => b.el)));
  const overlay = h('div', { class: 'overlay' }, box);
  dlg.el = box;
  document.body.append(overlay);
  dialogStack.push(dlg);
  const first = box.querySelector('input:not([type=hidden]):not(:disabled), select:not(:disabled), textarea');
  (first || box.querySelector('.dlg-btns button')).focus();
  return dlg;
}

export function cancelButton(label = t('common.cancel')) {
  return { id: 'cancel', label, kind: 'plain', cancel: true, onClick: (d) => d.close() };
}

// Save / Cancel dialog; save(dlg) does the work and calls dlg.close() on success
export function formDialog({ title, content, save, wide, onClose, saveLabel }) {
  return openDialog({
    title, content, wide, onClose,
    buttons: [cancelButton(), { id: 'save', label: saveLabel || t('common.save'), onClick: save }],
  });
}

export function confirmDialog(message, { danger = false } = {}) {
  return new Promise((resolve) => {
    let result = false;
    openDialog({
      title: t('app.name'),
      content: h('div', { class: 'dlg-msg' }, message),
      onClose: () => resolve(result),
      buttons: [
        { id: 'no', label: t('common.no'), kind: 'plain', cancel: true, onClick: (d) => d.close() },
        { id: 'yes', label: t('common.yes'), kind: danger ? 'danger' : 'primary', onClick: (d) => { result = true; d.close(); } },
      ],
    });
  });
}

/* ---------- form helpers ---------- */
let fieldSeq = 0;
export function field(label, control, meta) {
  const id = control.id || ('f' + (++fieldSeq));
  if (!control.id && 'id' in control) control.id = id;
  return h('div', { class: 'field' }, h('label', { for: id }, label), control, meta ? h('div', { class: 'meta' }, meta) : null);
}
export function segmented(options, value, onChange) {
  // options: [{value,label}]
  const el = h('div', { class: 'seg', role: 'group' });
  let cur = value;
  const btns = options.map((o) => h('button', {
    type: 'button', 'aria-pressed': String(o.value === cur),
    onclick: () => { if (cur !== o.value) { cur = o.value; paint(); if (onChange) onChange(cur); } },
  }, o.label));
  const paint = () => btns.forEach((b, i) => b.setAttribute('aria-pressed', String(options[i].value === cur)));
  el.append(...btns);
  return { el, get value() { return cur; } };
}
export function makeSwitch(label, onToggle) {
  let on = false;
  const el = h('button', {
    type: 'button', class: 'sw', role: 'switch', 'aria-checked': 'false', 'aria-label': label,
    onclick: () => onToggle(!on),
  });
  return {
    el,
    get on() { return on; },
    set(v) { on = !!v; el.setAttribute('aria-checked', String(on)); },
  };
}
export function debounce(fn, ms = 300) {
  let id;
  return (...a) => { clearTimeout(id); id = setTimeout(() => fn(...a), ms); };
}

/* ---------- page shell ---------- */
export function startClock(el) {
  const tick = () => { el.textContent = fmtFull(new Date()); };
  tick();
  setInterval(tick, 1000);
}

function buildUserMenu(me) {
  const slot = document.getElementById('user-slot');
  const btn = h('button', { type: 'button', class: 'ico', 'aria-haspopup': 'true' }, t('user.icon.' + me.role));
  const langs = h('span', { class: 'langs' }, ['en', 'hu'].map((l) => h('button', {
    type: 'button', 'aria-pressed': String(lang === l),
    onclick: async (ev) => {
      ev.stopPropagation();
      if (lang === l) return;
      try { await api('PUT', '/api/me/lang', { lang: l }); storeLang(l); location.reload(); } catch (e) { showError(e); }
    },
  }, t('lang.' + l))));
  const menu = h('div', { class: 'menu', role: 'menu' },
    h('div', { class: 'row' }, h('span', {}, t('user.language')), langs),
    h('button', {
      type: 'button', class: 'row',
      onclick: async () => {
        try { await api('POST', '/api/logout'); } catch (e) { /* go to login anyway */ }
        location.href = '/login.html';
      },
    }, t('user.logout')));
  slot.append(btn, menu);
  popup(btn, menu);
}

// Loads user and language, builds header user menu, footer clock, COM1 banner, WebSocket.
export async function boot() {
  const me = await api('GET', '/api/me');
  storeLang(me.lang);
  await loadI18n(me.lang);
  apply();
  buildUserMenu(me);
  startClock(document.getElementById('clock'));
  onWs((m) => {
    if (m.type === 'controllers') {
      const b = document.getElementById('com-banner');
      if (b) b.hidden = m.com_ok !== false;
    }
  });
  startWs();
  return me;
}

/* ---------- misc ---------- */
export async function checkoutVisit(v) {
  if (!(await confirmDialog(t('visit.confirm_checkout', { name: v.name, code: v.card_code })))) return false;
  try { await api('POST', '/api/visits/' + v.id + '/checkout'); } catch (e) { showError(e); }
  return true;
}
export function hex6(n) { return Number(n).toString(16).toUpperCase().padStart(6, '0'); }
export function hostText(v) {
  return [v.host_name, v.host_room].filter(Boolean).join(' ');
}
export function sizeText(bytes) {
  return bytes >= 1048576 ? t('size.mb', { n: (bytes / 1048576).toFixed(1) }) : t('size.kb', { n: Math.max(1, Math.round(bytes / 1024)) });
}
export function photoUrl(id, v) { return '/api/residents/' + id + '/photo?v=' + v; }
export function thumb(r, v) {
  return r.has_photo
    ? h('img', { class: 'thumb', src: photoUrl(r.id, v), alt: '', loading: 'lazy' })
    : h('div', { class: 'thumb empty' });
}
