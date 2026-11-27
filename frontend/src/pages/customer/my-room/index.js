import { icon, loadingBlock } from '../../../components/ui.js';
import { portalApi } from '../../../services/api.js';
import { formatDate, todayIso } from '../../../utils/date.js';
import { html, multiline, setHtml } from '../../../utils/html.js';
import { mapLinks } from '../../../utils/maps.js';
import { formatNumber } from '../../../utils/money.js';
import { noRoomPanel, pageHead } from '../common.js';
import { bindMeterHistory, meterHistory } from './readings.js';
import './my-room.scss';

const title = 'Phòng của tôi';

function roomFact(symbol, label, value) {
  if (value == null || value === '') return '';
  return html`<div><dt>${icon(symbol)} ${label}</dt><dd>${value}</dd></div>`;
}

function roomOverview(stay, room, residents) {
  const location = room.address || {};
  const address = [location.line, location.locality, location.province].filter(Boolean).join(', ');
  const today = todayIso();
  const people = stay.role === 'representative'
    ? residents.filter(r => !r.leftOn && r.joinedOn <= today).map(r => r.fullName).filter(Boolean)
    : [];
  const amenities = (room.amenities || []).map(a => a.name).filter(Boolean);
  return html`<section class="room-overview" aria-labelledby="room-name">
    <header class="room-cover">
      <div class="room-identity">
        <p>${icon('buildings')} ${stay.property.name}</p>
        <h2 id="room-name">${room.name || `Phòng ${stay.room.code}`}</h2>
        ${address ? html`<a href="${mapLinks(location, address).url}" target="_blank" rel="noopener">
          ${icon('geo-alt')} <span>${address}</span> ${icon('arrow-up-right')}</a>` : ''}
      </div>
      <div class="room-code"><span>Mã phòng</span><strong>${stay.room.code}</strong></div>
    </header>
    <dl class="room-facts">
      ${roomFact('door-open', 'Loại phòng', room.roomType)}
      ${roomFact('bounding-box', 'Diện tích', room.areaM2 != null ? `${formatNumber(room.areaM2, 2)} m²` : null)}
      ${roomFact('people', 'Sức chứa', room.capacity != null ? `${room.capacity} người` : null)}
      ${roomFact('calendar3', 'Ngày vào ở', room.moveInOn ? formatDate(room.moveInOn) : null)}
    </dl>
    <details class="room-details">
      <summary>${icon('info-circle')} Chi tiết phòng ${icon('chevron-down')}</summary>
      <div class="room-details-body">
        <dl>
          ${roomFact('person', 'Vai trò của bạn', stay.role === 'representative' ? 'Người thuê chính' : 'Người ở cùng')}
          ${roomFact('layers', 'Tầng', room.floorLabel)}
          ${roomFact('people', 'Người ở cùng', people.join(', '))}
        </dl>
        ${amenities.length ? html`<h3>Tiện ích</h3><ul>${amenities.map(name => html`<li>${name}</li>`)}</ul>` : ''}
        ${room.description ? html`<h3>Mô tả phòng</h3><p>${multiline(room.description)}</p>` : ''}
        ${room.rulesText ? html`<h3>Nội quy</h3><p>${multiline(room.rulesText)}</p>` : ''}
      </div>
    </details>
  </section>`;
}

export default async function MyRoomPage(ctx) {
  ctx.setTitle(title);
  setHtml(ctx.outlet, html`<div class="cu-page my-room">${pageHead({ title })}${loadingBlock(5)}</div>`);
  const root = ctx.outlet.firstElementChild;
  const options = { signal: ctx.signal };
  const stays = await portalApi.tenancies({ currentOnly: true }, options);
  if (ctx.signal.aborted) return;
  if (!stays.length) {
    setHtml(root, html`${pageHead({ title })}${noRoomPanel('Thông tin phòng và chỉ số điện nước')}`);
    return;
  }
  const stay = stays.find(t => t.id === ctx.query.tenancy) || stays[0];
  const detail = await portalApi.myRoom(stay.id, options);
  if (ctx.signal.aborted) return;
  const room = detail.rentedRoom;
  if (!room) throw new Error('Chưa tải được thông tin phòng đang thuê.');
  const picker = stays.length > 1 ? html`<label class="room-picker">Phòng đang xem<select class="form-select" data-stay>
    ${stays.map(t => html`<option value="${t.id}" ${t.id === stay.id ? 'selected' : ''}>${t.room.code} · ${t.property.name}</option>`)}</select></label>` : '';
  const handover = detail.handovers?.find(h => ['checkin', 'transfer_in'].includes(h.kind));
  const months = room.monthlyReadings || [];
  setHtml(root, html`${pageHead({ title, actions: picker })}
    ${roomOverview(stay, room, detail.residents || [])}
    ${meterHistory(months, handover)}`);
  root.querySelector('[data-stay]')?.addEventListener('change', event => ctx.navigate(`/my-room?tenancy=${encodeURIComponent(event.target.value)}`));
  bindMeterHistory(root, months);
}
