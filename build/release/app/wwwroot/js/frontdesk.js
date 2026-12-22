import { get, post, put } from './api.js';
import { t, hasKey } from './i18n.js';
import {
  h, boot, field, segmented, makeSwitch, popup, formDialog, checkoutVisit, showError,
  dt16, nowStr, toInput, fromInput, addDaysStr, addMonthStr, todayStr, norm, thumb, photoUrl, hostText, errText,
} from './common.js';
import { combo } from './combo.js';
import { createTable } from './table.js';
import { onWs, onReconnect } from './ws.js';

await boot();
let photoV = Date.now();

/* =============== Control menu =============== */
const GROUPS = [
  { title: 'control.gate_f', gate: 1, readers: [[1, 'control.in_disabled'], [2, 'control.out_disabled']] },
  { title: 'control.gate_l', gate: 2, readers: [[3, 'control.in_disabled'], [4, 'control.out_disabled']] },
  { title: 'control.key', gate: null, readers: [[5, 'control.reader_disabled']] },
];
const doorRows = [];
const menuErr = h('div', { class: 'err-text', role: 'alert', hidden: true });

async function command(fn) {
  menuErr.hidden = true;
  try { await fn(); } catch (e) { menuErr.textContent = errText(e); menuErr.hidden = false; }
}

function buildControl() {
  const slot = document.getElementById('control-slot');
  const btn = h('button', { type: 'button', class: 'btn hdbtn caret', 'aria-haspopup': 'true' }, t('control.title'));
  const menu = h('div', { class: 'menu control-menu' });
  GROUPS.forEach((g) => {
    menu.append(h('div', { class: 'grp' }, t(g.title)));
    if (g.gate) {
      const open = h('button', { type: 'button', class: 'row', onclick: () => command(() => post('/api/gates/' + g.gate + '/open')) },
        h('span', {}, t('control.open_once')), h('span', { class: 'go', 'aria-hidden': 'true' }));
      doorRows.push({ el: open, ctrl: g.gate, kind: 'gate', btn: open });
      const sw = makeSwitch(t('control.hold'), (on) => command(() => put('/api/gates/' + g.gate + '/hold', { on })));
      const row = h('div', { class: 'row' }, h('span', {}, t('control.hold')), sw.el);
      doorRows.push({ el: row, ctrl: g.gate, kind: 'hold', sw });
      menu.append(open, row);
    }
    g.readers.forEach(([rid, label]) => {
      const sw = makeSwitch(t(label), (on) => command(() => put('/api/readers/' + rid + '/disabled', { disabled: on })));
      const row = h('div', { class: 'row' }, h('span', {}, t(label)), sw.el);
      doorRows.push({ el: row, reader: rid, kind: 'reader', sw });
      menu.append(row);
    });
  });
  menu.append(menuErr);
  slot.append(btn, menu);
  popup(btn, menu, { onOpen: () => { menuErr.hidden = true; } });
}

function applyDoors(d) {
  const gates = new Map((d.gates || []).map((g) => [g.controller_id, g]));
  const readers = new Map((d.readers || []).map((r) => [r.reader_id, r]));
  doorRows.forEach((r) => {
    let enabled = true;
    if (r.kind === 'gate') { const g = gates.get(r.ctrl); enabled = !g || g.enabled; }
    else if (r.kind === 'hold') {
      const g = gates.get(r.ctrl); enabled = !g || g.enabled; r.sw.set(g && g.held_open);
    } else {
      const rd = readers.get(r.reader); enabled = !rd || rd.enabled; r.sw.set(rd && rd.disabled);
    }
    r.el.classList.toggle('off', !enabled);
    if (r.btn) r.btn.disabled = !enabled;
    if (r.sw) r.sw.el.disabled = !enabled;
  });
}
buildControl();

/* =============== Tabs =============== */
const tabs = { visitors: 'tab-visitors', residents: 'tab-residents' };
function showTab(name) {
  Object.entries(tabs).forEach(([n, id]) => {
    const b = document.getElementById(id);
    b.setAttribute('aria-selected', String(n === name));
    document.getElementById('panel-' + n).hidden = n !== name;
  });
}
Object.entries(tabs).forEach(([n, id]) => document.getElementById(id).addEventListener('click', () => showTab(n)));

/* =============== Visitors tab =============== */
let openVisits = [];
let visitFilter = '';
const visitorsPanel = document.getElementById('panel-visitors');

function isOverdue(v) { return !!v.departure && v.departure < nowStr(); }

const visitTable = createTable([
  { key: 'card_code', label: t('col.code') },
  { key: 'name', label: t('col.name') },
  { label: t('visit.category'), render: (v) => t('visit.category.' + v.category), sort: (v) => v.category },
  { label: t('visit.host'), render: (v) => hostText(v), sort: (v) => v.host_name || '' },
  { label: t('visit.type'), render: (v) => (v.visit_type ? t('visit.type.' + v.visit_type) : ''), sort: (v) => v.visit_type || '' },
  { label: t('visit.arrival'), render: (v) => dt16(v.arrival), sort: (v) => v.arrival },
  { label: t('visit.departure'), render: (v) => (v.departure ? dt16(v.departure) : t('visit.no_end')), sort: (v) => v.departure || '9999' },
  { key: 'note', label: t('col.note'), cls: 'wide', sort: (v) => v.note || '' },
  {
    label: '', sortable: false,
    render: (v) => h('button', { type: 'button', class: 'btn link', onclick: () => checkout(v) }, t('visit.checkout')),
  },
], { pageSize: 0, rowClass: (v) => (isOverdue(v) ? 'red' : '') });

async function checkout(v) {
  if (await checkoutVisit(v)) loadVisits();
}

const filterInput = h('input', {
  type: 'text', class: 'grow', placeholder: t('visit.filter'), 'aria-label': t('visit.filter'),
  oninput: () => { visitFilter = norm(filterInput.value).trim(); paintVisits(); },
});
visitorsPanel.append(
  h('div', { class: 'toolbar' },
    h('button', { type: 'button', class: 'btn', onclick: () => openCheckin() }, t('visit.checkin')),
    h('div', { class: 'grow' }, filterInput)),
  visitTable.el);

function paintVisits() {
  const rows = visitFilter
    ? openVisits.filter((v) => norm(v.card_code).includes(visitFilter) || norm(v.name).includes(visitFilter))
    : openVisits;
  visitTable.setRows(rows);
}
async function loadVisits() {
  try { openVisits = await get('/api/visits/open'); paintVisits(); } catch (e) { showError(e); }
}
setInterval(() => visitTable.rerender(), 30000);

/* ---- check-in dialog ---- */
// Open guest cards per host: warning only, never blocks the check-in.
const DAY_MAX = 3;
const NIGHT_MAX = 1;
const openText = (r) => t('host.open', { day: r.open_day ?? 0, night: r.open_night ?? 0 });
const limitReached = (r, type) => !!r && (type === 'NIGHT' ? (r.open_night ?? 0) >= NIGHT_MAX : (r.open_day ?? 0) >= DAY_MAX);
let activeCheckin = null;

async function openCheckin() {
  let cards, residents;
  try { [cards, residents] = await Promise.all([get('/api/cards/free'), get('/api/residents')]); } catch (e) { showError(e); return; }
  const today = todayStr();
  let category = 'VISITOR';
  let visitType = 'DAY';
  let host = null;
  let depTouched = false;

  const cardSel = h('select', { id: 'ci-card' });
  const fillCards = (list, keep) => {
    cardSel.replaceChildren(...list.map((c) => h('option', { value: String(c.id) }, c.code)));
    if (keep && list.some((c) => String(c.id) === keep)) cardSel.value = keep;
  };
  fillCards(cards);

  const name = h('input', { type: 'text', id: 'ci-name', maxLength: 60 });
  const banBar = h('div', { class: 'warn', role: 'status', hidden: true });
  const limitBar = h('div', { class: 'warn', role: 'status', hidden: true, text: t('limit.bar', { day: DAY_MAX, night: NIGHT_MAX }) });
  const paintLimit = () => { limitBar.hidden = !limitReached(host, visitType); };
  const hostCombo = combo({
    items: residents,
    id: 'ci-host',
    ariaLabel: t('visit.host_search'),
    labelOf: (r) => [r.name, r.room].filter(Boolean).join(' · '),
    searchOf: (r) => r.name + ' ' + (r.room || ''),
    renderItem: (r) => [
      h('span', {}, [r.name, r.room, t('host.visits', { n: r.visits_30d ?? 0 }), openText(r)].filter(Boolean).join(' · ')),
      r.ban_until && r.ban_until >= today ? h('span', { class: 'badge' }, t('ban.badge', { date: r.ban_until })) : null,
    ],
    onChange: (r) => {
      host = r;
      const banned = r && r.ban_until && r.ban_until >= today;
      banBar.hidden = !banned;
      if (banned) banBar.textContent = t('ban.bar', { date: r.ban_until, reason: r.ban_note });
      paintLimit();
    },
  });
  const hostField = h('div', { class: 'field' }, h('label', { for: 'ci-host' }, t('visit.host_search')), hostCombo.el, banBar, limitBar);

  const typeSeg = segmented([{ value: 'DAY', label: t('visit.type.DAY') }, { value: 'NIGHT', label: t('visit.type.NIGHT') }], 'DAY', (v) => { visitType = v; paintLimit(); });
  const typeField = h('div', { class: 'field' }, h('div', { class: 'lbl' }, t('visit.type')), typeSeg.el);

  const arrival = h('input', { type: 'datetime-local', id: 'ci-arrival', value: toInput(nowStr()) });
  const valid = h('input', { type: 'checkbox', id: 'ci-valid', checked: true });
  const departure = h('input', { type: 'datetime-local', id: 'ci-dep', 'aria-label': t('visit.departure'), value: toInput(addDaysStr(nowStr(), 1)) });
  arrival.addEventListener('input', () => {
    if (!depTouched && arrival.value) departure.value = toInput(addDaysStr(arrival.value.replace('T', ' '), 1));
  });
  departure.addEventListener('input', () => { depTouched = true; });
  valid.addEventListener('change', () => { departure.disabled = !valid.checked; });
  const note = h('input', { type: 'text', id: 'ci-note', maxLength: 200 });

  const catSeg = segmented([{ value: 'VISITOR', label: t('visit.category.VISITOR') }, { value: 'WORKER', label: t('visit.category.WORKER') }], 'VISITOR', (v) => {
    category = v;
    hostField.hidden = typeField.hidden = v === 'WORKER';
  });

  const content = h('div', {},
    h('div', { class: 'field' }, catSeg.el),
    field(t('visit.card'), cardSel),
    field(t('col.name'), name),
    hostField,
    typeField,
    h('div', { class: 'row2' },
      field(t('visit.arrival'), arrival),
      h('div', { class: 'field' },
        h('label', { for: 'ci-valid' }, valid, t('visit.validity')), departure)),
    field(t('col.note'), note));

  const dlg = formDialog({
    title: t('visit.checkin'), content,
    onClose: () => { activeCheckin = null; },
    save: async (d) => {
      const invalid = (label) => d.error(t('error.invalid', { detail: label }));
      if (!cardSel.value) return invalid(t('visit.card'));
      if (!name.value.trim()) return invalid(t('col.name'));
      if (category === 'VISITOR' && !host) return invalid(t('visit.host'));
      if (!arrival.value) return invalid(t('visit.arrival'));
      if (valid.checked && (!departure.value || departure.value <= arrival.value)) return invalid(t('visit.departure'));
      try {
        await post('/api/visits', {
          category,
          card_id: Number(cardSel.value),
          name: name.value.trim(),
          host_id: category === 'VISITOR' ? host.id : null,
          visit_type: category === 'VISITOR' ? visitType : null,
          arrival: fromInput(arrival.value),
          departure: valid.checked ? fromInput(departure.value) : null,
          note: note.value.trim(),
        });
      } catch (e) {
        if (e.error === 'error.card_taken') await reloadCards();
        throw e;
      }
      d.close();
      loadVisits();
    },
  });
  async function reloadCards() {
    try { fillCards(await get('/api/cards/free'), cardSel.value); } catch (e) { /* shown by save */ }
  }
  activeCheckin = { reloadCards };
}

/* =============== Live events =============== */
let events = [];
const eventTable = createTable([
  { label: t('col.time'), render: (e) => dt16(e.time), sortable: false },
  { label: t('col.reader'), render: (e) => (e.reader_id ? t('reader.' + e.reader_id) : e.reader_name || ''), sortable: false },
  { label: t('col.event'), render: (e) => (hasKey('event.' + e.code) ? t('event.' + e.code) : t('event.other', { code: e.code })), sortable: false },
  { label: t('col.code'), render: (e) => e.card_code ?? e.card_number ?? '', sortable: false },
  { label: t('col.name'), render: (e) => (e.name || (e.card_code ? '' : t('events.unknown'))), sortable: false },
], { pageSize: 0, rowClass: (e) => ([13, 14, 16, 37, 41].includes(e.code) ? 'red' : '') });
document.getElementById('events-list').append(eventTable.el);

async function loadEvents() {
  try { events = await get('/api/events/recent'); eventTable.setRows(events); } catch (e) { showError(e); }
}

/* =============== Residents tab =============== */
let residents = [];
let insideF = 0;
let insideL = 0;
let resSel = null;
const residentsPanel = document.getElementById('panel-residents');
const cntF = h('b', {}, '0');
const cntL = h('b', {}, '0');
const resSearch = h('input', {
  type: 'text', placeholder: t('resident.search'), 'aria-label': t('resident.search'),
  oninput: () => { resTable.resetPage(); paintResidents(); },
});
const banActive = (r) => !!r.ban_until && r.ban_until >= todayStr();
const resTable = createTable([
  { label: t('common.photo'), sortable: false, render: (r) => thumb(r, photoV) },
  { key: 'name', label: t('col.name') },
  { key: 'room', label: t('col.room') },
  { key: 'card_code', label: t('col.code') },
  { label: t('col.ban'), render: (r) => (banActive(r) ? h('span', { class: 'badge' }, t('ban.badge', { date: r.ban_until })) : ''), sort: (r) => (banActive(r) ? r.ban_until : '') },
], { onSelect: (r) => { resSel = r; paintDetail(); } });
const detail = h('div', { hidden: true });
residentsPanel.append(
  h('div', { class: 'toolbar' },
    h('span', { class: 'pill' }, t('resident.inside_f'), ': ', cntF),
    h('span', { class: 'pill' }, t('resident.inside_l'), ': ', cntL)),
  h('div', { class: 'toolbar' }, h('div', { class: 'grow' }, resSearch)),
  resTable.el, detail);

function paintResidents() {
  const q = norm(resSearch.value).trim();
  const rows = q ? residents.filter((r) => norm(r.name).includes(q) || norm(r.room).includes(q) || norm(r.card_code).includes(q)) : residents;
  resTable.setRows(rows);
}
function paintDetail() {
  const r = resSel;
  detail.hidden = !r;
  if (!r) { detail.replaceChildren(); return; }
  detail.replaceChildren(h('div', { class: 'detail' },
    h('div', { class: 'photo-big' }, r.has_photo ? h('img', { src: photoUrl(r.id, photoV), alt: '' }) : null),
    h('div', { class: 'info' },
      h('div', { class: 'name' }, r.name),
      h('div', {}, r.room),
      h('div', {}, r.card_code || ''),
      h('div', {}, openText(r)),
      banActive(r) ? h('div', { class: 'warn' }, t('ban.bar', { date: r.ban_until, reason: r.ban_note })) : null,
      h('button', { type: 'button', class: 'btn danger', onclick: () => openBan(r) }, t('resident.ban_button')))));
}
async function loadResidents() {
  try { photoV = Date.now(); residents = await get('/api/residents'); paintResidents(); } catch (e) { showError(e); }
}
async function loadInside() {
  try {
    const d = await get('/api/residents/inside');
    cntF.textContent = d.f; cntL.textContent = d.l;
  } catch (e) { showError(e); }
}

function openBan(r) {
  const until = h('input', { type: 'date', id: 'ban-until', min: todayStr(), value: addMonthStr(todayStr(), 1) });
  const reason = h('textarea', { id: 'ban-reason', maxLength: 200 });
  formDialog({
    title: t('ban.title', { name: r.name, room: r.room }),
    content: h('div', {}, field(t('ban.until'), until), field(t('ban.reason'), reason), h('div', { class: 'hint' }, t('ban.hint'))),
    save: async (d) => {
      if (!until.value || until.value < todayStr()) return d.error(t('error.invalid', { detail: t('ban.until') }));
      if (!reason.value.trim()) return d.error(t('error.invalid', { detail: t('ban.reason') }));
      await put('/api/residents/' + r.id + '/ban', { until: until.value, note: reason.value.trim() });
      d.close();
      loadResidents();
    },
  });
}

/* =============== WebSocket =============== */
onWs((m) => {
  switch (m.type) {
    case 'event': {
      events = [m.event, ...events.filter((e) => e.id !== m.event.id)].slice(0, 50);
      eventTable.setRows(events);
      if (m.event.code === 1 || m.event.code === 2) loadInside();
      break;
    }
    case 'visits':
      loadVisits();
      if (activeCheckin) activeCheckin.reloadCards();
      break;
    case 'residents': loadResidents(); break;
    case 'doors': applyDoors(m); break;
    default: break;
  }
});

async function loadAll() {
  try { applyDoors(await get('/api/doors')); } catch (e) { showError(e); }
  loadVisits(); loadEvents(); loadResidents(); loadInside();
  if (activeCheckin) activeCheckin.reloadCards();
}
onReconnect(loadAll);
loadAll();
