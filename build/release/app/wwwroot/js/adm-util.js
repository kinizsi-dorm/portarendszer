import { api, ApiError } from './api.js';
import { t } from './i18n.js';
import { h, showNotice, errText } from './common.js';

export function btn(label, kind, onclick) {
  return h('button', { type: 'button', class: 'btn' + (kind ? ' ' + kind : ''), onclick }, label);
}

// Excel import: button + hidden file input; onDone() after success
export function importControl(endpoint, onDone) {
  const file = h('input', { type: 'file', accept: '.xlsx', hidden: true });
  const button = btn(t('common.import'), '', () => file.click());
  file.addEventListener('change', async () => {
    const f = file.files[0];
    file.value = '';
    if (!f) return;
    const fd = new FormData();
    fd.append('file', f);
    button.disabled = true;
    try {
      const r = await api('POST', endpoint, fd);
      showNotice(t('import.done', { n: r.inserted }), true);
      onDone();
    } catch (e) {
      if (e instanceof ApiError && e.detail !== null && e.detail !== undefined && e.detail !== '') {
        showNotice(t('import.row', { n: e.detail }) + ': ' + errText(new ApiError(e.status, e.error, null)));
      } else {
        showNotice(errText(e));
      }
    } finally {
      button.disabled = false;
    }
  });
  return h('div', { class: 'under' }, button, file);
}

export function searchInput(placeholder, onInput) {
  return h('input', { type: 'text', placeholder, 'aria-label': placeholder, oninput: (ev) => onInput(ev.target.value.trim()) });
}
