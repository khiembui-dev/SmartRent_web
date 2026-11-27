// Thanh mục (tab) dùng chung: chia một trang dài thành các mục để chọn, không phải cuộn qua mọi thứ.
// Chuẩn truy cập: role=tablist/tab/tabpanel, mũi tên trái/phải, Home/End. Nội dung của mọi mục đã có sẵn trong trang; chỉ ẩn/hiện.
import { html } from '../utils/html.js';
import { icon } from './ui.js';

/** tabs: [{ id, label, icon, count?, alert? }]. alert là chữ giải thích chấm cảnh báo trên mục. */
export function tabBar(tabs, active, label = 'Các mục') {
  return html`<div class="sr-tabs" role="tablist" aria-label="${label}">${tabs.map((t) => html`<button type="button" role="tab" class="sr-tab ${t.id === active ? 'is-active' : ''}"
    id="tab-${t.id}" aria-selected="${String(t.id === active)}" aria-controls="tabpanel-${t.id}" tabindex="${t.id === active ? '0' : '-1'}" data-tab="${t.id}">
    ${t.icon ? icon(t.icon) : ''}<span>${t.label}</span>${t.count != null ? html`<span class="sr-tab-count">${t.count}</span>` : ''}${t.alert ? html`<span class="sr-tab-alert" title="${t.alert}"><span class="visually-hidden">${t.alert}</span></span>` : ''}</button>`)}</div>`;
}

/** Vỏ một mục. Mục không đang chọn có thuộc tính hidden. */
export function tabPanel(id, active, body) {
  return html`<section class="sr-tabpanel" role="tabpanel" id="tabpanel-${id}" aria-labelledby="tab-${id}" data-tabpanel="${id}" ${id === active ? '' : html`hidden`} tabindex="0">${body}</section>`;
}

/** Gắn xử lý chọn mục trong root. onSelect(id) để lưu mục đang xem (ví dụ vào query). Trả hàm dọn dẹp. */
export function bindTabs(root, onSelect) {
  const tabs = () => [...root.querySelectorAll('[role="tab"]')];
  const select = (id, { focus = false } = {}) => {
    tabs().forEach((tab) => {
      const on = tab.dataset.tab === id;
      tab.classList.toggle('is-active', on);
      tab.setAttribute('aria-selected', String(on));
      tab.tabIndex = on ? 0 : -1;
      if (on && focus) tab.focus();
    });
    root.querySelectorAll('[data-tabpanel]').forEach((panel) => { panel.hidden = panel.dataset.tabpanel !== id; });
    onSelect?.(id);
  };
  const onClick = (event) => {
    const tab = event.target.closest('[role="tab"]');
    if (tab && root.contains(tab)) select(tab.dataset.tab);
  };
  const onKey = (event) => {
    const tab = event.target.closest('[role="tab"]');
    if (!tab) return;
    const list = tabs();
    const index = list.indexOf(tab);
    const next = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: list.length - 1 }[event.key];
    if (next == null) return;
    event.preventDefault();
    select(list[(next + list.length) % list.length].dataset.tab, { focus: true });
  };
  root.addEventListener('click', onClick);
  root.addEventListener('keydown', onKey);
  return () => {
    root.removeEventListener('click', onClick);
    root.removeEventListener('keydown', onKey);
  };
}
