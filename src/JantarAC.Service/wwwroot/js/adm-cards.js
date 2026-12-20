import { get, post, put, del, query } from './api.js';
import { t } from './i18n.js';
import { h, field, formDialog, confirmDialog, showError, errText, hex6, popup, debounce } from './common.js';
import { createTable } from './table.js';
import { btn, importControl, searchInput } from './adm-util.js';

const READERS = [1, 2, 3, 4, 5];
const TYPES = ['PERMANENT', 'TEMPORARY'];
const ACCESS = ['ALL', 'F_ONLY', 'L_ONLY', 'NONE'];

export function mount(root, ctx) {
  let q = '';
  let page = 1;

  const table = createTable([
    { key: 'code', label: t('col.code') },
    { label: t('col.rfid'), render: (c) => c.number + ' / ' + hex6(c.number), sort: (c) => c.number },
    { label: t('col.type'), render: (c) => t('card.type.' + c.type), sort: (c) => c.type },
    { label: t('col.access'), render: (c) => t('card.access.' + c.access), sort: (c) => c.access },
  ], {
    server: true,
    onSelect: () => buttons(),
    onOpen: () => edit(),
    onPage: (p) => { page = p; load(); },
  });

  const bNew = btn(t('common.new'), '', () => openCardDialog(null, ctx, load));
  const bEdit = btn(t('common.edit'), '', () => edit());
  const bDel = btn(t('common.delete'), 'danger', () => remove());
  const bGo = btn(t('card.go_holder'), '', () => {
    const c = table.selected;
    if (c && c.resident_id) ctx.go('residents', { select: c.resident_id });
  });
  const onSearch = debounce((v) => { q = v; page = 1; load(); });
  const search = searchInput(t('common.search'), onSearch);
  root.append(
    h('div', { class: 'toolbar' }, bNew, bEdit, bDel, bGo, h('div', { class: 'grow' }, search)),
    table.el,
    importControl('/api/import/cards', load));

  function buttons() {
    const c = table.selected;
    bEdit.disabled = !c;
    bDel.disabled = !c;
    bGo.disabled = !(c && c.resident_id);
  }
  function edit() {
    const c = table.selected;
    if (c) openCardDialog(c, ctx, load);
  }
  async function remove() {
    const c = table.selected;
    if (!c) return;
    if (!(await confirmDialog(t('card.confirm_delete', { code: c.code }), { danger: true }))) return;
    try { await del('/api/cards/' + c.id); await load(); } catch (e) { showError(e); }
  }
  async function load() {
    try {
      const r = await get('/api/cards' + query({ q, page }));
      if (!r.rows.length && page > 1 && r.total > 0) { page = Math.max(1, Math.ceil(r.total / 50)); return load(); }
      table.setRows(r.rows, r.total, page);
    } catch (e) { showError(e); }
    buttons();
  }
  ctx.on((m) => { if (m.type === 'cards') load(); });
  buttons();
  load();
  return { reload: load };
}

function openCardDialog(card, ctx, done) {
  let readerId = 5;
  let running = false;
  const code = h('input', { type: 'text', id: 'cd-code', maxLength: 4, inputMode: 'numeric', value: card ? card.code : '' });
  const number = h('input', { type: 'number', id: 'cd-number', min: 1, max: 16777215, value: card ? card.number : '' });
  const typeSel = h('select', { id: 'cd-type' }, TYPES.map((v) => h('option', { value: v }, t('card.type.' + v))));
  const accessSel = h('select', { id: 'cd-access' }, ACCESS.map((v) => h('option', { value: v }, t('card.access.' + v))));
  typeSel.value = card ? card.type : 'PERMANENT';
  accessSel.value = card ? card.access : 'ALL';

  const readMain = h('button', { type: 'button', class: 'btn' });
  const readCaret = h('button', { type: 'button', class: 'btn caret', 'aria-label': t('card.read_choose') });
  const readMenu = h('div', { class: 'menu', style: 'right:0;top:100%' },
    READERS.map((id) => h('button', {
      type: 'button', class: 'opt',
      onclick: () => { readerId = id; paintRead(); pop.close(); },
    }, t('reader.' + id))));
  const pop = popup(readCaret, readMenu);
  const paintRead = () => {
    readMain.textContent = running ? t('common.cancel') : t('card.read_at', { reader: t('reader.' + readerId) });
    readCaret.disabled = running;
  };
  paintRead();
  let dlg = null;
  readMain.addEventListener('click', async () => {
    dlg.error('');
    try {
      if (running) await del('/api/enroll');
      else { await post('/api/enroll', { reader_id: readerId }); running = true; paintRead(); }
    } catch (e) { dlg.error(errText(e)); }
  });
  const off = ctx.on((m) => {
    if (m.type !== 'enroll' || !running) return;
    running = false;
    paintRead();
    if (m.error) dlg.error(t(m.error));
    else if (m.existing_code !== null && m.existing_code !== undefined) dlg.error(t('enroll.card_exists', { code: m.existing_code }));
    else { number.value = m.card_number; dlg.error(''); }
  });

  const content = h('div', {},
    field(t('field.card_code'), code),
    h('div', { class: 'field' }, h('label', { for: 'cd-number' }, t('field.rfid')),
      h('div', { class: 'inline' }, number, h('div', { class: 'split' }, readMain, readCaret, readMenu))),
    field(t('field.type'), typeSel),
    field(t('field.access'), accessSel));

  dlg = formDialog({
    title: card ? t('card.edit') : t('card.new'),
    content,
    onClose: () => {
      off(); pop.destroy();
      if (running) del('/api/enroll').catch(() => {});
    },
    save: async (d) => {
      const n = Number(number.value);
      if (!/^\d{1,4}$/.test(code.value.trim())) return d.error(t('error.invalid', { detail: t('field.card_code') }));
      if (!Number.isInteger(n) || n < 1 || n > 16777215) return d.error(t('error.invalid', { detail: t('field.rfid') }));
      const body = { code: code.value.trim(), number: n, type: typeSel.value, access: accessSel.value };
      if (card) await put('/api/cards/' + card.id, body); else await post('/api/cards', body);
      d.close();
      done();
    },
  });
}
