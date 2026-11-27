// Tài khoản của khách. Bố cục kiểu trang cài đặt:
// - Thẻ hồ sơ đầu trang: tên, tình trạng thuê, liên hệ và 3 số liệu nhanh (phòng, cần thanh toán, tiền cọc).
// - Mục lục ghim bên trái + 3 khối cùng khung bên phải: Thông tin cá nhân (đề nghị sửa liên hệ), ảnh CCCD 2 mặt, đổi mật khẩu.
// Giữ id="cccd" vì thông báo nhắc tải CCCD trỏ tới /account#cccd.
import { toast } from '../../components/dialogs.js';
import { announceIdentity } from '../../components/identity-banner.js';
import { identityStatus, mountIdentityCard } from '../../components/identity-card.js';
import { bindForm, formAlert, renderFields } from '../../components/form.js';
import { formModal } from '../../components/modal.js';
import { errorState, icon, link, loadingBlock } from '../../components/ui.js';
import { session } from '../../services/session.js';
import { authApi, portalApi } from '../../services/api.js';
import { formatDate } from '../../utils/date.js';
import { formatPhone, initials } from '../../utils/format.js';
import { formatVnd } from '../../utils/money.js';
import { html, setHtml } from '../../utils/html.js';
import { pageHead } from './common.js';

const PASSWORD_FIELDS = [
  { name: 'currentPassword', label: 'Mật khẩu hiện tại', type: 'password', required: true, autocomplete: 'current-password' },
  { name: 'newPassword', label: 'Mật khẩu mới', type: 'password', required: true, autocomplete: 'new-password' },
  { name: 'confirmPassword', label: 'Nhập lại mật khẩu mới', type: 'password', required: true, autocomplete: 'new-password' },
];

const SECTIONS = [
  { id: 'acc-info', icon: 'person-vcard', label: 'Thông tin cá nhân' },
  { id: 'cccd', icon: 'person-badge', label: 'Căn cước công dân', nav: 'Ảnh CCCD' },
  { id: 'acc-security', icon: 'shield-lock', label: 'Mật khẩu đăng nhập' },
];

const CHANGE_LABELS = { phone: 'Số điện thoại', email: 'Email' };

const RESIDENCE = {
  active: { tone: 'is-ok', icon: 'house-check', label: 'Đang thuê phòng' },
  planned: { tone: 'is-info', icon: 'calendar-check', label: 'Sắp nhận phòng' },
  former: { tone: '', icon: 'clock-history', label: 'Đã từng thuê' },
  none: { tone: '', icon: 'door-open', label: 'Chưa thuê phòng' },
};

/** Giá trị trống hiện chữ mờ thay vì gạch ngang để khách biết mục đó chưa có. */
const valueOr = (value) => (value ? value : html`<span class="cu-acc-empty">Chưa cập nhật</span>`);

function heroStats(profile) {
  const tiles = [];
  const room = profile.currentTenancy?.room;
  if (profile.residenceStatus !== undefined) {
    tiles.push(room
      ? html`<div><dt>${icon('door-open')} Phòng của bạn</dt><dd>${room.code}</dd>
        ${profile.currentTenancy.rentPaid?.paidThrough ? html`<span>Đã đóng tiền đến ${formatDate(profile.currentTenancy.rentPaid.paidThrough)}</span>` : ''}
        ${profile.currentTenancy.status === 'active'
          ? html`<a href="${link(`/my-room?tenancy=${encodeURIComponent(profile.currentTenancy.id)}`)}">${room.propertyName || 'Xem phòng'} ${icon('arrow-right')}</a>`
          : html`<span>${room.propertyName}</span>`}</div>`
      : html`<div><dt>${icon('door-open')} Phòng của bạn</dt><dd>Chưa có</dd><a href="${link('/rooms')}">Tìm phòng trống ${icon('arrow-right')}</a></div>`);
  }
  if (profile.outstandingAmount !== undefined) {
    const due = Number(profile.outstandingAmount) || 0;
    const overdue = Number(profile.overdueAmount) || 0;
    tiles.push(html`<div class="${overdue > 0 ? 'is-danger' : ''}"><dt>${icon('receipt')} Cần thanh toán</dt><dd>${formatVnd(due)}</dd>
      ${due > 0 ? html`<a href="${link('/invoices')}">${overdue > 0 ? `Quá hạn ${formatVnd(overdue)}` : 'Xem hóa đơn'} ${icon('arrow-right')}</a>` : html`<span>Không có khoản cần trả</span>`}</div>`);
  }
  if (profile.depositHeldTotal !== undefined) {
    tiles.push(html`<div><dt>${icon('safe2')} Tiền cọc đang giữ</dt><dd>${formatVnd(Number(profile.depositHeldTotal) || 0)}</dd><span>Quyết toán khi trả phòng</span></div>`);
  }
  return tiles.length ? html`<dl class="cu-acc-stats">${tiles}</dl>` : '';
}

function hero(profile) {
  const residence = RESIDENCE[profile.residenceStatus];
  return html`<section class="cu-acc-hero" aria-label="Hồ sơ của bạn">
    <div class="cu-acc-id">
      <span class="cu-acc-avatar" aria-hidden="true">${initials(profile.fullName)}</span>
      <div class="min-w-0">
        <h2>${profile.fullName}</h2>
        <p class="cu-acc-chips">
          ${residence ? html`<span class="cu-acc-chip ${residence.tone}">${icon(residence.icon)}${residence.label}</span>` : ''}
          ${profile.code ? html`<span class="cu-acc-chip">Mã khách ${profile.code}</span>` : ''}
          ${profile.createdAt ? html`<span class="cu-acc-chip">Tham gia ${formatDate(profile.createdAt)}</span>` : ''}
        </p>
        <ul class="cu-acc-contact">
          <li>${icon('telephone')}<span>${profile.phone ? formatPhone(profile.phone) : 'Chưa có số điện thoại'}</span></li>
          <li>${icon('envelope')}<span>${profile.email || 'Chưa có email'}</span></li>
        </ul>
      </div>
    </div>
    ${heroStats(profile)}
  </section>`;
}

function sectionHead(section, text, action = '') {
  return html`<header class="cu-acc-head">
    <span class="cu-acc-head-icon" aria-hidden="true">${icon(section.icon)}</span>
    <div class="min-w-0"><h2 id="${section.id}-title">${section.label}</h2><p>${text}</p></div>
    ${action ? html`<div class="cu-acc-head-action">${action}</div>` : ''}
  </header>`;
}

function pendingBox(pending) {
  const changes = Object.entries(pending.changes || {});
  return html`<div class="cu-acc-pending" role="status">
    <span class="cu-acc-pending-icon" aria-hidden="true">${icon('hourglass-split')}</span>
    <div class="min-w-0">
      <strong>Đề nghị sửa thông tin đang chờ quản lý duyệt</strong>
      ${changes.length ? html`<ul>${changes.map(([key, value]) => html`<li><span>${CHANGE_LABELS[key] || key}</span>
        <s>${(key === 'phone' ? formatPhone(value?.from) : value?.from) || 'trống'}</s>${icon('arrow-right')}<b>${(key === 'phone' ? formatPhone(value?.to) : value?.to) || 'trống'}</b></li>`)}</ul>` : ''}
      ${pending.createdAt ? html`<small>Gửi ngày ${formatDate(pending.createdAt)}</small>` : ''}
    </div>
    <button type="button" class="btn btn-sm btn-outline-secondary" data-cancel="${pending.id}">${icon('x-circle')} Hủy đề nghị</button>
  </div>`;
}

function infoSection(profile, pending) {
  const doc = profile.identityDocuments?.[0];
  const address = [profile.address?.line, profile.address?.locality, profile.address?.province].filter(Boolean).join(', ');
  const emergency = [profile.emergencyContactName, profile.emergencyContactPhone && formatPhone(profile.emergencyContactPhone)].filter(Boolean).join(' · ');
  const action = pending ? '' : html`<button type="button" class="btn btn-outline-primary btn-sm" data-edit>${icon('pencil-square')} Đề nghị sửa</button>`;
  return html`<section class="cu-acc-section" id="acc-info" aria-labelledby="acc-info-title">
    ${sectionHead(SECTIONS[0], 'Chủ trọ dùng thông tin này trên hợp đồng và khi cần liên hệ với bạn.', action)}
    <dl class="cu-acc-fields">
      <div><dt>Họ và tên</dt><dd>${profile.fullName}</dd></div>
      <div><dt>Ngày sinh</dt><dd>${valueOr(profile.dateOfBirth && formatDate(profile.dateOfBirth))}</dd></div>
      <div><dt>Số điện thoại</dt><dd>${valueOr(profile.phone && formatPhone(profile.phone))}</dd></div>
      <div><dt>Email</dt><dd class="cu-acc-break">${valueOr(profile.email)}</dd></div>
      <div class="is-wide"><dt>Địa chỉ thường trú</dt><dd>${valueOr(address)}</dd></div>
      <div><dt>Người liên hệ khẩn cấp</dt><dd>${valueOr(emergency)}</dd></div>
      <div><dt>Số giấy tờ</dt><dd>${doc ? html`${doc.numberMasked}${doc.verified ? html` <span class="cu-acc-verified">${icon('patch-check-fill')} Đã đối chiếu</span>` : ''}` : valueOr('')}</dd></div>
    </dl>
    ${pending ? pendingBox(pending) : html`<p class="cu-acc-foot">${icon('info-circle')}<span>Số điện thoại và email được sửa qua <b>đề nghị</b> để quản lý duyệt. Các thông tin khác, vui lòng liên hệ chủ trọ.</span></p>`}
  </section>`;
}

const RULES = [
  { key: 'length', label: 'Ít nhất 8 ký tự' },
  { key: 'different', label: 'Khác mật khẩu hiện tại' },
  { key: 'match', label: 'Nhập lại khớp mật khẩu mới' },
];

function securitySection() {
  return html`<section class="cu-acc-section" id="acc-security" aria-labelledby="acc-security-title">
    ${sectionHead(SECTIONS[2], 'Đổi mật khẩu dùng để đăng nhập SmartRent. Sau khi đổi, bạn đăng nhập lại bằng mật khẩu mới.')}
    <form novalidate data-password class="cu-acc-password">
      <div class="cu-acc-password-fields">${formAlert()}${renderFields(PASSWORD_FIELDS)}</div>
      <aside class="cu-acc-rules" aria-label="Yêu cầu mật khẩu">
        <h3>${icon('shield-check')} Yêu cầu mật khẩu</h3>
        <ul>${RULES.map((r) => html`<li data-rule="${r.key}">${icon('circle')}<span>${r.label}</span></li>`)}</ul>
        <p>Nên kết hợp chữ hoa, chữ thường và số. Không dùng lại mật khẩu của tài khoản khác.</p>
      </aside>
      <div class="cu-acc-form-foot">
        <span>${icon('box-arrow-right')} Bạn sẽ được đăng xuất sau khi đổi mật khẩu.</span>
        <button type="submit" class="btn btn-primary">${icon('key')} Cập nhật mật khẩu</button>
      </div>
    </form>
  </section>`;
}

/** Nút hiện/ẩn mật khẩu gắn vào từng ô mật khẩu (form dùng chung không có sẵn). */
function addPasswordToggles(form) {
  form.querySelectorAll('input[type="password"]').forEach((input) => {
    const wrap = document.createElement('div');
    wrap.className = 'cu-acc-pw';
    input.replaceWith(wrap);
    wrap.append(input);
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'cu-acc-pw-toggle';
    button.setAttribute('aria-label', 'Hiện mật khẩu');
    button.innerHTML = '<i class="bi bi-eye" aria-hidden="true"></i>';
    button.addEventListener('click', () => {
      const show = input.type === 'password';
      input.type = show ? 'text' : 'password';
      button.setAttribute('aria-label', show ? 'Ẩn mật khẩu' : 'Hiện mật khẩu');
      button.innerHTML = `<i class="bi bi-${show ? 'eye-slash' : 'eye'}" aria-hidden="true"></i>`;
    });
    wrap.append(button);
  });
}

/** Mục lục: bấm để cuộn tới khối, khối đang xem được tô sáng. */
function bindNav(root) {
  const buttons = [...root.querySelectorAll('[data-goto]')];
  const setActive = (id) => buttons.forEach((b) => {
    const on = b.dataset.goto === id;
    b.classList.toggle('is-active', on);
    if (on) b.setAttribute('aria-current', 'true');
    else b.removeAttribute('aria-current');
  });
  buttons.forEach((b) => b.addEventListener('click', () => {
    const target = root.querySelector(`#${b.dataset.goto}`);
    if (!target) return;
    setActive(b.dataset.goto);
    const reduce = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    target.scrollIntoView({ behavior: reduce ? 'auto' : 'smooth', block: 'start' });
  }));
  const observer = new IntersectionObserver((entries) => {
    const visible = entries.filter((e) => e.isIntersecting).sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top)[0];
    if (visible) setActive(visible.target.id);
  }, { rootMargin: '-25% 0px -65% 0px' });
  SECTIONS.forEach((s) => { const el = root.querySelector(`#${s.id}`); if (el) observer.observe(el); });
  return () => observer.disconnect();
}

export default async function AccountPage(ctx) {
  ctx.setTitle('Tài khoản của tôi');
  setHtml(ctx.outlet, html`<div class="cu-page cu-acc-page" data-root>${loadingBlock(6)}</div>`);
  const root = ctx.outlet.querySelector('[data-root]');
  let profile;
  try {
    profile = (await portalApi.profile()).profiles[0];
  } catch (error) {
    if (error?.isAborted || ctx.signal.aborted) return;
    setHtml(root, errorState(error));
    return;
  }
  if (ctx.signal.aborted) return;

  const pending = (profile.changeRequests || []).find((r) => r.status === 'pending');
  const identity = profile.identityCard || {};
  setHtml(root, html`${pageHead({ title: 'Tài khoản của tôi', subtitle: 'Hồ sơ thuê phòng, giấy tờ tùy thân và bảo mật đăng nhập.' })}
    ${hero(profile)}
    <div class="cu-acc-layout">
      <nav class="cu-acc-nav" aria-label="Các mục tài khoản">
        <ul>${SECTIONS.map((s, i) => html`<li><button type="button" data-goto="${s.id}" class="${i === 0 ? 'is-active' : ''}">
          ${icon(s.icon)}<span>${s.nav || s.label}</span>${s.id === 'cccd' ? html`<em class="cu-acc-flag" data-idflag hidden>Thiếu ảnh</em>` : ''}</button></li>`)}</ul>
        <p class="cu-acc-nav-note">${icon('lock')}<span>Thông tin của bạn chỉ bạn và chủ trọ xem được.</span></p>
      </nav>
      <div class="cu-acc-main">
        ${infoSection(profile, pending)}
        <section class="cu-acc-section" id="cccd" tabindex="-1" aria-labelledby="cccd-title">
          ${sectionHead(SECTIONS[1], 'Ảnh 2 mặt căn cước công dân để chủ trọ xác minh hồ sơ thuê phòng.')}
          <p class="cu-card-lead" data-idlead></p>
          <div data-idcard-host></div>
        </section>
        ${securitySection()}
      </div>
    </div>`);

  // CCCD: lời nhắc trong khối và cờ "Thiếu ảnh" trên mục lục cùng cập nhật khi khách tải ảnh.
  const lead = root.querySelector('[data-idlead]');
  const flag = root.querySelector('[data-idflag]');
  const setLead = (card) => {
    const status = identityStatus(card);
    lead.textContent = card.complete
      ? 'Chủ trọ đã nhận đủ ảnh 2 mặt. Bạn có thể thay ảnh nếu giấy tờ mới hoặc ảnh chưa rõ.'
      : `${status.label}. Vui lòng tải ảnh rõ nét cả mặt trước và mặt sau để chủ trọ xác minh hồ sơ thuê phòng.`;
    lead.classList.toggle('is-warn', !card.complete);
    flag.hidden = Boolean(card.complete);
  };
  setLead(identity);
  const card = mountIdentityCard(root.querySelector('[data-idcard-host]'), {
    card: identity, canEdit: true, audience: 'customer',
    save: (patch) => portalApi.setIdentityCard(patch),
    onChange: (next) => { setLead(next); announceIdentity(next); },
  });
  ctx.onCleanup(() => card.destroy());
  ctx.onCleanup(bindNav(root));
  if (ctx.hash === '#cccd' || window.location.hash === '#cccd') requestAnimationFrame(() => root.querySelector('#cccd')?.scrollIntoView({ block: 'start' }));

  root.querySelector('[data-edit]')?.addEventListener('click', async () => {
    const result = await formModal({
      title: 'Đề nghị sửa thông tin liên hệ', submitLabel: 'Gửi đề nghị',
      fields: [
        { name: 'changes.phone', label: 'Số điện thoại', type: 'tel', autocomplete: 'tel' },
        { name: 'changes.email', label: 'Email', type: 'email', autocomplete: 'email' },
        { name: 'reason', label: 'Lý do', optional: true },
      ],
      values: { changes: { phone: profile.phone, email: profile.email } },
      onSubmit: (v) => portalApi.requestProfileChange({ ...v, tenantId: profile.id }),
    });
    if (result) {
      toast('Đã gửi đề nghị tới quản lý');
      ctx.refresh();
    }
  });

  root.querySelector('[data-cancel]')?.addEventListener('click', async (event) => {
    try {
      await portalApi.cancelProfileChange(event.currentTarget.dataset.cancel);
      toast('Đã hủy đề nghị');
      ctx.refresh();
    } catch (error) {
      toast(error.message || 'Chưa hủy được đề nghị', 'error');
    }
  });

  const form = root.querySelector('[data-password]');
  addPasswordToggles(form);
  // Danh sách yêu cầu đổi trạng thái ngay khi gõ; kiểm tra khi gửi dùng đúng các điều kiện này.
  const rules = Object.fromEntries(RULES.map((r) => [r.key, form.querySelector(`[data-rule="${r.key}"]`)]));
  const valueOf = (name) => form.querySelector(`[data-field="${name}"]`)?.value || '';
  const checkRules = () => {
    const current = valueOf('currentPassword');
    const next = valueOf('newPassword');
    const confirm = valueOf('confirmPassword');
    const state = { length: next.length >= 8, different: Boolean(next) && next !== current, match: Boolean(confirm) && next === confirm };
    Object.entries(state).forEach(([key, ok]) => {
      rules[key].classList.toggle('is-ok', ok);
      rules[key].querySelector('.bi').className = `bi bi-${ok ? 'check-circle-fill' : 'circle'}`;
    });
  };
  form.addEventListener('input', checkRules);
  const binding = bindForm(form, {
    fields: PASSWORD_FIELDS, guardDirty: false, submittingLabel: 'Đang cập nhật…',
    validate: (v) => {
      if (v.newPassword && v.newPassword.length < 8) return { newPassword: ['Mật khẩu mới cần ít nhất 8 ký tự.'] };
      if (v.newPassword && v.newPassword === v.currentPassword) return { newPassword: ['Mật khẩu mới phải khác mật khẩu hiện tại.'] };
      if (v.newPassword !== v.confirmPassword) return { confirmPassword: ['Mật khẩu nhập lại chưa khớp.'] };
      return null;
    },
    onSubmit: async ({ currentPassword, newPassword }) => {
      await authApi.changePassword({ currentPassword, newPassword });
      session.clearLocal();
      ctx.navigate('/login');
      form.reset();
      toast('Đã đổi mật khẩu');
    },
  });
  ctx.onCleanup(() => binding.destroy());
}
