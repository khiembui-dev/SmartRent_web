// Bản xem trước hóa đơn trước khi xuất (trang Tính tiền phòng).
// Số liệu do máy chủ tính bằng đúng bộ tính lúc phát hành (kể cả số điện nước đang gõ chưa lưu), nên số xem trước khớp hóa đơn thật.
// Một hộp thoại, hai chế độ: xem một phòng (bản hóa đơn đầy đủ) và xem cả tháng (bảng tổng hợp, bấm vào phòng để xem chi tiết).
import { openModal } from '../../components/modal.js';
import { icon, plate } from '../../components/ui.js';
import { session } from '../../services/session.js';
import { addDays, formatDate, monthLabel } from '../../utils/date.js';
import { formatNumber, formatVnd } from '../../utils/money.js';
import { html, setHtml } from '../../utils/html.js';
import { vndInWords } from '../../utils/vnd-words.js';

const GROUPS = [
  { key: 'rent', label: 'Tiền phòng', icon: 'house-door' },
  { key: 'utility', label: 'Điện nước', icon: 'lightning-charge' },
  { key: 'service', label: 'Phí dịch vụ', icon: 'stars' },
];
const METER_ICON = { electricity: 'lightning-charge', water: 'droplet' };

const sumOf = (p, test) => p.lines.filter(test).reduce((s, l) => s + l.amount, 0);
const groupSum = (p, key) => sumOf(p, (l) => l.group === key);
const categorySum = (p, category) => sumOf(p, (l) => l.category === category);
const dayCount = (from, to) => Math.round((Date.parse(to) - Date.parse(from)) / 86400000);
const hasWarnings = (p) => p.warnings.some((w) => w.level === 'warn');

/** Chip tình trạng một hóa đơn: sẵn sàng, cần xem lại (có cảnh báo), chưa xuất được (có lỗi chặn). */
function statusChip(p) {
  if (!p.canIssue) return html`<span class="sr-ivp-chip is-blocked">${icon('x-octagon')} ${p.status === 'issued' ? 'Đã phát hành' : 'Chưa xuất được'}</span>`;
  if (hasWarnings(p)) return html`<span class="sr-ivp-chip is-warn">${icon('exclamation-triangle')} Cần xem lại</span>`;
  return html`<span class="sr-ivp-chip is-ok">${icon('check2-circle')} Sẵn sàng</span>`;
}

function meterCard(kind, m) {
  if (!m) return '';
  const ratio = m.usage != null && m.average > 0 ? m.usage / m.average : null;
  const trend = ratio == null ? null : Math.round((ratio - 1) * 100);
  // Tăng mạnh thì đọc theo số lần cho dễ hiểu (gấp 9 lần) thay vì phần trăm lớn.
  const trendText = ratio == null ? '' : ratio >= 2 ? `gấp ${formatNumber(Math.round(ratio * 10) / 10, 1)} lần` : `${trend > 0 ? '+' : ''}${trend}%`;
  return html`<section class="sr-ivp-meter ${m.anomaly ? 'is-anomaly' : ''}">
    <header><span>${icon(METER_ICON[kind])} Tiền ${m.name}</span><small>${m.unitPrice == null ? '' : `${formatVnd(m.unitPrice)} / ${m.unit}`}</small></header>
    <div class="sr-ivp-reading">
      <div><small>Số cũ</small><strong class="num">${m.start == null ? '—' : formatNumber(m.start, 3)}</strong></div>
      ${icon('arrow-right', 'sr-ivp-arrow')}
      <div><small>Số mới${m.typed ? html` <em>chưa lưu</em>` : ''}</small><strong class="num">${m.end == null ? '—' : formatNumber(m.end, 3)}</strong></div>
      <div class="is-use"><small>Tiêu thụ</small><strong class="num">${m.usage == null ? '—' : `${formatNumber(m.usage, 3)} ${m.unit}`}</strong></div>
    </div>
    <footer>${m.average != null
    ? html`Trung bình 3 kỳ trước <strong class="num">${formatNumber(m.average, 1)} ${m.unit}</strong>${trend != null ? html` <span class="sr-ivp-trend ${trend > 0 ? 'is-up' : trend < 0 ? 'is-down' : ''}">${trendText}</span>` : ''}`
    : 'Chưa có kỳ trước để so sánh'}</footer>
  </section>`;
}

function lineNote(p, l) {
  if (l.group === 'utility') {
    const m = p.meters?.[l.category];
    return m?.start != null && m?.end != null ? `Chỉ số ${formatNumber(m.start, 3)} → ${formatNumber(m.end, 3)}` : '';
  }
  if (l.prorated) return `Tính ${l.numerator}/${l.denominator} ngày của tháng`;
  if (l.oneTime) return 'Thu một lần';
  return '';
}

/** Bản hóa đơn đầy đủ của một phòng. */
function invoiceDocument(p) {
  const issued = p.status === 'issued';
  const lastDay = addDays(p.serviceTo, -1);
  const debt = p.previousDebt?.total || 0;
  return html`<article class="sr-ivp-paper">
    <header class="sr-ivp-head">
      <div class="sr-ivp-brand"><span class="sr-ivp-logo" aria-hidden="true">SR</span>
        <div><strong>${session.organization?.name || 'SmartRent'}</strong><span>${p.property.name}</span>${p.property.address ? html`<small>${p.property.address}</small>` : ''}</div></div>
      <div class="sr-ivp-title"><span class="sr-ivp-kicker">Hóa đơn tiền phòng</span><h3>${monthLabel(p.period.monthStart)}</h3>
        ${issued ? html`<span class="sr-ivp-stamp is-issued">${icon('check2-circle')} Đã phát hành · ${p.invoice.code}</span>`
    : html`<span class="sr-ivp-stamp">${icon('eye')} Bản xem trước · chưa phát hành</span>`}</div>
    </header>
    <dl class="sr-ivp-meta">
      <div><dt>Khách thuê</dt><dd>${p.tenant.fullName}${p.tenant.phone ? html`<small>${p.tenant.phone}</small>` : ''}</dd></div>
      <div><dt>Phòng</dt><dd>${plate(p.room, { linkTo: false })} ${p.room.name || ''}<small>Hợp đồng ${p.contract.code}</small></dd></div>
      <div><dt>Kỳ tính tiền</dt><dd class="num">${formatDate(p.serviceFrom)} – ${formatDate(lastDay)}<small>${dayCount(p.serviceFrom, p.serviceTo)} ngày</small></dd></div>
      <div><dt>Hạn thanh toán</dt><dd class="num">${p.dueOn ? formatDate(p.dueOn) : '—'}<small>${p.issueOn ? `Lập ${formatDate(p.issueOn)}${issued ? '' : ' nếu xuất hôm nay'}` : ''}${p.dueAfterDays ? `, sau ${p.dueAfterDays} ngày` : ''}</small></dd></div>
    </dl>
    ${p.meters?.electricity || p.meters?.water ? html`<div class="sr-ivp-meters">${meterCard('electricity', p.meters.electricity)}${meterCard('water', p.meters.water)}</div>` : ''}
    ${p.lines.length ? html`<div class="sr-ivp-table"><table class="sr-ivp-lines">
      <thead><tr><th>Khoản thu</th><th class="text-end">Số lượng</th><th class="text-end">Đơn giá</th><th class="text-end">Thành tiền</th></tr></thead>
      ${GROUPS.filter((g) => p.lines.some((l) => l.group === g.key)).map((g) => html`<tbody>
        <tr class="sr-ivp-group"><th colspan="4">${icon(g.icon)} ${g.label}</th></tr>
        ${p.lines.filter((l) => l.group === g.key).map((l) => {
    const noteText = lineNote(p, l);
    return html`<tr><td data-label="Khoản thu"><span class="sr-ivp-desc">${l.description}</span>${noteText ? html`<small>${noteText}</small>` : ''}</td>
          <td class="text-end num" data-label="Số lượng">${formatNumber(l.quantity, 3)} ${l.unit || ''}</td>
          <td class="text-end num" data-label="Đơn giá">${formatVnd(l.unitPrice)}</td>
          <td class="text-end num" data-label="Thành tiền"><strong>${formatVnd(l.amount)}</strong></td></tr>`;
  })}</tbody>`)}
    </table></div>` : html`<div class="sr-ivp-empty">${icon('receipt')} Chưa tính được khoản thu nào. Xem mục kiểm tra bên cạnh.</div>`}
    <div class="sr-ivp-foot">
      <div class="sr-ivp-words"><span>Bằng chữ</span><em>${vndInWords(p.total)}</em></div>
      <dl class="sr-ivp-totals">
        ${GROUPS.map((g) => html`<div><dt>${g.label}</dt><dd class="num">${formatVnd(groupSum(p, g.key))}</dd></div>`)}
        <div class="is-grand"><dt>Tổng hóa đơn tháng này</dt><dd class="num">${formatVnd(p.total)}</dd></div>
        ${debt ? html`<div class="is-debt"><dt>Nợ các hóa đơn trước</dt><dd class="num">${formatVnd(debt)}</dd></div>
          <div class="is-due"><dt>Khách cần thanh toán (gồm nợ cũ)</dt><dd class="num">${formatVnd(p.total + debt)}</dd></div>` : ''}
      </dl>
    </div>
  </article>`;
}

function checksPanel(p) {
  const debt = p.previousDebt;
  const items = [
    ...p.blockers.map((b) => ({ tone: 'danger', icon: 'x-octagon', text: b.message })),
    ...p.warnings.filter((w) => w.level === 'warn').map((w) => ({ tone: 'warn', icon: 'exclamation-triangle', text: w.message })),
    ...p.warnings.filter((w) => w.level !== 'warn').map((w) => ({ tone: 'info', icon: 'info-circle', text: w.message })),
  ];
  return html`<aside class="sr-ivp-side">
    <section class="sr-ivp-check ${p.canIssue ? (hasWarnings(p) ? 'is-warn' : 'is-ok') : 'is-blocked'}">
      <h4>${p.canIssue ? (hasWarnings(p) ? html`${icon('exclamation-triangle')} Xuất được, nên xem lại` : html`${icon('check2-circle')} Sẵn sàng xuất`) : html`${icon('x-octagon')} Chưa xuất được`}</h4>
      ${items.length ? html`<ul>${items.map((x) => html`<li class="is-${x.tone}">${icon(x.icon)}<span>${x.text}</span></li>`)}</ul>`
    : html`<p>Số điện nước hợp lệ, giá lấy theo hợp đồng đã ký. Mọi kiểm tra đều ổn.</p>`}
    </section>
    ${debt?.invoices?.length ? html`<section class="sr-ivp-debt"><h4>${icon('clock-history')} Nợ hóa đơn trước</h4>
      <ul>${debt.invoices.map((d) => html`<li><span><strong>${d.code}</strong><small>${d.monthStart ? monthLabel(d.monthStart) : ''}${d.dueOn ? `, hạn ${formatDate(d.dueOn)}` : ''}</small></span>
        <span class="num ${d.isOverdue ? 'text-danger' : ''}">${formatVnd(d.outstanding)}${d.isOverdue ? html`<small>Quá hạn</small>` : ''}</span></li>`)}</ul>
      <p>Không cộng vào hóa đơn này. Nên nhắc khách thanh toán cùng lúc.</p></section>` : ''}
    ${p.depositHeld != null ? html`<section class="sr-ivp-deposit"><span>${icon('safe')} Tiền cọc đang giữ</span><strong class="num">${formatVnd(p.depositHeld)}</strong></section>` : ''}
  </aside>`;
}

function detailView(p) {
  return html`<div class="sr-ivp-detail">${invoiceDocument(p)}${checksPanel(p)}</div>`;
}

function listView(previews) {
  const ready = previews.filter((p) => p.canIssue);
  const total = ready.reduce((s, p) => s + p.total, 0);
  const sum = (fn) => ready.reduce((s, p) => s + fn(p), 0);
  const warned = ready.filter(hasWarnings).length;
  const order = [...previews.keys()].sort((a, b) => Number(previews[b].canIssue) - Number(previews[a].canIssue));
  return html`<div class="sr-ivp-batch">
    <div class="sr-ivp-kpis">
      <div class="is-main"><span>Tổng tiền sẽ xuất</span><strong class="num">${formatVnd(total)}</strong><small>${ready.length}/${previews.length} hóa đơn sẵn sàng</small></div>
      <div><span>Tiền phòng</span><strong class="num">${formatVnd(sum((p) => groupSum(p, 'rent')))}</strong></div>
      <div><span>Điện nước</span><strong class="num">${formatVnd(sum((p) => groupSum(p, 'utility')))}</strong></div>
      <div><span>Phí dịch vụ</span><strong class="num">${formatVnd(sum((p) => groupSum(p, 'service')))}</strong></div>
    </div>
    ${warned ? html`<p class="sr-ivp-batch-note is-warn">${icon('exclamation-triangle')} ${warned} hóa đơn có lượng điện nước bất thường hoặc cần lưu ý. Bấm Xem để kiểm tra trước khi xuất.</p>` : ''}
    ${previews.length - ready.length ? html`<p class="sr-ivp-batch-note">${icon('info-circle')} ${previews.length - ready.length} phòng chưa xuất được sẽ được bỏ qua.</p>` : ''}
    <div class="sr-ivp-table"><table class="sr-ivp-list">
      <thead><tr><th>Phòng</th><th class="text-end">Tiền phòng</th><th class="text-end">Điện</th><th class="text-end">Nước</th><th class="text-end">Phí dịch vụ</th><th class="text-end">Tổng</th><th>Kiểm tra</th><th></th></tr></thead>
      <tbody>${order.map((i) => {
    const p = previews[i];
    const use = (kind) => p.meters?.[kind]?.usage;
    return html`<tr class="${p.canIssue ? '' : 'is-blocked'}">
        <td data-label="Phòng"><span class="sr-ivp-room">${p.room ? plate(p.room, { linkTo: false }) : ''}<span><strong>${p.tenant?.fullName || 'Không rõ'}</strong>${!p.canIssue && p.blockers[0] ? html`<small class="text-danger">${p.blockers[0].message}</small>` : ''}</span></span></td>
        <td class="text-end num" data-label="Tiền phòng">${formatVnd(groupSum(p, 'rent'))}</td>
        <td class="text-end num" data-label="Điện">${formatVnd(categorySum(p, 'electricity'))}${use('electricity') != null ? html`<small>${formatNumber(use('electricity'), 3)} kWh</small>` : ''}</td>
        <td class="text-end num" data-label="Nước">${formatVnd(categorySum(p, 'water'))}${use('water') != null ? html`<small>${formatNumber(use('water'), 3)} m³</small>` : ''}</td>
        <td class="text-end num" data-label="Phí dịch vụ">${formatVnd(groupSum(p, 'service'))}</td>
        <td class="text-end num" data-label="Tổng"><strong>${formatVnd(p.total)}</strong></td>
        <td data-label="Kiểm tra">${statusChip(p)}</td>
        <td class="text-end"><button type="button" class="btn btn-sm btn-outline-primary" data-ivp-open="${i}">${icon('file-earmark-text')} Xem</button></td></tr>`;
  })}</tbody>
      <tfoot><tr><th>Tổng ${ready.length} hóa đơn sẵn sàng</th><td class="text-end num">${formatVnd(sum((p) => groupSum(p, 'rent')))}</td>
        <td class="text-end num">${formatVnd(sum((p) => categorySum(p, 'electricity')))}</td><td class="text-end num">${formatVnd(sum((p) => categorySum(p, 'water')))}</td>
        <td class="text-end num">${formatVnd(sum((p) => groupSum(p, 'service')))}</td><td class="text-end num"><strong>${formatVnd(total)}</strong></td><td colspan="2"></td></tr></tfoot>
    </table></div>
  </div>`;
}

/**
 * Mở bản xem trước.
 * - previews: kết quả API invoice-previews (mỗi phần tử là một phòng).
 * - canIssue: người dùng có quyền xuất và tháng chưa khóa.
 * - onIssue(previews): xuất các hóa đơn đã chọn, trả true khi xong để đóng hộp thoại.
 */
export function openInvoicePreview({ previews, monthStart, canIssue = false, onIssue }) {
  const batch = previews.length > 1;
  let view = batch ? null : 0;
  let busy = false;
  const { el, close } = openModal({
    title: '', size: 'xl',
    body: html`<div class="sr-ivp" data-ivp></div>`,
    footer: html`<div class="sr-ivp-footer" data-ivp-footer></div>`,
  });
  el.classList.add('sr-ivp-modal');
  const titleEl = el.querySelector('.modal-title');

  const render = () => {
    const p = view == null ? null : previews[view];
    titleEl.textContent = p ? `Xem trước hóa đơn phòng ${p.room?.code || ''}` : `Xem trước hóa đơn ${monthLabel(monthStart).toLowerCase()}`;
    setHtml(el.querySelector('[data-ivp]'), p ? detailView(p) : listView(previews));
    const ready = previews.filter((x) => x.canIssue);
    const total = ready.reduce((s, x) => s + x.total, 0);
    setHtml(el.querySelector('[data-ivp-footer]'), p
      ? html`${batch ? html`<button type="button" class="btn btn-outline-secondary me-auto" data-ivp-back>${icon('arrow-left')} Danh sách</button>` : html`<span class="sr-ivp-footnote me-auto">${p.canIssue ? 'Sau khi xuất, hóa đơn gửi vào tài khoản khách và không sửa trực tiếp được.' : ''}</span>`}
        <button type="button" class="btn btn-outline-secondary" data-bs-dismiss="modal">Đóng</button>
        ${canIssue && p.status !== 'issued' ? html`<button type="button" class="btn btn-primary" data-ivp-issue="one" ${p.canIssue ? '' : 'disabled'}>${icon('send-check')} Xuất hóa đơn ${formatVnd(p.total)}</button>` : ''}`
      : html`<span class="sr-ivp-footnote me-auto">Hóa đơn gửi vào tài khoản khách ngay khi xuất.</span>
        <button type="button" class="btn btn-outline-secondary" data-bs-dismiss="modal">Đóng</button>
        ${canIssue ? html`<button type="button" class="btn btn-primary" data-ivp-issue="all" ${ready.length ? '' : 'disabled'}>${icon('send-check')} Xuất ${ready.length} hóa đơn · ${formatVnd(total)}</button>` : ''}`);
    el.querySelector('.modal-body').scrollTop = 0;
  };

  el.addEventListener('click', async (event) => {
    const open = event.target.closest('[data-ivp-open]');
    if (open) { view = Number(open.dataset.ivpOpen); render(); return; }
    if (event.target.closest('[data-ivp-back]')) { view = null; render(); return; }
    const issue = event.target.closest('[data-ivp-issue]');
    if (!issue || busy) return;
    const chosen = issue.dataset.ivpIssue === 'one' ? [previews[view]] : previews.filter((x) => x.canIssue);
    busy = true;
    const label = issue.innerHTML;
    issue.disabled = true;
    setHtml(issue, html`<span class="spinner-border spinner-border-sm" aria-hidden="true"></span> Đang xuất hóa đơn…`);
    try {
      if (await onIssue(chosen)) close();
    } finally {
      busy = false;
      if (issue.isConnected) { issue.disabled = false; issue.innerHTML = label; }
    }
  });
  render();
}
