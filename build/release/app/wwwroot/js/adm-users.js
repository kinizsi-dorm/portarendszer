import { get, post, put } from './api.js';
import { t } from './i18n.js';
import { h, field, formDialog, showError } from './common.js';
import { createTable } from './table.js';
import { btn } from './adm-util.js';

export function mount(root) {
  const table = createTable([
    { key: 'username', label: t('col.username') },
    { key: 'name', label: t('col.name') },
    { label: t('col.role'), render: (u) => t('role.' + u.role), sort: (u) => u.role },
    { label: t('col.lang'), render: (u) => t('lang.' + u.lang), sort: (u) => u.lang },
    { label: t('col.active'), render: (u) => (u.active ? t('common.yes') : t('common.no')), sort: (u) => (u.active ? 1 : 0) },
  ], { onSelect: () => buttons(), onOpen: () => edit() });
  const bNew = btn(t('common.new'), '', () => openUser(null, load));
  const bEdit = btn(t('common.edit'), '', () => edit());
  const bPw = btn(t('users.password'), '', () => { const u = table.selected; if (u) openPassword(u); });
  root.append(h('h1', {}, t('nav.users')), h('div', { class: 'toolbar' }, bNew, bEdit, bPw), table.el);

  function buttons() { bEdit.disabled = bPw.disabled = !table.selected; }
  function edit() { const u = table.selected; if (u) openUser(u, load); }
  async function load() {
    try { table.setRows(await get('/api/users')); } catch (e) { showError(e); }
    buttons();
  }
  buttons();
  load();
  return { reload: load };
}

function roleSelect(value) {
  const s = h('select', { id: 'us-role' }, ['PORTA', 'ADMIN'].map((r) => h('option', { value: r }, t('role.' + r))));
  s.value = value;
  return s;
}

function openUser(u, done) {
  const username = h('input', { type: 'text', id: 'us-username', maxLength: 40, value: u ? u.username : '', readOnly: !!u });
  const name = h('input', { type: 'text', id: 'us-name', maxLength: 60, value: u ? u.name : '' });
  const role = roleSelect(u ? u.role : 'PORTA');
  const pw = h('input', { type: 'password', id: 'us-pw', autocomplete: 'new-password' });
  const active = h('input', { type: 'checkbox', id: 'us-active', checked: u ? !!u.active : true });
  const content = h('div', {},
    field(t('field.username'), username),
    field(t('field.name'), name),
    field(t('field.role'), role),
    u ? h('div', { class: 'field' }, h('label', { for: 'us-active' }, active, t('field.active')))
      : field(t('users.initial_password'), pw));
  formDialog({
    title: u ? t('users.edit') : t('users.new'),
    content,
    save: async (d) => {
      const nm = name.value.trim();
      if (!u && !username.value.trim()) return d.error(t('error.invalid', { detail: t('field.username') }));
      if (!nm) return d.error(t('error.invalid', { detail: t('field.name') }));
      if (u) {
        await put('/api/users/' + u.id, { name: nm, role: role.value, active: active.checked });
      } else {
        if (pw.value.length < 8) return d.error(t('error.password_short'));
        await post('/api/users', { username: username.value.trim(), name: nm, role: role.value, password: pw.value });
      }
      d.close();
      done();
    },
  });
}

function openPassword(u) {
  const pw = h('input', { type: 'password', id: 'pw-new', autocomplete: 'new-password' });
  formDialog({
    title: t('users.password_title', { name: u.username }),
    content: field(t('users.new_password'), pw),
    save: async (d) => {
      if (pw.value.length < 8) return d.error(t('error.password_short'));
      await put('/api/users/' + u.id + '/password', { password: pw.value });
      d.close();
    },
  });
}
