import { get, post, put } from './api.js';
import { t, hasKey } from './i18n.js';
import { h, makeSwitch, confirmDialog, openDialog, cancelButton, showError, dt16 } from './common.js';
import { createTable } from './table.js';
import { onWs } from './ws.js';
import { btn } from './adm-util.js';

/* ---- shared controller state (banner, controllers page, send dialog) ---- */
export const store = { list: [], listeners: new Set() };
const notify = () => store.listeners.forEach((f) => f());

export async function loadControllers() {
  store.list = await get('/api/controllers');
  notify();
}
export const needsSend = () => store.list.some((c) => c.enabled && c.download_pending);

const progress = new Map();

onWs((m) => {
  if (m.type === 'controllers') {
    let unknown = false;
    (m.controllers || []).forEach((u) => {
      const c = store.list.find((x) => x.id === u.id);
      if (c) Object.assign(c, { enabled: u.enabled, online: u.online, download_pending: u.download_pending, last_reply: u.last_reply });
      else unknown = true;
    });
    if (unknown) loadControllers().catch(() => {}); else notify();
  } else if (m.type === 'download') {
    progress.set(m.controller_id, m);
    progressListeners.forEach((f) => f(m.controller_id));
  }
});
const progressListeners = new Set();

export function stateOf(c) {
  if (!c.enabled) return 'off';
  if (!c.online) return 'offline';
  if (c.download_pending) return 'pending';
  return 'online';
}
const nameOf = (c) => (hasKey('controller.' + c.id) ? t('controller.' + c.id) : c.name);

/* ---- send dialog ---- */
export function openSendDialog() {
  const list = store.list.filter((c) => c.enabled);
  list.forEach((c) => { const p = progress.get(c.id); if (p && p.done) progress.delete(c.id); });
  let started = false;
  const rows = list.map((c) => {
    const box = h('input', { type: 'checkbox', checked: !!c.download_pending, id: 'dl' + c.id });
    const status = h('span', {});
    const bar = h('div', {});
    const el = h('div', { class: 'dl-row' },
      h('div', { class: 'head' }, h('label', { for: 'dl' + c.id }, box, nameOf(c)), status),
      h('div', { class: 'progress', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': '100' }, bar));
    return { c, box, status, bar, el };
  });
  const paint = (id) => {
    const r = rows.find((x) => x.c.id === id);
    if (!r) return;
    const p = progress.get(id);
    r.status.className = '';
    if (!p) { r.status.textContent = ''; r.bar.style.width = '0'; return; }
    let pct = p.percent > 0 ? p.percent : Math.round((p.step / (p.steps || 28)) * 100);
    if (p.done && !p.error) pct = 100;
    r.bar.style.width = pct + '%';
    if (p.error) { r.status.textContent = t(p.error); r.status.className = 'bad'; }
    else if (p.done) { r.status.textContent = t('download.done'); r.status.className = 'ok'; }
    else r.status.textContent = p.percent > 0 ? t('download.percent', { percent: p.percent }) : t('download.step', { step: p.step, steps: p.steps });
  };
  const on = (id) => paint(id);
  progressListeners.add(on);
  const anyTick = () => rows.some((r) => r.box.checked);
  const content = h('div', {}, h('div', { class: 'dl-row' }, t('controllers.send_warning')), rows.map((r) => r.el));
  const dlg = openDialog({
    title: t('controllers.send'),
    content,
    onClose: () => progressListeners.delete(on),
    buttons: [
      cancelButton(),
      {
        id: 'start', label: t('common.start'),
        onClick: async (d) => {
          const ids = rows.filter((r) => r.box.checked).map((r) => r.c.id);
          if (!ids.length) return;
          await post('/api/controllers/download', { controller_ids: ids });
          started = true;
          rows.forEach((r) => { r.box.disabled = true; });
          d.setButton('cancel', { label: t('common.close') });
          return 'lock';
        },
      },
    ],
  });
  // keep Start enabled only while something is ticked and nothing was started
  const syncStart = () => { if (!started) dlg.setButton('start', { disabled: !anyTick() }); };
  rows.forEach((r) => r.box.addEventListener('change', syncStart));
  rows.forEach((r) => paint(r.c.id));
  syncStart();
}

/* ---- Controllers page ---- */
export function mount(root) {
  const table = createTable([
    { label: t('controllers.name'), render: nameOf, sort: nameOf },
    { key: 'address', label: t('controllers.address') },
    {
      label: t('controllers.state'), sort: (c) => stateOf(c),
      render: (c) => { const s = stateOf(c); return h('span', { class: 'state ' + s }, t('controllers.state.' + s)); },
    },
    { label: t('controllers.last_reply'), render: (c) => dt16(c.last_reply), sort: (c) => c.last_reply || '' },
    { label: t('controllers.clock'), render: (c) => dt16(c.clock), sort: (c) => c.clock || '' },
    { key: 'model', label: t('controllers.model') },
    { label: t('controllers.pending'), render: (c) => (c.download_pending ? t('common.yes') : t('common.no')), sort: (c) => (c.download_pending ? 1 : 0) },
    {
      label: t('controllers.enabled'), sortable: false,
      render: (c) => {
        const sw = makeSwitch(t('controllers.enabled'), async (on) => {
          if (!on && !(await confirmDialog(t('controllers.confirm_off', { name: nameOf(c) })))) return;
          try { await put('/api/controllers/' + c.id + '/enabled', { enabled: on }); await loadControllers(); } catch (e) { showError(e); }
        });
        sw.set(c.enabled);
        return sw.el;
      },
    },
  ], { pageSize: 0 });

  const paint = () => table.setRows(store.list);
  store.listeners.add(paint);
  root.append(
    table.el,
    h('div', { class: 'under toolbar' },
      btn(t('controllers.send'), '', () => openSendDialog()),
      btn(t('controllers.sync'), 'plain', async () => {
        try { await post('/api/controllers/sync-clock'); } catch (e) { showError(e); }
      })));
  const reload = async () => { try { await loadControllers(); } catch (e) { showError(e); } };
  const timer = setInterval(reload, 30000);
  paint();
  reload();
  return { reload, destroy() { store.listeners.delete(paint); clearInterval(timer); } };
}
