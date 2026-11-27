// Dải nhắc ở khu khách: tài khoản khách chưa tải đủ 2 mặt CCCD thì được mời tải ảnh. Cập nhật ngay khi khách tải xong ở trang tài khoản.
import { href } from '../router/router.js';
import { portalApi } from '../services/api.js';
import { html, setHtml } from '../utils/html.js';
import { icon } from './ui.js';

const DISMISS_KEY = 'smartrent.identityBanner.dismissed';
const readDismissed = () => { try { return sessionStorage.getItem(DISMISS_KEY) === '1'; } catch { return false; } };
const writeDismissed = () => { try { sessionStorage.setItem(DISMISS_KEY, '1'); } catch { /* bỏ qua */ } };

/** Sự kiện trang tài khoản phát ra khi ảnh CCCD đổi: detail là identityCard mới. */
export const IDENTITY_CHANGED = 'sr:identity-changed';
export const announceIdentity = (card) => document.dispatchEvent(new CustomEvent(IDENTITY_CHANGED, { detail: card }));

/** host: phần tử trống trong khung khách. Trả { setPath(path), destroy() }; banner ẩn ở trang tài khoản vì ô tải ảnh đã nằm ngay đó. */
export function mountIdentityBanner(host) {
  let card = null;
  let path = '';
  let alive = true;
  let dismissed = readDismissed();

  const render = () => {
    const missing = card && !card.complete;
    if (!missing || dismissed || path === '/account') { setHtml(host, ''); return; }
    const detail = card.hasFront || card.hasBack
      ? `Hồ sơ của bạn còn thiếu ${card.hasFront ? 'mặt sau' : 'mặt trước'} CCCD.`
      : 'Hồ sơ của bạn chưa có ảnh CCCD.';
    setHtml(host, html`<aside class="sr-idbanner" role="region" aria-label="Nhắc tải ảnh CCCD">
      <span class="sr-idbanner-icon">${icon('person-vcard')}</span>
      <span class="sr-idbanner-text"><strong>Vui lòng tải ảnh 2 mặt CCCD</strong> (mặt trước và mặt sau). ${detail} ${card.hasFront || card.hasBack ? '' : 'Chủ trọ cần ảnh này để xác minh hồ sơ thuê phòng.'}</span>
      <a class="btn btn-sm btn-primary" href="${href('/account#cccd')}">${icon('upload')} Tải ảnh CCCD</a>
      <button type="button" class="btn-close" data-dismiss-idbanner aria-label="Để sau"></button>
    </aside>`);
  };

  const onClick = (event) => {
    if (!event.target.closest('[data-dismiss-idbanner]')) return;
    dismissed = true;
    writeDismissed();
    render();
  };
  const onChanged = (event) => { card = event.detail; render(); };
  host.addEventListener('click', onClick);
  document.addEventListener(IDENTITY_CHANGED, onChanged);

  // Lỗi mạng hoặc khách chưa có hồ sơ thì không hiện gì: banner chỉ là lời nhắc, không chặn việc dùng trang.
  portalApi.profile().then((result) => {
    if (!alive) return;
    card = result.profiles?.[0]?.identityCard || null;
    render();
  }).catch(() => {});

  return {
    setPath(next) { path = next; render(); },
    destroy() { alive = false; host.removeEventListener('click', onClick); document.removeEventListener(IDENTITY_CHANGED, onChanged); },
  };
}
