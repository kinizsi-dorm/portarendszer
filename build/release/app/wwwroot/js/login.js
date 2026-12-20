import { api, ApiError } from './api.js';
import { loadI18n, apply, storedLang, storeLang, t } from './i18n.js';
import { startClock, errText } from './common.js';

await loadI18n(storedLang());
apply();
startClock(document.getElementById('clock'));

const form = document.getElementById('form');
const err = document.getElementById('error');
const btn = form.querySelector('button[type=submit]');

form.addEventListener('submit', async (ev) => {
  ev.preventDefault();
  err.hidden = true;
  btn.disabled = true;
  try {
    const me = await api('POST', '/api/login', {
      username: form.username.value.trim(),
      password: form.password.value,
    }, { noRedirect: true });
    storeLang(me.lang);
    location.href = '/';
  } catch (e) {
    err.textContent = e instanceof ApiError ? errText(e) : t('error.unknown');
    err.hidden = false;
    btn.disabled = false;
    form.password.select();
  }
});
