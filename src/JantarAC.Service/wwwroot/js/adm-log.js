// The Log page always uses the English texts (en.json), whatever the user's language.
import { get, query } from './api.js';
import { tEn, hasKey } from './i18n.js';
import { h, showNotice, errText, dt16, todayStr, debounce } from './common.js';
import { createTable } from './table.js';

const EVENT_CODES = [1, 2, 3, 13, 14, 16, 20, 22, 23, 24, 37, 41];
const ACTIONS = [
  'LOGIN', 'LOGIN_FAILED', 'VISIT_CHECKIN', 'VISIT_CHECKOUT', 'HW_WRITE_FAILED', 'GATE_OPEN', 'GATE_HOLD_ON', 'GATE_HOLD_OFF',
  'READER_DISABLE', 'READER_ENABLE', 'CARD_READ', 'CARD_ADD', 'CARD_EDIT', 'CARD_DELETE', 'RESIDENT_ADD', 'RESIDENT_EDIT',
  'RESIDENT_DELETE', 'RESIDENT_PHOTO', 'BAN_SET', 'IMPORT_CARDS', 'IMPORT_RESIDENTS', 'DOWNLOAD_START', 'DOWNLOAD_DONE',
  'DOWNLOAD_FAILED', 'CLOCK_SYNC', 'CONTROLLER_OFFLINE', 'CONTROLLER_ONLINE', 'COM_LOST', 'COM_OPEN', 'CONTROLLER_ENABLE',
  'CONTROLLER_DISABLE', 'USER_ADD', 'USER_EDIT', 'PASSWORD_SET', 'SETTINGS_CHANGE', 'BACKUP_DONE', 'BACKUP_FAILED',
];

function actionText(a) {
  if (a && a.startsWith('EVENT_')) {
    const code = a.slice(6);
    return hasKey('event.' + code) ? tEn('event.' + code) : tEn('event.other', { code });
  }
  return hasKey('action.' + a) ? tEn('action.' + a) : a;
}

export function mount(root, ctx) {
  let page = 1;
  const from = h('input', { type: 'date', id: 'lg-from', value: todayStr() });
  const to = h('input', { type: 'date', id: 'lg-to', value: todayStr() });
  const source = h('select', { 'aria-label': tEn('log.source') },
    h('option', { value: '' }, tEn('log.source.all')),
    h('option', { value: 'event' }, tEn('log.source.event')),
    h('option', { value: 'audit' }, tEn('log.source.audit')));
  const action = h('select', { 'aria-label': tEn('log.action') },
    h('option', { value: '' }, tEn('log.action.all')),
    h('optgroup', { label: tEn('log.group.passages') }, EVENT_CODES.map((c) => h('option', { value: 'EVENT_' + c }, actionText('EVENT_' + c)))),
    h('optgroup', { label: tEn('log.group.actions') }, ACTIONS.map((a) => h('option', { value: a }, actionText(a)))));
  const text = h('input', { type: 'text', placeholder: tEn('log.search'), 'aria-label': tEn('log.search') });

  const table = createTable([
    { label: tEn('log.col.time'), render: (r) => dt16(r.time), sort: (r) => r.time },
    { label: tEn('log.col.type'), render: (r) => tEn('log.source.' + r.source), sort: (r) => r.source },
    { label: tEn('log.col.action'), render: (r) => actionText(r.action), sort: (r) => actionText(r.action) },
    { key: 'user_name', label: tEn('log.col.user') },
    { key: 'card_code', label: tEn('log.col.code') },
    { key: 'card_number', label: tEn('log.col.rfid') },
    { key: 'person', label: tEn('log.col.person') },
    { key: 'place', label: tEn('log.col.place') },
    { key: 'details', label: tEn('log.col.details'), cls: 'wide' },
  ], {
    server: true, tr: tEn,
    pagerKeys: { prev: 'log.prev', next: 'log.next', page: 'log.page' },
    rowId: (r) => r.source + '|' + r.time + '|' + r.action + '|' + (r.card_number ?? '') + '|' + (r.place ?? '') + '|' + (r.details ?? ''),
    rowClass: (r) => (r.ok === false ? 'red' : ''),
    onPage: (p) => { page = p; load(); },
  });

  root.append(
    h('h1', {}, tEn('log.title')),
    h('div', { class: 'toolbar' },
      h('div', { class: 'fld' }, h('label', { for: 'lg-from' }, tEn('log.from')), from),
      h('div', { class: 'fld' }, h('label', { for: 'lg-to' }, tEn('log.to')), to),
      source, action,
      h('div', { class: 'grow' }, text),
      h('button', { type: 'button', class: 'btn plain', onclick: () => load() }, tEn('log.refresh'))),
    table.el);

  async function load() {
    try {
      const r = await get('/api/log' + query({
        from: from.value, to: to.value, source: source.value, action: action.value, q: text.value.trim(), page,
      }));
      table.setRows(r.rows, r.total, page);
    } catch (e) { showNotice(errText(e, tEn)); }
  }
  const refilter = () => { page = 1; load(); };
  [from, to, source, action].forEach((c) => c.addEventListener('change', refilter));
  text.addEventListener('input', debounce(refilter));
  load();
  return { reload: load };
}
