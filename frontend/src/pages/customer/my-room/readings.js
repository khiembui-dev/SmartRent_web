import { icon } from '../../../components/ui.js';
import { addMonths, formatDate, monthLabel } from '../../../utils/date.js';
import { html, setHtml } from '../../../utils/html.js';
import { formatNumber } from '../../../utils/money.js';

const meters = [
  { kind: 'electricity', label: 'Điện', unit: 'kWh', symbol: 'lightning-charge-fill' },
  { kind: 'water', label: 'Nước', unit: 'm³', symbol: 'droplet-fill' },
];

function consumption(segments) {
  if (!segments?.length || segments.some(s => s.start == null || s.end == null)) return null;
  // A meter replacement starts a new interval in the same month.
  return segments.reduce((sum, s) => sum + Math.round((s.end - s.start) * 1000), 0) / 1000;
}

function difference(used, previous) {
  return used == null || previous == null ? null : Math.round((used - previous) * 1000) / 1000;
}

function describeChange(delta, unit = '') {
  if (delta == null) return '—';
  if (delta === 0) return 'Không đổi';
  return `${delta > 0 ? 'Tăng' : 'Giảm'} ${formatNumber(Math.abs(delta), 3)}${unit ? ' ' + unit : ''}`;
}

function changeLabel(used, previous, unit) {
  const delta = difference(used, previous);
  if (delta == null) return html`<span class="meter-comparison">Chưa đủ số liệu so sánh</span>`;
  const symbol = delta > 0 ? 'arrow-up-right' : delta < 0 ? 'arrow-down-right' : 'dash';
  return html`<span class="meter-comparison">${icon(symbol)}
    <b>${describeChange(delta, unit)}</b> so với tháng trước</span>`;
}

function trend(months, selected, meter) {
  const oldest = months[months.length - 1].month;
  const values = [];
  for (let offset = -5; offset <= 0; offset++) {
    const month = addMonths(selected, offset);
    if (month < oldest) continue;
    const row = months.find(item => item.month === month);
    values.push({ month, used: consumption(row?.[meter.kind]) });
  }
  if (values.length < 2) return '';
  const max = Math.max(0, ...values.map(v => v.used ?? 0));
  return html`<figure class="meter-trend">
    <figcaption class="visually-hidden">Lượng ${meter.label.toLowerCase()} tiêu thụ theo tháng, đơn vị ${meter.unit}</figcaption>
    <ol>${values.map(({ month, used }) => {
      const caption = `${monthLabel(month)} · ${used == null ? 'Chưa có số liệu' : `${formatNumber(used, 3)} ${meter.unit}`}`;
      return html`<li class="${month === selected ? 'is-selected' : ''}" title="${caption}">
        <span class="visually-hidden">${caption}</span>
        <span aria-hidden="true" class="meter-track">${used == null ? html`<span class="meter-gap">–</span>`
          : html`<i style="height:${max ? used / max * 100 : 0}%" class="${used === 0 ? 'is-zero' : ''}"></i>`}</span>
        <span aria-hidden="true" class="meter-month">${Number(month.slice(5, 7))}/${month.slice(2, 4)}</span>
      </li>`;
    })}</ol>
  </figure>`;
}

function meterCard(meter, months, row, previous) {
  const intervals = row[meter.kind] || [];
  const used = consumption(intervals);
  return html`<article class="room-meter is-${meter.kind}">
    <header><span class="meter-icon">${icon(meter.symbol)}</span><h3>${meter.label}</h3></header>
    <div class="meter-main">
      <div><p class="meter-value"><strong>${formatNumber(used, 3)}</strong> <span>${meter.unit}</span></p>
        ${changeLabel(used, consumption(previous?.[meter.kind]), meter.unit)}</div>
      ${trend(months, row.month, meter)}
    </div>
    <table class="meter-readings">
      <caption class="visually-hidden">Chỉ số ${meter.label.toLowerCase()} ${monthLabel(row.month).toLowerCase()} (${meter.unit})</caption>
      <thead><tr>${intervals.length > 1 ? html`<th scope="col">Lần ghi</th>` : ''}<th scope="col">Chỉ số đầu kỳ</th><th scope="col">Chỉ số cuối kỳ</th></tr></thead>
      <tbody>${(intervals.length ? intervals : [{}]).map((s, i) => html`<tr>
        ${intervals.length > 1 ? html`<th scope="row">${i + 1}</th>` : ''}<td>${formatNumber(s.start, 3)}</td><td>${formatNumber(s.end, 3)}</td></tr>`)}</tbody>
    </table>
  </article>`;
}

function cardsForMonth(months, selected) {
  const row = months.find(item => item.month === selected);
  const previous = months.find(item => item.month === addMonths(selected, -1));
  return meters.map(meter => meterCard(meter, months, row, previous));
}

function historyTable(months) {
  if (months.length < 2) return '';
  return html`<details class="meter-archive"><summary>${icon('table')} So sánh các tháng ${icon('chevron-down')}</summary>
    <table><caption>Mức tăng, giảm so với tháng liền trước. Dấu “—” là chưa đủ số liệu.</caption>
      <thead><tr><th scope="col">Tháng</th>${meters.map(m => html`<th scope="col">${m.label} (${m.unit})</th>`)}</tr></thead>
      <tbody>${months.map((row, i) => {
        const prior = months[i + 1];
        const previous = prior?.month === addMonths(row.month, -1) ? prior : null;
        return html`<tr><th scope="row">${row.month.slice(5, 7)}/${row.month.slice(0, 4)}</th>
          ${meters.map(({ kind }) => {
            const used = consumption(row[kind]);
            const delta = difference(used, consumption(previous?.[kind]));
            return html`<td><strong>${formatNumber(used, 3)}</strong> <small>${describeChange(delta)}</small></td>`;
          })}</tr>`;
      })}</tbody>
    </table>
  </details>`;
}

export function meterHistory(months, handover) {
  const baseline = (handover?.readings || []).filter(r => meters.some(m => m.kind === r.meterKind) && r.readingValue != null);
  return html`<section class="room-history" aria-labelledby="usage-heading">
    <header class="room-history-head"><div><h2 id="usage-heading">Điện nước theo tháng</h2>
      ${months.length ? html`<p>Số liệu từ hóa đơn đã phát hành.</p>` : ''}</div>
      ${months.length ? html`<label class="meter-picker">${icon('calendar3')} <span class="visually-hidden">Tháng xem chỉ số</span>
        <select data-meter-month>${months.map(row => html`<option value="${row.month}">${monthLabel(row.month)}</option>`)}</select>${icon('chevron-down')}</label>` : ''}
    </header>
    ${months.length ? html`<div class="room-meters" data-meter-cards aria-live="polite" aria-atomic="true">${cardsForMonth(months, months[0].month)}</div>`
      : html`<div class="meter-empty">${icon('speedometer2')}<div><h3>Chưa có số liệu điện nước</h3><p>Chỉ số từng tháng sẽ xuất hiện khi có hóa đơn đầu tiên.</p></div></div>`}
    ${historyTable(months)}
    ${baseline.length ? html`<details class="meter-baseline"><summary>${icon('speedometer2')} Chỉ số khi nhận phòng${handover.occurredAt ? ` · ${formatDate(handover.occurredAt)}` : ''} ${icon('chevron-down')}</summary>
      <ul>${baseline.map(r => {
        const meter = meters.find(m => m.kind === r.meterKind);
        return html`<li>${meter.label} <strong>${formatNumber(r.readingValue, 3)} ${meter.unit}</strong></li>`;
      })}</ul></details>` : ''}
  </section>`;
}

export function bindMeterHistory(root, months) {
  const select = root.querySelector('[data-meter-month]');
  select?.addEventListener('change', () => setHtml(root.querySelector('[data-meter-cards]'), cardsForMonth(months, select.value)));
}
