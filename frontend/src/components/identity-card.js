// Ảnh CCCD hai mặt: dùng chung cho trang khách (khách tự tải) và trang admin (xem, tải thay khách).
// Ảnh là tệp riêng tư loại identity_card; xem qua link có hạn do máy chủ cấp (kiểm tra quyền mỗi lần), không bao giờ nằm ở thư mục public.
// Khách và admin ghi vào cùng một chỗ (users.identity_documents) nên bên nào tải lên, bên kia thấy ngay.
import { config } from '../config.js';
import { filesApi } from '../services/api.js';
import { formatDateTime } from '../utils/date.js';
import { html, setHtml } from '../utils/html.js';
import { confirmDialog, toast } from './dialogs.js';
import { openModal } from './modal.js';
import { icon } from './ui.js';

const SIDES = [
  { key: 'front', field: 'frontFileId', label: 'Mặt trước', hint: 'Mặt có ảnh chân dung và số căn cước' },
  { key: 'back', field: 'backFileId', label: 'Mặt sau', hint: 'Mặt có mã QR và nơi cấp' },
];
const ACCEPT = ['image/jpeg', 'image/png', 'image/webp'];
const MAX_BYTES = 10 * 1024 * 1024;

export const EMPTY_CARD = { frontFileId: null, backFileId: null, hasFront: false, hasBack: false, complete: false, updatedAt: null, updatedBy: null };

/** Nhãn trạng thái ngắn cho badge: dùng ở trang danh sách, tiêu đề hồ sơ và thẻ CCCD. */
export function identityStatus(card = EMPTY_CARD) {
  if (card.complete) return { tone: 'ok', label: 'Đủ 2 mặt CCCD' };
  if (card.hasFront) return { tone: 'wash', label: 'Thiếu mặt sau CCCD' };
  if (card.hasBack) return { tone: 'wash', label: 'Thiếu mặt trước CCCD' };
  return { tone: 'wash', label: 'Chưa có ảnh CCCD' };
}
export const identityBadge = (card) => {
  const { tone, label } = identityStatus(card);
  return html`<span class="sr-badge tone-${tone}">${label}</span>`;
};

const previewUrl = (result) => (result?.url?.startsWith('/api/') ? config.apiBaseUrl + result.url : result?.url);

function slot(side, card, canEdit) {
  const has = Boolean(card[side.field]);
  return html`<figure class="sr-idslot ${has ? 'is-filled' : ''}" data-slot="${side.key}">
    <div class="sr-idslot-frame">
      ${has
    ? html`<button type="button" class="sr-idslot-view" data-view="${side.key}" aria-label="Xem ảnh lớn ${side.label.toLowerCase()} CCCD"><span class="sr-idslot-loading">Đang tải ảnh…</span><img data-img="${side.key}" alt="Ảnh CCCD ${side.label.toLowerCase()}" hidden></button>`
    : html`<div class="sr-idslot-empty">${icon('person-vcard')}<strong>Chưa có ảnh</strong><small>${side.hint}</small></div>`}
      <div class="sr-idslot-busy" data-busy hidden><span class="spinner-border spinner-border-sm" aria-hidden="true"></span> Đang tải lên…</div>
    </div>
    <figcaption>
      <strong>${side.label}</strong>
      <span class="sr-idslot-actions">
        ${canEdit ? html`<label class="btn btn-sm ${has ? 'btn-outline-secondary' : 'btn-primary'}">${icon(has ? 'arrow-repeat' : 'upload')} ${has ? 'Thay ảnh' : 'Tải ảnh lên'}
          <input type="file" class="visually-hidden" data-pick="${side.key}" accept="${ACCEPT.join(',')}"></label>` : ''}
        ${canEdit && has ? html`<button type="button" class="btn btn-sm btn-link text-danger" data-remove="${side.key}">Gỡ ảnh</button>` : ''}
      </span>
    </figcaption>
  </figure>`;
}

/**
 * Vẽ và gắn xử lý vào host.
 * - card: dữ liệu identityCard từ API; canEdit: được tải/gỡ ảnh; audience: 'admin' | 'customer' (chỉ đổi lời nhắc).
 * - save(patch): gọi API ghi ảnh, patch dạng { frontFileId?: id|null, backFileId?: id|null }, trả identityCard mới.
 * - onChange(card): gọi sau khi lưu thành công.
 */
export function mountIdentityCard(host, { card = EMPTY_CARD, canEdit = false, audience = 'admin', save, onChange } = {}) {
  let current = { ...EMPTY_CARD, ...card };
  let alive = true;
  const busy = new Set();
  const cleanups = [];

  const loadPreviews = () => {
    host.querySelectorAll('[data-img]').forEach(async (img) => {
      const side = SIDES.find((s) => s.key === img.dataset.img);
      const view = img.closest('.sr-idslot-view');
      try {
        const src = previewUrl(await filesApi.downloadUrl(current[side.field]));
        if (!alive || !img.isConnected) return;
        img.addEventListener('load', () => { img.hidden = false; view.querySelector('.sr-idslot-loading')?.remove(); }, { once: true });
        img.addEventListener('error', () => { view.querySelector('.sr-idslot-loading').textContent = 'Không hiện được ảnh. Thử tải lại trang.'; }, { once: true });
        img.src = src;
      } catch {
        if (alive && view.isConnected) view.querySelector('.sr-idslot-loading').textContent = 'Không tải được ảnh. Thử tải lại trang.';
      }
    });
  };

  const render = () => {
    const status = identityStatus(current);
    const when = current.updatedAt ? `Cập nhật ${formatDateTime(current.updatedAt)} ${current.updatedBy === 'customer' ? 'bởi khách' : 'bởi chủ trọ'}` : '';
    setHtml(host, html`<div class="sr-idcard">
      <div class="sr-idcard-head"><span class="sr-badge tone-${status.tone}">${status.label}</span>${when ? html`<small>${when}</small>` : ''}</div>
      <div class="sr-idcard-grid">${SIDES.map((s) => slot(s, current, canEdit))}</div>
      <p class="sr-idcard-note">${icon('shield-lock')} ${audience === 'customer'
    ? 'Ảnh chỉ dùng để xác minh khi thuê phòng. Chỉ bạn và chủ trọ xem được, không hiển thị công khai.'
    : 'Ảnh riêng tư: chỉ chủ trọ và chính khách xem được. Khách cũng có thể tự tải ảnh ở trang tài khoản của họ.'} Chấp nhận JPG, PNG, WEBP tối đa 10 MB.</p>
    </div>`);
    loadPreviews();
  };

  const setBusy = (key, on) => {
    on ? busy.add(key) : busy.delete(key);
    const el = host.querySelector(`[data-slot="${key}"] [data-busy]`);
    if (el) el.hidden = !on;
    host.querySelectorAll(`[data-slot="${key}"] input, [data-slot="${key}"] button[data-remove]`).forEach((x) => { x.disabled = on; });
  };

  const apply = async (side, patch, done) => {
    if (busy.has(side.key)) return;
    setBusy(side.key, true);
    try {
      current = { ...EMPTY_CARD, ...(await save(patch)) };
      if (!alive) return;
      render();
      toast(done);
      onChange?.(current);
    } catch (error) {
      if (alive) setBusy(side.key, false);
      toast(error?.detail || error?.message || 'Chưa lưu được ảnh CCCD. Thử lại sau.', 'error');
    }
  };

  const upload = async (side, file) => {
    if (!file) return;
    if (!ACCEPT.includes(file.type)) { toast('Chỉ nhận ảnh JPG, PNG hoặc WEBP.', 'error'); return; }
    if (file.size > MAX_BYTES) { toast('Ảnh vượt 10 MB. Chọn ảnh nhỏ hơn.', 'error'); return; }
    if (busy.has(side.key)) return;
    setBusy(side.key, true);
    let uploaded;
    try {
      uploaded = await filesApi.upload(file, { visibility: 'private', purpose: 'identity_card' });
    } catch (error) {
      if (alive) setBusy(side.key, false);
      toast(error?.detail || error?.message || 'Tải ảnh lên thất bại. Thử lại sau.', 'error');
      return;
    }
    setBusy(side.key, false);
    await apply(side, { [side.field]: uploaded.id }, `Đã lưu ảnh CCCD ${side.label.toLowerCase()}`);
  };

  const onChangeInput = (event) => {
    const input = event.target.closest('[data-pick]');
    if (!input) return;
    const side = SIDES.find((s) => s.key === input.dataset.pick);
    const file = input.files?.[0];
    input.value = '';
    upload(side, file);
  };

  const onClick = async (event) => {
    const view = event.target.closest('[data-view]');
    const remove = event.target.closest('[data-remove]');
    if (view) {
      const side = SIDES.find((s) => s.key === view.dataset.view);
      try {
        const src = previewUrl(await filesApi.downloadUrl(current[side.field]));
        openModal({ title: `CCCD ${side.label.toLowerCase()}`, size: 'lg', body: html`<img class="sr-idcard-large" src="${src}" alt="Ảnh CCCD ${side.label.toLowerCase()}">` });
      } catch { toast('Không mở được ảnh. Thử lại sau.', 'error'); }
    }
    if (remove) {
      const side = SIDES.find((s) => s.key === remove.dataset.remove);
      if (await confirmDialog({ title: `Gỡ ảnh CCCD ${side.label.toLowerCase()}?`, text: 'Ảnh sẽ không còn trong hồ sơ. Có thể tải ảnh khác lên sau.', confirmText: 'Gỡ ảnh', tone: 'danger' })) {
        apply(side, { [side.field]: null }, `Đã gỡ ảnh CCCD ${side.label.toLowerCase()}`);
      }
    }
  };

  // Kéo thả ảnh vào đúng ô mặt trước/mặt sau.
  const onDragOver = (event) => {
    const el = event.target.closest('[data-slot]');
    if (!canEdit || !el) return;
    event.preventDefault();
    el.classList.add('is-drop');
  };
  const onDragLeave = (event) => event.target.closest('[data-slot]')?.classList.remove('is-drop');
  const onDrop = (event) => {
    const el = event.target.closest('[data-slot]');
    if (!canEdit || !el) return;
    event.preventDefault();
    el.classList.remove('is-drop');
    upload(SIDES.find((s) => s.key === el.dataset.slot), event.dataTransfer?.files?.[0]);
  };

  host.addEventListener('change', onChangeInput);
  host.addEventListener('click', onClick);
  host.addEventListener('dragover', onDragOver);
  host.addEventListener('dragleave', onDragLeave);
  host.addEventListener('drop', onDrop);
  cleanups.push(() => {
    host.removeEventListener('change', onChangeInput);
    host.removeEventListener('click', onClick);
    host.removeEventListener('dragover', onDragOver);
    host.removeEventListener('dragleave', onDragLeave);
    host.removeEventListener('drop', onDrop);
  });
  render();
  return {
    update(next) { current = { ...EMPTY_CARD, ...next }; render(); },
    destroy() { alive = false; cleanups.forEach((fn) => fn()); },
  };
}
