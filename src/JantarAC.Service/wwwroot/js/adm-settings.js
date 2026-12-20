import { get, post, put } from './api.js';
import { t } from './i18n.js';
import { h, showError, showNotice, dt16, sizeText } from './common.js';
import { createTable } from './table.js';
import { btn } from './adm-util.js';

const KEYS = ['backup_time', 'log_level', 'log_keep_days'];

export function mount(root) {
  let saved = {};
  const inputs = {
    backup_time: h('input', { type: 'text', id: 'st-backup_time', maxLength: 5, pattern: '([01][0-9]|2[0-3]):[0-5][0-9]' }),
    log_level: h('select', { id: 'st-log_level' }, ['0', '1', '3', '10'].map((v) => h('option', { value: v }, v))),
    log_keep_days: h('input', { type: 'number', id: 'st-log_keep_days', min: 7, max: 365 }),
  };
  const currents = {};
  const form = h('div', { class: 'form-max' }, KEYS.map((k) => {
    currents[k] = h('span', {});
    return h('div', { class: 'field' },
      h('label', { for: 'st-' + k }, t('setting.' + k)),
      inputs[k],
      h('div', { class: 'meta' }, t('setting.' + k + '.range'), ' · ', currents[k]));
  }));
  const bSave = btn(t('common.save'), '', save);
  const bBackup = btn(t('settings.backup_now'), 'plain', backupNow);

  const table = createTable([
    { key: 'name', label: t('col.file') },
    { label: t('col.size'), render: (b) => sizeText(b.size), sort: (b) => b.size, cls: 'num' },
    { label: t('col.date'), render: (b) => dt16(b.time), sort: (b) => b.time },
  ], { pageSize: 0, rowId: (b) => b.name });

  root.append(
    h('h1', {}, t('nav.settings')),
    form,
    h('div', { class: 'toolbar' }, bSave, bBackup),
    h('div', { class: 'sub' }, h('h2', {}, t('settings.backups')), table.el));

  async function loadSettings() {
    try {
      saved = await get('/api/settings');
      KEYS.forEach((k) => {
        inputs[k].value = saved[k] ?? '';
        currents[k].textContent = t('settings.current', { value: saved[k] ?? '' });
      });
    } catch (e) { showError(e); }
  }
  async function loadBackups() {
    try { table.setRows(await get('/api/backups')); } catch (e) { showError(e); }
  }
  async function save() {
    const changed = {};
    KEYS.forEach((k) => { if (String(inputs[k].value).trim() !== String(saved[k])) changed[k] = String(inputs[k].value).trim(); });
    if (!Object.keys(changed).length) return;
    bSave.disabled = true;
    try {
      await put('/api/settings', changed);
      showNotice(t('common.saved'), true);
      await loadSettings();
    } catch (e) { showError(e); } finally { bSave.disabled = false; }
  }
  async function backupNow() {
    bBackup.disabled = true;
    try { await post('/api/backup'); await loadBackups(); } catch (e) { showError(e); } finally { bBackup.disabled = false; }
  }
  loadSettings();
  loadBackups();
  return { reload() { loadSettings(); loadBackups(); } };
}
