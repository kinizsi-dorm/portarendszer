import { get, query } from './api.js';
import { t } from './i18n.js';
import { h, showError, dt16, hostText, checkoutVisit, debounce } from './common.js';
import { createTable } from './table.js';

export function mount(root, ctx) {
  let page = 1;
  const from = h('input', { type: 'date', id: 'vf-from' });
  const to = h('input', { type: 'date', id: 'vf-to' });
  const cat = h('select', { 'aria-label': t('visit.category') },
    h('option', { value: '' }, t('common.all')),
    ['VISITOR', 'WORKER'].map((c) => h('option', { value: c }, t('visit.category.' + c))));
  const open = h('input', { type: 'checkbox', id: 'vf-open' });
  const text = h('input', { type: 'text', placeholder: t('common.search'), 'aria-label': t('common.search') });

  const table = createTable([
    { key: 'card_code', label: t('col.code') },
    { key: 'name', label: t('col.name') },
    { label: t('visit.category'), render: (v) => t('visit.category.' + v.category), sort: (v) => v.category },
    { label: t('visit.host'), render: (v) => hostText(v), sort: (v) => v.host_name || '' },
    { label: t('visit.type'), render: (v) => (v.visit_type ? t('visit.type.' + v.visit_type) : ''), sort: (v) => v.visit_type || '' },
    { label: t('visit.arrival'), render: (v) => dt16(v.arrival), sort: (v) => v.arrival },
    { label: t('visit.departure'), render: (v) => (v.departure ? dt16(v.departure) : t('visit.no_end')), sort: (v) => v.departure || '9999' },
    { key: 'note', label: t('col.note'), cls: 'wide', sort: (v) => v.note || '' },
    { key: 'in_by_name', label: t('visit.in_by') },
    { label: t('visit.out_at'), render: (v) => dt16(v.out_at), sort: (v) => v.out_at || '' },
    { key: 'out_by_name', label: t('visit.out_by') },
    {
      label: '', sortable: false,
      render: (v) => (v.out_at ? '' : h('button', { type: 'button', class: 'btn link', onclick: async () => { if (await checkoutVisit(v)) load(); } }, t('visit.checkout'))),
    },
  ], { server: true, onPage: (p) => { page = p; load(); } });

  root.append(
    h('h1', {}, t('nav.visits')),
    h('div', { class: 'toolbar' },
      h('div', { class: 'fld' }, h('label', { for: 'vf-from' }, t('visit.date_from')), from),
      h('div', { class: 'fld' }, h('label', { for: 'vf-to' }, t('visit.date_to')), to),
      cat,
      h('label', { class: 'fld', for: 'vf-open' }, open, t('visit.open_only')),
      h('div', { class: 'grow' }, text)),
    table.el);

  async function load() {
    try {
      const r = await get('/api/visits' + query({
        from: from.value, to: to.value, category: cat.value, open: open.checked, q: text.value.trim(), page,
      }));
      if (!r.rows.length && page > 1 && r.total > 0) { page = Math.max(1, Math.ceil(r.total / 50)); return load(); }
      table.setRows(r.rows, r.total, page);
    } catch (e) { showError(e); }
  }
  const refilter = () => { page = 1; load(); };
  [from, to, cat, open].forEach((c) => c.addEventListener('change', refilter));
  text.addEventListener('input', debounce(refilter));
  ctx.on((m) => { if (m.type === 'visits') load(); });
  load();
  return { reload: load };
}
