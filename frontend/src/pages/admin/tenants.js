// Khách thuê: tìm theo tên/điện thoại/phòng, xem phòng đang thuê, công nợ và tình trạng ảnh CCCD; mở hồ sơ để xem hợp đồng, phòng, hóa đơn và sửa thông tin.
import { rowActions } from '../../components/admin-kit.js';
import { badge, options } from '../../components/badges.js';
import { toast } from '../../components/dialogs.js';
import { identityBadge } from '../../components/identity-card.js';
import { mountList } from '../../components/list-page.js';
import { icon, link, pageHeader, person, plate } from '../../components/ui.js';
import { tenantsApi } from '../../services/api.js';
import { session } from '../../services/session.js';
import { formatPhone } from '../../utils/format.js';
import { html, setHtml } from '../../utils/html.js';
import { bindActions, dataChanged, moneyCell } from './common.js';
import { tenantFormModal } from './tenant-dialogs.js';

export default function TenantsPage(ctx) {
  ctx.setTitle('Khách thuê');
  const canWrite = session.can('tenants.write');
  setHtml(ctx.outlet, html`${pageHeader({
    title: 'Khách thuê',
    subtitle: 'Tài khoản và hồ sơ của khách. Khách đã rời phòng vẫn giữ lịch sử hợp đồng và công nợ.',
    actions: canWrite ? html`<button type="button" class="btn btn-primary btn-sm" data-action="add">${icon('person-plus')} Thêm khách</button>` : '',
  })}<div data-list></div>`);

  const list = mountList(ctx, ctx.outlet.querySelector('[data-list]'), {
    filters: [
      { name: 'q', type: 'search', label: 'Tìm khách', placeholder: 'Tên, mã khách, điện thoại, email, phòng' },
      { name: 'propertyId', type: 'property' },
      { name: 'residenceStatus', type: 'select', label: 'Tình trạng ở', options: options('residence') },
      { name: 'identity', type: 'select', label: 'Ảnh CCCD', options: [{ value: 'missing', label: 'Chưa đủ 2 mặt' }, { value: 'complete', label: 'Đã đủ 2 mặt' }] },
    ],
    quick: [
      { label: 'Đang ở', params: { residenceStatus: 'active' } },
      { label: 'Còn nợ', params: { debt: 'outstanding' } },
      { label: 'Có đề nghị sửa hồ sơ', params: { profileRequests: 'pending' } },
      { label: 'Thiếu ảnh CCCD', params: { identity: 'missing' } },
    ],
    columns: [
      { title: 'Khách thuê', sortKey: 'fullName', render: (t) => html`<a class="ad-person-link" href="${link(`/admin/tenants/${t.id}`)}">${person(t.fullName, t.code)}</a>` },
      { title: 'Liên hệ', render: (t) => html`<span class="num">${t.phone ? formatPhone(t.phone) : html`<span class="text-muted-sr">Chưa có số</span>`}</span><div class="small text-muted-sr text-truncate">${t.email || ''}</div>` },
      { title: 'Phòng đang thuê', render: (t) => (t.currentTenancy ? html`${plate(t.currentTenancy.room)}${t.currentTenancy.room.propertyName ? html`<div class="small text-muted-sr">${t.currentTenancy.room.propertyName}${t.currentTenancy.role === 'resident' ? ' · ở cùng' : ''}</div>` : ''}` : html`<span class="text-muted-sr">—</span>`) },
      { title: 'Còn nợ', sortKey: 'outstandingAmount', className: 'text-end', render: (t) => html`${moneyCell(t.outstandingAmount, { danger: true })}${t.overdueAmount ? html`<div class="small text-danger">Quá hạn</div>` : ''}` },
      { title: 'Ảnh CCCD', render: (t) => identityBadge(t.identityCard) },
      { title: 'Tình trạng', render: (t) => html`${badge('residence', t.residenceStatus)}${t.hasPendingProfileRequest ? html` <span class="sr-badge tone-wash no-dot">Đề nghị sửa</span>` : ''}` },
      { title: '', className: 'text-end ad-actions-col', priority: 2, render: (t) => rowActions([{ href: `/admin/tenants/${t.id}`, label: `Xem hồ sơ ${t.fullName}`, icon: 'eye' }]) },
    ],
    fetch: (q, o) => tenantsApi.list(q, o),
    order: [[0, 'asc']],
    rowHref: (t) => `/admin/tenants/${t.id}`,
    exportSpec: {
      kind: 'tenants', filename: 'khach-thue',
      columns: [{ label: 'Mã', key: 'code' }, { label: 'Họ tên', key: 'fullName' }, { label: 'Điện thoại', key: 'phone' }, { label: 'Email', key: 'email' }, { label: 'Phòng', value: (t) => t.currentTenancy?.room?.code || '' }, { label: 'Ảnh CCCD', value: (t) => (t.identityCard?.complete ? 'Đủ 2 mặt' : t.identityCard?.hasFront || t.identityCard?.hasBack ? 'Thiếu 1 mặt' : 'Chưa có') }, { label: 'Tình trạng', key: 'residenceStatus' }, { label: 'Còn nợ', key: 'outstandingAmount' }],
    },
    empty: { title: 'Chưa có khách thuê', text: 'Hồ sơ khách được tạo khi khách đăng ký hoặc khi lập hợp đồng.' },
  });

  ctx.onCleanup(bindActions(ctx.outlet, {
    add: async () => {
      const created = await tenantFormModal();
      if (created) {
        toast(`Đã thêm ${created.fullName}`);
        dataChanged();
        list.reload();
      }
    },
  }));
}
