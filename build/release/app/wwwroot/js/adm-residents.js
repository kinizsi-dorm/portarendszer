import { get, post, put, del, api, query } from './api.js';
import { t } from './i18n.js';
import { h, field, formDialog, confirmDialog, showError, thumb, photoUrl, norm, debounce } from './common.js';
import { combo } from './combo.js';
import { createTable } from './table.js';
import { btn, importControl, searchInput } from './adm-util.js';

async function fetchAllCards() {
  const rows = [];
  for (let page = 1; ; page++) {
    const r = await get('/api/cards' + query({ page }));
    rows.push(...r.rows);
    if (!r.rows.length || rows.length >= r.total) break;
  }
  return rows;
}

async function scaleImage(file) {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise((res, rej) => {
      const i = new Image();
      i.onload = () => res(i);
      i.onerror = rej;
      i.src = url;
    });
    const k = Math.min(1, 400 / img.naturalWidth, 400 / img.naturalHeight);
    const w = Math.max(1, Math.round(img.naturalWidth * k));
    const hh = Math.max(1, Math.round(img.naturalHeight * k));
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = hh;
    const c2 = canvas.getContext('2d');
    c2.fillStyle = '#fff';
    c2.fillRect(0, 0, w, hh);
    c2.drawImage(img, 0, 0, w, hh);
    let quality = 0.85;
    let blob;
    do {
      blob = await new Promise((res) => canvas.toBlob(res, 'image/jpeg', quality));
      quality -= 0.1;
    } while (blob && blob.size > 150000 && quality > 0.3);
    return blob;
  } finally {
    URL.revokeObjectURL(url);
  }
}

export function mount(root, ctx, params) {
  let rows = [];
  let q = '';
  let photoV = Date.now();
  let pendingSelect = params && params.select ? params.select : null;

  const table = createTable([
    { label: t('common.photo'), sortable: false, render: (r) => thumb(r, photoV) },
    { key: 'name', label: t('col.name') },
    { key: 'room', label: t('col.room') },
    { key: 'card_code', label: t('col.code') },
    { key: 'visits_30d', label: t('col.visits_30d'), cls: 'num' },
    { label: t('col.open'), render: (r) => t('host.open', { day: r.open_day ?? 0, night: r.open_night ?? 0 }), sort: (r) => (r.open_day ?? 0) + (r.open_night ?? 0) },
  ], { onSelect: () => buttons(), onOpen: () => edit() });

  const bNew = btn(t('common.new'), '', () => openResidentDialog(null, load));
  const bEdit = btn(t('common.edit'), '', () => edit());
  const bDel = btn(t('common.delete'), 'danger', () => remove());
  const search = searchInput(t('common.search'), debounce((v) => { q = v; table.resetPage(); paint(); }, 150));
  root.append(
    h('div', { class: 'toolbar' }, bNew, bEdit, bDel, h('div', { class: 'grow' }, search)),
    table.el,
    importControl('/api/import/residents', load));

  function buttons() {
    bEdit.disabled = bDel.disabled = !table.selected;
  }
  function paint() {
    const n = norm(q).trim();
    table.setRows(n ? rows.filter((r) => norm(r.name).includes(n) || norm(r.room).includes(n) || norm(r.card_code).includes(n)) : rows);
    buttons();
  }
  function edit() {
    const r = table.selected;
    if (r) openResidentDialog(r, load);
  }
  async function remove() {
    const r = table.selected;
    if (!r) return;
    if (!(await confirmDialog(t('resident.confirm_delete', { name: r.name }), { danger: true }))) return;
    try { await del('/api/residents/' + r.id); await load(); } catch (e) { showError(e); }
  }
  async function load(selectId) {
    try {
      photoV = Date.now();
      rows = await get('/api/residents');
      paint();
      const id = typeof selectId === 'number' ? selectId : pendingSelect;
      pendingSelect = null;
      if (id) {
        if (q) { q = ''; search.value = ''; paint(); }
        table.selectAndShow(id);
        buttons();
      }
    } catch (e) { showError(e); }
  }
  ctx.on((m) => { if (m.type === 'residents') load(); });
  buttons();
  load();
  return { reload: () => load() };
}

async function openResidentDialog(res, done) {
  let rooms, cards;
  try { [rooms, cards] = await Promise.all([get('/api/rooms'), fetchAllCards()]); } catch (e) { showError(e); return; }
  let currentId = res ? res.id : null;
  let photoBlob = null;
  let photoPreview = null;
  let hasPhoto = !!(res && res.has_photo);
  let removed = false;

  const none = { id: null, code: t('resident.card_none') };
  const cardItems = [none, ...cards
    .filter((c) => c.type === 'PERMANENT' && (c.resident_id === null || c.resident_id === undefined || (res && c.id === res.card_id)))
    .sort((a, b) => a.code.localeCompare(b.code))];

  const name = h('input', { type: 'text', id: 'rs-name', maxLength: 60, value: res ? res.name : '' });
  const roomCombo = combo({ items: rooms, id: 'rs-room', ariaLabel: t('field.room'), labelOf: (s) => s });
  if (res && res.room) roomCombo.setValue(rooms.find((r) => r === res.room) ?? null);
  const cardCombo = combo({ items: cardItems, id: 'rs-card', ariaLabel: t('resident.card'), labelOf: (c) => c.code });
  cardCombo.setValue(res && res.card_id ? cardItems.find((c) => c.id === res.card_id) || none : none);
  const note = h('textarea', { id: 'rs-note', maxLength: 200 });
  note.value = res && res.note ? res.note : '';

  // photo
  const file = h('input', { type: 'file', accept: 'image/*', hidden: true });
  const box = h('button', { type: 'button', class: 'photo-box', 'aria-label': t('resident.photo_choose'), onclick: () => file.click() });
  const removeBtn = h('button', { type: 'button', class: 'btn plain', onclick: () => { photoBlob = null; removed = true; hasPhoto = false; paintPhoto(); } }, t('resident.photo_remove'));
  function paintPhoto() {
    if (photoPreview) { URL.revokeObjectURL(photoPreview); photoPreview = null; }
    if (photoBlob) {
      photoPreview = URL.createObjectURL(photoBlob);
      box.replaceChildren(h('img', { src: photoPreview, alt: '' }));
    } else if (hasPhoto && res) {
      box.replaceChildren(h('img', { src: photoUrl(res.id, Date.now()), alt: '' }));
    } else {
      box.replaceChildren(t('common.photo'));
    }
    removeBtn.disabled = !(photoBlob || hasPhoto);
  }
  paintPhoto();
  file.addEventListener('change', async () => {
    const f = file.files[0];
    file.value = '';
    if (!f) return;
    try {
      const b = await scaleImage(f);
      if (!b) throw new Error('blob');
      photoBlob = b;
      removed = false;
      paintPhoto();
    } catch (e) {
      dlg.error(t('error.photo_invalid'));
    }
  });

  const content = h('div', { class: 'photo-edit' },
    h('div', { class: 'photo-col' }, box, removeBtn, file),
    h('div', { class: 'photo-fields' },
      field(t('field.name'), name),
      h('div', { class: 'field' }, h('label', { for: 'rs-room' }, t('field.room')), roomCombo.el),
      h('div', { class: 'field' }, h('label', { for: 'rs-card' }, t('resident.card')), cardCombo.el),
      field(t('field.note'), note)));

  const dlg = formDialog({
    title: res ? t('resident.edit') : t('resident.new'),
    content, wide: true,
    onClose: () => { if (photoPreview) URL.revokeObjectURL(photoPreview); },
    save: async (d) => {
      const nm = name.value.trim();
      if (!nm) return d.error(t('error.invalid', { detail: t('field.name') }));
      if (!roomCombo.value) return d.error(t('error.invalid', { detail: t('field.room') }));
      const body = { name: nm, room: roomCombo.value, card_id: cardCombo.value ? cardCombo.value.id : null, note: note.value.trim() };
      if (currentId) await put('/api/residents/' + currentId, body);
      else { const r = await post('/api/residents', body); currentId = r.id; }
      if (photoBlob) await api('PUT', '/api/residents/' + currentId + '/photo', photoBlob);
      else if (removed && res && res.has_photo) await del('/api/residents/' + currentId + '/photo');
      d.close();
      done(currentId);
    },
  });
}
