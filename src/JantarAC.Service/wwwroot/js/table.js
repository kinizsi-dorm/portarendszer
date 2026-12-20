import { h } from './common.js';
import { t } from './i18n.js';

/*
 columns: [{key, label, render(row)->Node|string, sort(row)->value, sortable:false to disable, cls}]
 opts:
  rowId(row), rowClass(row), onSelect(row|null), onOpen(row) (double click / Enter),
  pageSize (default 50, 0 = no paging), server:true -> rows are the current page, total/page supplied
  onPage(n) (server mode), tr (translator), pagerKeys {prev,next,page}
*/
export function createTable(columns, opts = {}) {
  const tr = opts.tr || t;
  const keys = opts.pagerKeys || { prev: 'common.prev', next: 'common.next', page: 'common.page' };
  const pageSize = opts.pageSize === undefined ? 50 : opts.pageSize;
  const server = !!opts.server;
  const rowId = opts.rowId || ((r) => r.id);
  let rows = [];
  let total = 0;
  let page = 1;
  let sortIdx = -1;
  let sortDir = 1;
  let selId = null;

  const head = h('tr');
  const body = h('tbody');
  const table = h('table', { class: 'list' }, h('thead', {}, head), body);
  const pager = h('div', { class: 'pager' });
  const el = h('div', {}, table, pager);

  columns.forEach((c, i) => {
    const sortable = c.sortable !== false && c.label;
    const th = h('th', { class: sortable ? 'sortable' : '', scope: 'col' }, c.label || '');
    if (sortable) {
      th.addEventListener('click', () => {
        if (sortIdx === i) sortDir = -sortDir; else { sortIdx = i; sortDir = 1; }
        render();
      });
    }
    c.th = th;
    head.append(th);
  });

  function sorted() {
    if (sortIdx < 0) return rows;
    const c = columns[sortIdx];
    const val = c.sort || ((r) => (c.render ? c.render(r) : r[c.key]));
    const arr = rows.map((r) => [r, val(r)]);
    arr.sort((a, b) => {
      const x = a[1], y = b[1];
      if (x === y) return 0;
      if (x === null || x === undefined || x === '') return 1;
      if (y === null || y === undefined || y === '') return -1;
      if (typeof x === 'number' && typeof y === 'number') return (x - y) * sortDir;
      return String(x).localeCompare(String(y), undefined, { numeric: true, sensitivity: 'base' }) * sortDir;
    });
    return arr.map((a) => a[0]);
  }

  function pages() {
    if (!pageSize) return 1;
    return Math.max(1, Math.ceil((server ? total : rows.length) / pageSize));
  }

  function render() {
    columns.forEach((c, i) => {
      if (i === sortIdx) c.th.setAttribute('aria-sort', sortDir > 0 ? 'ascending' : 'descending');
      else c.th.removeAttribute('aria-sort');
    });
    const all = sorted();
    const npages = pages();
    if (page > npages) page = npages;
    const view = server || !pageSize ? all : all.slice((page - 1) * pageSize, page * pageSize);
    body.replaceChildren(...view.map((r) => {
      const id = rowId(r);
      const cls = ['selectable'];
      if (opts.rowClass) { const c = opts.rowClass(r); if (c) cls.push(c); }
      if (selId !== null && id === selId) cls.push('sel');
      const tr1 = h('tr', { class: cls.join(' '), tabindex: '0', dataset: { id: String(id) } },
        columns.map((c) => {
          const v = c.render ? c.render(r) : r[c.key];
          return h('td', { class: c.cls || '' }, v === null || v === undefined ? '' : v);
        }));
      tr1.addEventListener('click', (ev) => {
        if (ev.target.closest('button, a, input')) return;
        select(id);
      });
      tr1.addEventListener('dblclick', (ev) => {
        if (ev.target.closest('button, a, input')) return;
        select(id);
        if (opts.onOpen) opts.onOpen(r);
      });
      tr1.addEventListener('keydown', (ev) => {
        if (ev.target !== tr1) return;
        if (ev.key === ' ') { ev.preventDefault(); select(id); }
        else if (ev.key === 'Enter') { select(id); if (opts.onOpen) opts.onOpen(r); }
      });
      return tr1;
    }));
    renderPager(npages);
  }

  function renderPager(npages) {
    if (!pageSize || npages <= 1 && page === 1) { pager.replaceChildren(); return; }
    pager.replaceChildren(
      h('button', { type: 'button', class: 'btn plain', disabled: page <= 1, onclick: () => goto(page - 1) }, tr(keys.prev)),
      h('span', {}, tr(keys.page, { page, pages: npages })),
      h('button', { type: 'button', class: 'btn plain', disabled: page >= npages, onclick: () => goto(page + 1) }, tr(keys.next)));
  }

  function goto(n) {
    page = Math.min(Math.max(1, n), pages());
    if (server && opts.onPage) opts.onPage(page);
    else render();
  }

  function select(id) {
    selId = id;
    body.querySelectorAll('tr').forEach((r) => r.classList.toggle('sel', r.dataset.id === String(id)));
    if (opts.onSelect) opts.onSelect(id === null ? null : rows.find((r) => rowId(r) === id) || null);
  }

  return {
    el,
    get page() { return page; },
    get selected() { return selId === null ? null : rows.find((r) => rowId(r) === selId) || null; },
    // client mode: whole list; server mode: current page rows plus total
    setRows(newRows, newTotal, newPage) {
      rows = newRows;
      total = newTotal === undefined ? newRows.length : newTotal;
      if (newPage) page = newPage;
      if (selId !== null && !rows.some((r) => rowId(r) === selId)) {
        if (!server) { selId = null; render(); if (opts.onSelect) opts.onSelect(null); return; }
        selId = null;
        render();
        if (opts.onSelect) opts.onSelect(null);
        return;
      }
      render();
      if (selId !== null && opts.onSelect) opts.onSelect(rows.find((r) => rowId(r) === selId) || null);
    },
    setPage(n) { page = n; },
    select(id) { selId = id; },
    // client mode: select a row and move to the page that contains it
    selectAndShow(id) {
      selId = id;
      if (pageSize && !server) {
        const idx = sorted().findIndex((r) => rowId(r) === id);
        if (idx >= 0) page = Math.floor(idx / pageSize) + 1;
      }
      render();
      const tr1 = body.querySelector('tr.sel');
      if (tr1) tr1.scrollIntoView({ block: 'nearest' });
      if (opts.onSelect) opts.onSelect(rows.find((r) => rowId(r) === id) || null);
    },
    clearSelection() { selId = null; render(); if (opts.onSelect) opts.onSelect(null); },
    rerender: render,
    resetPage() { page = 1; },
  };
}
