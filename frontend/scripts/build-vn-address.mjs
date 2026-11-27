// Tạo dữ liệu địa chỉ cho ô chọn Tỉnh/Thành phố và Phường/Xã (34 tỉnh/thành theo sắp xếp hành chính hiệu lực từ 01/07/2025, không có cấp huyện).
// Chạy một lần khi cần cập nhật: node scripts/build-vn-address.mjs [tệp.json]
// Nếu Node không kết nối được nguồn, tải bằng curl rồi truyền đường dẫn tệp: curl -o vn.json "https://provinces.open-api.vn/api/v2/?depth=2"
// Nguồn: https://provinces.open-api.vn (bộ dữ liệu mở). Website KHÔNG gọi nguồn này khi chạy: kết quả được đóng gói trong public/data/vn-address/.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const SOURCE = 'https://provinces.open-api.vn/api/v2/?depth=2';
const out = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'public', 'data', 'vn-address');

const local = process.argv[2];
let data;
if (local) data = JSON.parse(fs.readFileSync(local, 'utf8'));
else {
  const response = await fetch(SOURCE);
  if (!response.ok) throw new Error(`Không tải được dữ liệu địa chỉ: HTTP ${response.status}`);
  data = await response.json();
}
if (!Array.isArray(data) || data.length !== 34) throw new Error(`Kỳ vọng 34 tỉnh/thành, nhận ${Array.isArray(data) ? data.length : 'không phải mảng'}.`);

fs.rmSync(out, { recursive: true, force: true });
fs.mkdirSync(out, { recursive: true });
const collator = new Intl.Collator('vi');
const provinces = data.map((p) => ({ code: p.code, name: p.name })).sort((a, b) => collator.compare(a.name, b.name));
fs.writeFileSync(path.join(out, 'provinces.json'), `${JSON.stringify(provinces)}\n`);
let wards = 0;
for (const p of data) {
  const names = [...new Set((p.wards || []).map((w) => w.name))].sort((a, b) => collator.compare(a, b));
  if (!names.length) throw new Error(`Tỉnh/thành ${p.name} không có phường/xã.`);
  wards += names.length;
  fs.writeFileSync(path.join(out, `p${p.code}.json`), `${JSON.stringify(names)}\n`);
}
fs.writeFileSync(path.join(out, 'README.txt'), `Dữ liệu địa chỉ ${provinces.length} tỉnh/thành, ${wards} phường/xã/đặc khu.\nNguồn: ${SOURCE}\nTạo bằng frontend/scripts/build-vn-address.mjs ngày ${new Date().toISOString().slice(0, 10)}.\n`);
console.log(`Đã ghi ${provinces.length} tỉnh/thành và ${wards} phường/xã vào ${out}`);
