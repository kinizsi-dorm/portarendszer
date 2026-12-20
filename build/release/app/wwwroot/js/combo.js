import { h, norm } from './common.js';

// Searchable dropdown without free text. items: any objects.
export function combo({ items = [], labelOf, searchOf, renderItem, ariaLabel, id, onChange }) {
  let all = items;
  let shown = [];
  let value = null;
  let active = -1;
  const input = h('input', {
    type: 'text', id, role: 'combobox', autocomplete: 'off', 'aria-label': ariaLabel, 'aria-expanded': 'false',
  });
  const list = h('div', { class: 'list', role: 'listbox', hidden: true });
  const el = h('div', { class: 'combo' }, input, list);
  const search = searchOf || labelOf;

  const open = () => { list.hidden = false; input.setAttribute('aria-expanded', 'true'); };
  const close = () => { list.hidden = true; input.setAttribute('aria-expanded', 'false'); };
  function paint() {
    list.replaceChildren(...shown.map((it, i) => {
      const o = h('div', {
        class: 'opt', role: 'option', 'aria-selected': String(i === active),
        onmousedown: (ev) => { ev.preventDefault(); choose(it); },
      }, renderItem ? renderItem(it) : labelOf(it));
      return o;
    }));
    const a = list.children[active];
    if (a) a.scrollIntoView({ block: 'nearest' });
  }
  function filter(text) {
    const q = norm(text).trim();
    shown = q ? all.filter((it) => norm(search(it)).includes(q)) : all;
    active = shown.length ? 0 : -1;
    paint();
  }
  function choose(it) {
    const changed = value !== it;
    value = it;
    input.value = it ? labelOf(it) : '';
    close();
    if (changed && onChange) onChange(it);
  }
  input.addEventListener('focus', () => { filter(''); open(); input.select(); });
  input.addEventListener('click', () => { if (list.hidden) { filter(''); open(); } });
  input.addEventListener('input', () => {
    filter(input.value);
    open();
    if (value) { value = null; if (onChange) onChange(null); }
  });
  input.addEventListener('blur', () => {
    close();
    input.value = value ? labelOf(value) : '';
  });
  input.addEventListener('keydown', (ev) => {
    if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') {
      ev.preventDefault();
      if (list.hidden) { filter(input.value); open(); return; }
      if (shown.length) { active = (active + (ev.key === 'ArrowDown' ? 1 : shown.length - 1)) % shown.length; paint(); }
    } else if (ev.key === 'Enter') {
      if (!list.hidden) { ev.preventDefault(); if (shown[active]) choose(shown[active]); }
    } else if (ev.key === 'Escape') {
      if (!list.hidden) { ev.stopPropagation(); close(); input.value = value ? labelOf(value) : ''; }
    }
  });
  return {
    el, input,
    get value() { return value; },
    setItems(list2) { all = list2; },
    setValue(it) { value = it; input.value = it ? labelOf(it) : ''; },
  };
}
