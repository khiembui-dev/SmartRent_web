// Danh mục Tỉnh/Thành phố và Phường/Xã (34 tỉnh/thành, không có cấp huyện) đọc từ tệp tĩnh public/data/vn-address/.
// Không gọi dịch vụ ngoài khi chạy. Tệp tạo bằng scripts/build-vn-address.mjs.
const base = `${import.meta.env.BASE_URL || '/'}data/vn-address/`.replace(/\/{2,}/g, '/');
const cache = new Map();

function load(file) {
  if (!cache.has(file)) {
    const request = fetch(base + file).then((response) => {
      if (!response.ok) throw new Error(`Không tải được danh mục địa chỉ (${response.status}).`);
      return response.json();
    });
    // Lỗi thì không giữ trong bộ nhớ đệm để lần sau thử lại.
    request.catch(() => cache.delete(file));
    cache.set(file, request);
  }
  return cache.get(file);
}

/** [{ code, name }] sắp theo tên tiếng Việt. */
export const loadProvinces = () => load('provinces.json');

/** Tên các phường/xã của một tỉnh/thành theo tên đã lưu; mảng rỗng nếu tên không có trong danh mục (dữ liệu cũ). */
export async function loadWards(provinceName) {
  if (!provinceName) return [];
  const province = (await loadProvinces()).find((p) => p.name === provinceName);
  return province ? load(`p${province.code}.json`) : [];
}
