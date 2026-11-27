// Hồ sơ khách chia thành 4 mục để chọn: Thông tin và tài khoản, Hợp đồng, Phòng, Hóa đơn.
// Đề nghị sửa hồ sơ của khách luôn hiện phía trên các mục vì cần xử lý ngay. Mục đang xem lưu trong ?tab= để tải lại vẫn ở đúng chỗ.
import { invoiceBadges, statBand } from '../../components/admin-kit.js';
import { badge } from '../../components/badges.js';
import { reasonDialog, runAction, toast } from '../../components/dialogs.js';
import { identityBadge, mountIdentityCard } from '../../components/identity-card.js';
import { formModal } from '../../components/modal.js';
import { bindTabs, tabBar, tabPanel } from '../../components/tabs.js';
import { errorState, icon, link, loadingBlock, note, pageHeader, plate } from '../../components/ui.js';
import { replaceQuery } from '../../router/router.js';
import { contractsApi, profileRequestsApi, tenantsApi } from '../../services/api.js';
import { session } from '../../services/session.js';
import { formatDate, formatDateTime } from '../../utils/date.js';
import { formatPhone, initials } from '../../utils/format.js';
import { formatVnd } from '../../utils/money.js';
import { html, setHtml } from '../../utils/html.js';
import { bindActions, dataChanged } from './common.js';
import { tenantFormModal, tenantPasswordModal } from './tenant-dialogs.js';

const FIELD_LABELS = { fullName: 'Họ tên', phone: 'Điện thoại', email: 'Email', emergencyContactName: 'Người liên hệ khẩn cấp', emergencyContactPhone: 'Điện thoại khẩn cấp', address: 'Địa chỉ' };
const showValue = (value) => (value && typeof value === 'object' ? Object.values(value).filter(Boolean).join(', ') : value) || '(trống)';
const TABS = ['info', 'contracts', 'rooms', 'invoices'];
// Trạng thái đợt thuê dùng chung nhãn với "tình trạng ở".
const STAY = { active: 'active', planned: 'planned', ended: 'former', cancelled: 'none' };
const row = (label, value) => html`<div><dt>${label}</dt><dd>${value || html`<span class="text-muted-sr">—</span>`}</dd></div>`;

export default async function TenantDetailPage(ctx) {
  const id = ctx.params.id;
  const canWrite = session.can('tenants.write');
  let t;
  let card = null;
  let tab = TABS.includes(ctx.query.tab) ? ctx.query.tab : 'info';

  const render = async () => {
    card?.destroy();
    card = null;
    setHtml(ctx.outlet, loadingBlock(10));
    let contracts = [];
    try {
      [t, contracts] = await Promise.all([tenantsApi.get(id), session.can('contracts.read') ? contractsApi.list({ tenantId: id, pageSize: 50 }).then((r) => r.items) : []]);
    } catch (error) {
      setHtml(ctx.outlet, errorState(error));
      return;
    }
    ctx.setTitle(t.fullName);
    const pending = t.profileChangeRequests.filter((p) => p.status === 'pending');
    const current = t.tenancies.find((x) => x.status === 'active') || t.tenancies.find((x) => x.status === 'planned');
    const identity = t.identityCard || {};
    const address = t.address || {};
    const invoices = t.invoices || [];
    const tabs = [
      { id: 'info', label: 'Thông tin và tài khoản', icon: 'person-vcard', alert: identity.complete ? '' : 'Chưa đủ ảnh CCCD' },
      { id: 'contracts', label: 'Hợp đồng', icon: 'file-earmark-text', count: contracts.length },
      { id: 'rooms', label: 'Phòng', icon: 'door-open', count: t.tenancies.length },
      t.invoices && { id: 'invoices', label: 'Hóa đơn', icon: 'receipt', count: invoices.length, alert: t.overdueAmount ? 'Có hóa đơn quá hạn' : '' },
    ].filter(Boolean);
    if (!tabs.some((x) => x.id === tab)) tab = 'info';

    // Một cột xếp dọc, mỗi khối rộng hết bề ngang: tài khoản đăng nhập, thông tin khách hàng, rồi CCCD.
    const infoPanel = html`<div class="ad-sections">
      <section class="sr-panel"><div class="sr-panel-head"><h2>Tài khoản đăng nhập</h2>
        ${canWrite && t.account ? html`<div class="sr-panel-actions"><button type="button" class="btn btn-outline-secondary btn-sm" data-action="password">${icon('key')} Đổi mật khẩu</button></div>` : ''}</div>
        <div class="sr-panel-body">
          ${t.account ? html`<div class="ad-info-groups">
            <div class="ad-info-group"><h3>Đăng nhập</h3><dl class="ad-kv">
              ${row('Email', t.account.email)}
              ${row('Trạng thái', t.account.isActive ? html`<span class="sr-badge tone-ok">Đang hoạt động</span>` : html`<span class="sr-badge tone-danger">Đã khóa</span>`)}
              ${row('Đăng nhập gần nhất', t.account.lastLoginAt ? formatDateTime(t.account.lastLoginAt) : 'Chưa đăng nhập')}
            </dl></div>
            <div class="ad-info-group"><h3>Hồ sơ</h3><dl class="ad-kv">
              ${row('Tình trạng ở', badge('residence', t.residenceStatus))}
              ${row('Tạo ngày', t.createdAt ? formatDate(t.createdAt) : '')}
            </dl></div></div>`
    : html`<div class="ad-info-groups">
            <div class="ad-info-group"><p class="small text-muted-sr mb-2">Khách chưa có tài khoản nên chưa xem được hóa đơn và chưa tự tải ảnh CCCD được.</p>
              ${canWrite ? html`<button type="button" class="btn btn-outline-primary btn-sm" data-action="invite">${icon('envelope')} Mời tạo tài khoản</button>` : ''}</div>
            <div class="ad-info-group"><h3>Hồ sơ</h3><dl class="ad-kv">
              ${row('Tình trạng ở', badge('residence', t.residenceStatus))}
              ${row('Tạo ngày', t.createdAt ? formatDate(t.createdAt) : '')}
            </dl></div></div>`}
        </div></section>
      <section class="sr-panel"><div class="sr-panel-head"><h2>Thông tin khách hàng</h2>
        ${canWrite ? html`<div class="sr-panel-actions"><button type="button" class="btn btn-outline-primary btn-sm" data-action="edit">${icon('pencil')} Sửa thông tin</button></div>` : ''}</div>
        <div class="sr-panel-body ad-info-groups">
          <div class="ad-info-group"><h3>Cá nhân và liên hệ</h3><dl class="ad-kv">
            ${row('Họ tên', t.fullName)}
            ${row('Mã khách', t.code)}
            ${row('Điện thoại', t.phone ? html`<a href="tel:${t.phone}">${formatPhone(t.phone)}</a>` : '')}
            ${row('Email', t.email)}
            ${row('Ngày sinh', t.dateOfBirth ? formatDate(t.dateOfBirth) : '')}
          </dl></div>
          <div class="ad-info-group"><h3>Địa chỉ thường trú</h3><dl class="ad-kv">
            ${row('Tỉnh / Thành phố', address.province)}
            ${row('Phường / Xã', address.locality)}
            ${row('Số nhà, đường', address.line)}
          </dl>
            <h3 class="mt-3">Liên hệ khẩn cấp</h3><dl class="ad-kv">
            ${row('Người liên hệ', t.emergencyContactName)}
            ${row('Điện thoại', t.emergencyContactPhone ? html`<a href="tel:${t.emergencyContactPhone}">${formatPhone(t.emergencyContactPhone)}</a>` : '')}
          </dl></div>
          ${t.notes ? html`<div class="ad-info-group ad-info-wide"><h3>Ghi chú</h3><p class="mb-0">${t.notes}</p></div>` : ''}
        </div></section>
      <section class="sr-panel"><div class="sr-panel-head"><h2>Căn cước công dân (CCCD)</h2><span class="sr-panel-note">Khách tự tải ảnh ở trang tài khoản của họ, chủ trọ cũng tải thay được</span></div>
        <div class="sr-panel-body" data-idcard-host></div></section>
    </div>`;

    const contractsPanel = html`<section class="sr-panel"><div class="sr-panel-head"><h2>Hợp đồng</h2>
      ${session.can('tenancies.checkin') && !current?.contract ? html`<div class="sr-panel-actions"><a class="btn btn-outline-primary btn-sm" href="${link(current ? `/admin/contracts/new?tenancyId=${current.id}` : `/admin/contracts/new?tenantId=${id}`)}">${icon('file-earmark-plus')} ${current ? 'Bổ sung hợp đồng' : 'Tạo hợp đồng'}</a></div>` : ''}</div>
      ${contracts.length ? html`<div class="table-responsive"><table class="table align-middle mb-0"><thead><tr><th>Mã</th><th>Phòng</th><th>Thời hạn</th><th class="text-end">Tiền thuê</th><th>Trạng thái</th></tr></thead><tbody>
        ${contracts.map((k) => html`<tr><td><a class="fw-semibold" href="${link(`/admin/contracts/${k.id}`)}">${k.code}</a></td><td>${plate(k.room)}</td>
          <td class="num">${formatDate(k.effectiveFrom)} – ${formatDate(k.displayEndOn)}</td><td class="text-end num">${formatVnd(k.rent)}</td><td>${badge('contract', k.status)}</td></tr>`)}</tbody></table></div>`
    : html`<p class="ad-mini-empty">Khách chưa có hợp đồng.</p>`}</section>`;

    const roomsPanel = html`<section class="sr-panel"><div class="sr-panel-head"><h2>Phòng đang ở và đã ở</h2><span class="sr-panel-note">${t.tenancies.length} đợt thuê</span></div>
      ${t.tenancies.length ? html`<ul class="ad-stays">${t.tenancies.map((x) => {
    const contract = contracts.find((k) => k.room?.id === x.room.id);
    return html`<li><span class="ad-stay-room">${plate(x.room)}</span>
        <span class="ad-stay-body"><strong>${x.room.propertyName || 'Cơ sở'}</strong>
          <small>${contract ? `${formatDate(contract.effectiveFrom)} – ${formatDate(contract.displayEndOn)}` : 'Chưa có hợp đồng cho phòng này'}${x.role === 'resident' ? ' · ở cùng' : ''}</small></span>
        <span class="ad-stay-end">${badge('residence', STAY[x.status] || 'none')}${contract ? html` <a class="btn btn-link btn-sm" href="${link(`/admin/contracts/${contract.id}`)}">Xem hợp đồng</a>` : ''}</span></li>`;
  })}</ul>` : html`<p class="ad-mini-empty">Khách chưa thuê phòng nào.</p>`}</section>
      ${t.tickets.length ? html`<section class="sr-panel ad-mini"><div class="sr-panel-head"><h2>Yêu cầu hỗ trợ</h2><span class="sr-panel-note">${t.tickets.length} yêu cầu</span></div><ul>${t.tickets.slice(0, 8).map((k) => html`<li><a href="${link(`/admin/tickets/${k.id}`)}"><span class="ad-mini-text"><strong>${k.title}</strong><small>${k.code}</small></span><span class="ad-mini-end">${badge('ticket', k.status)}</span></a></li>`)}</ul></section>` : ''}`;

    const invoicesPanel = t.invoices ? html`<section class="sr-panel"><div class="sr-panel-head"><h2>Hóa đơn</h2><span class="sr-panel-note">${invoices.length} hóa đơn · còn nợ ${formatVnd(t.outstandingAmount)}</span></div>
      ${invoices.length ? html`<div class="table-responsive"><table class="table align-middle mb-0"><thead><tr><th>Mã</th><th>Phòng</th><th>Hạn</th><th class="text-end">Tổng</th><th class="text-end">Còn lại</th><th>Trạng thái</th></tr></thead><tbody>
        ${invoices.map((i) => html`<tr><td><a class="fw-semibold" href="${link(`/admin/invoices/${i.id}`)}">${i.code}</a></td><td>${plate(i.room)}</td><td class="num">${formatDate(i.dueOn)}</td>
          <td class="text-end num">${formatVnd(i.totalAmount)}</td><td class="text-end num">${formatVnd(i.outstandingAmount)}</td><td>${invoiceBadges(i)}</td></tr>`)}</tbody></table></div>`
    : html`<p class="ad-mini-empty">Chưa có hóa đơn.</p>`}</section>` : '';

    setHtml(ctx.outlet, html`${pageHeader({
      title: t.fullName,
      titleExtra: html`${badge('residence', t.residenceStatus)} <span data-idbadge>${identityBadge(identity)}</span>`,
      subtitle: [t.code, t.account ? 'Có tài khoản đăng nhập' : 'Chưa có tài khoản'].filter(Boolean).join(' · '),
      breadcrumbs: [{ label: 'Khách thuê', href: '/admin/tenants' }, { label: t.fullName }],
      actions: canWrite ? html`<button type="button" class="btn btn-primary btn-sm" data-action="edit">${icon('pencil')} Sửa thông tin</button>` : '',
    })}
    ${pending.map((p) => html`<section class="sr-panel is-callout"><div class="sr-panel-head"><h2>Khách đề nghị sửa hồ sơ</h2><span class="sr-panel-note">Gửi ${formatDateTime(p.createdAt)}</span>
      ${canWrite ? html`<div class="sr-panel-actions"><button type="button" class="btn btn-outline-secondary btn-sm" data-action="reject-profile" data-id="${p.id}">Từ chối</button><button type="button" class="btn btn-primary btn-sm" data-action="approve-profile" data-id="${p.id}">Duyệt</button></div>` : ''}</div>
      <div class="sr-panel-body"><ul class="ad-changes">${Object.entries(p.changes).map(([field, change]) => html`<li><span>${FIELD_LABELS[field] || field}</span><span class="text-muted-sr">${showValue(change.from)}</span>${icon('arrow-right')}<strong>${showValue(change.to)}</strong></li>`)}</ul>
        ${p.reason ? html`<p class="small text-muted-sr mt-2 mb-0">Lý do: ${p.reason}</p>` : ''}</div></section>`)}
    ${statBand([
    { label: 'Phòng đang thuê', value: current ? current.room.code : 'Chưa thuê', note: current?.room.propertyName, href: current ? `/admin/rooms/${current.room.id}` : null },
    t.invoices && { label: 'Còn nợ', value: formatVnd(t.outstandingAmount), note: t.overdueAmount ? `Quá hạn ${formatVnd(t.overdueAmount)}` : 'Không có nợ quá hạn', tone: t.overdueAmount ? 'danger' : null },
    { label: 'Cọc đang giữ', value: formatVnd(t.depositHeldTotal) },
    { label: 'Hợp đồng', value: contracts.length },
  ])}
    <div class="sr-tabset" data-tabset>
      ${tabBar(tabs, tab, 'Các mục hồ sơ khách')}
      ${tabPanel('info', tab, infoPanel)}
      ${tabPanel('contracts', tab, contractsPanel)}
      ${tabPanel('rooms', tab, roomsPanel)}
      ${t.invoices ? tabPanel('invoices', tab, invoicesPanel) : ''}
    </div>`);

    cleanupTabs?.();
    cleanupTabs = bindTabs(ctx.outlet.querySelector('[data-tabset]'), (next) => { tab = next; replaceQuery(next === 'info' ? {} : { tab: next }); });
    card = mountIdentityCard(ctx.outlet.querySelector('[data-idcard-host]'), {
      card: identity, canEdit: canWrite, audience: 'admin',
      save: (patch) => tenantsApi.setIdentityCard(id, patch),
      onChange: (next) => {
        t.identityCard = next;
        setHtml(ctx.outlet.querySelector('[data-idbadge]'), identityBadge(next));
        ctx.outlet.querySelector('#tab-info .sr-tab-alert')?.remove();
        if (!next.complete) ctx.outlet.querySelector('#tab-info')?.insertAdjacentHTML('beforeend', '<span class="sr-tab-alert" title="Chưa đủ ảnh CCCD"></span>');
        dataChanged();
      },
    });
  };

  let cleanupTabs = null;
  await render();
  ctx.onCleanup(() => { cleanupTabs?.(); card?.destroy(); });
  ctx.onCleanup(bindActions(ctx.outlet, {
    edit: async () => {
      if (await tenantFormModal(t)) {
        toast('Đã lưu thông tin khách');
        dataChanged();
        await render();
      }
    },
    password: async () => {
      if ((await tenantPasswordModal(t)) !== null) {
        toast('Đã đổi mật khẩu. Khách cần đăng nhập lại.');
      }
    },
    invite: async () => {
      const result = await runAction(() => tenantsApi.invitePortal(id));
      if (result) toast(`Đã tạo thư mời đặt mật khẩu cho ${result.toEmail}`, 'info');
    },
    'approve-profile': async (btn) => {
      const result = await formModal({
        title: 'Duyệt đề nghị sửa hồ sơ', submitLabel: 'Duyệt', intro: note('Thông tin mới được cập nhật vào hồ sơ khách ngay khi duyệt.'),
        fields: [{ name: 'reviewNotes', label: 'Ghi chú', type: 'textarea', rows: 2, optional: true }],
        onSubmit: (v) => profileRequestsApi.approve(btn.dataset.id, v.reviewNotes),
      });
      if (result) {
        toast('Đã duyệt đề nghị');
        dataChanged();
        await render();
      }
    },
    'reject-profile': async (btn) => {
      const reason = await reasonDialog({ title: 'Từ chối đề nghị', label: 'Lý do từ chối', text: 'Khách thấy lý do này trong tài khoản của mình.', confirmText: 'Từ chối', tone: 'danger' });
      if (reason && await runAction(() => profileRequestsApi.reject(btn.dataset.id, reason), { success: 'Đã từ chối đề nghị' })) {
        dataChanged();
        await render();
      }
    },
  }));
}
