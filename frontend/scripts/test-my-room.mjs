import assert from 'node:assert/strict';
import { buildSeed } from '../src/mocks/seed.js';
import { tenancyContext } from '../src/mocks/engine.js';
import { isCurrentStay, rentedRoom } from '../src/mocks/handlers/rented-room.js';
import { meterHistory } from '../src/pages/customer/my-room/readings.js';

const db = buildSeed();
const tenancy = db.tenancies.find(t => t.status === 'active' && tenancyContext(db, t).room.code === 'A101');
assert.ok(isCurrentStay({ tenancy }, '2026-10-21'));
assert.ok(!isCurrentStay({ tenancy }, '2026-08-31'));
assert.ok(!isCurrentStay({ tenancy: { ...tenancy, status: 'ended' } }, '2026-10-21'));

const resident = { joinedOn: '2026-10-01' };
assert.ok(!isCurrentStay({ tenancy, resident }, '2026-09-30'));
const representativeHistory = rentedRoom({ db }, { tenancy }).monthlyReadings;
const september = representativeHistory.find(r => r.month === '2026-09-01');
assert.deepEqual(september.electricity, [{ start: 100, end: 200 }]);
assert.deepEqual(september.water, [{ start: 10, end: 13 }]);
assert.ok(rentedRoom({ db }, { tenancy, resident }).monthlyReadings.every(r => r.month >= resident.joinedOn));

const month = (date, electricity, water) => ({ month: date, electricity, water });
const segment = (start, end) => ({ start, end });
const history = [
  month('2027-01-01', [segment(110, 115), segment(0, 8.125)], [segment(4, 4)]),
  month('2026-12-01', [segment(100, 110)], [segment(2, 4)]),
  month('2026-10-01', [segment(80, 99)], []),
];
const table = meterHistory(history).toString();
assert.match(table, /Tăng 3,125/);
assert.match(table, /Giảm 2/);
assert.match(table, /<strong>13,125<\/strong>/);
assert.match(table, /<strong>0<\/strong>/);
assert.match(table, /Lần ghi/);
assert.match(table, /<td>8,125<\/td>/);
const december = meterHistory(history.slice(1)).toString();
assert.match(december, /Chưa đủ số liệu so sánh/);
assert.doesNotMatch(december, /Giảm 9/); // October and December are not consecutive billing months.
assert.match(meterHistory(history.slice(-1)).toString(), /<strong>—<\/strong>/);
assert.match(meterHistory([], { readings: [{ meterKind: 'water', readingValue: 0 }] }).toString(), /0 m³/);
assert.match(meterHistory([]).toString(), /Chưa có số liệu/);
console.log('Đạt kiểm tra phòng đang thuê, dữ liệu theo người ở và mức tiêu thụ từng tháng.');
