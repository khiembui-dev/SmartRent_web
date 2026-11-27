// Trường địa chỉ có ô chọn: Tỉnh/Thành phố -> Phường/Xã, kèm ô nhập số nhà và tên đường.
// Giá trị lưu là tên (text) vào address.province / address.locality / address.line; không đổi cấu trúc database.
// Giá trị cũ không có trong danh mục (ví dụ "TP.HCM", "Bình Định" trước khi sáp nhập) vẫn được giữ và hiện kèm lời nhắc chọn lại.
import { loadProvinces, loadWards } from '../services/vn-address.js';

const legacy = (value) => ({ value, label: `${value} (địa chỉ cũ, nên chọn lại)` });

/** Định nghĩa trường cho form.js. provinces: kết quả loadProvinces(). prefix: tiền tố tên trường (mặc định không có). */
export function addressFields(provinces, address = {}, { prefix = '', col = 'col-md-6' } = {}) {
  const names = provinces.map((p) => p.name);
  const provinceOptions = [
    ...(address.province && !names.includes(address.province) ? [legacy(address.province)] : []),
    ...provinces.map((p) => ({ value: p.name, label: p.name })),
  ];
  return [
    { name: `${prefix}province`, label: 'Tỉnh / Thành phố', type: 'select', col, optional: true, options: provinceOptions, placeholderOption: '— Chọn tỉnh / thành phố —' },
    { name: `${prefix}locality`, label: 'Phường / Xã', type: 'select', col, optional: true, options: address.locality ? [legacy(address.locality)] : [], placeholderOption: '— Chọn phường / xã —',
      help: 'Chọn tỉnh / thành phố trước.' },
    { name: `${prefix}addressLine`, label: 'Số nhà, tên đường', col: 'col-12', optional: true, maxLength: 200, placeholder: 'Ví dụ: 12 Nguyễn Văn Linh, khu phố 3' },
  ];
}

/**
 * Nối hành vi cho form đã vẽ: đổi tỉnh thì nạp lại danh sách phường/xã. Gọi trong afterRender của formModal.
 * Trả hàm dọn dẹp.
 */
export function wireAddress(form, address = {}, { prefix = '' } = {}) {
  const province = form.querySelector(`[data-field="${prefix}province"]`);
  const locality = form.querySelector(`[data-field="${prefix}locality"]`);
  const help = form.querySelector(`[data-wrap="${prefix}locality"] .form-text`);
  if (!province || !locality) return () => {};
  let token = 0;

  const fill = async (provinceName, selected) => {
    const mine = ++token;
    locality.disabled = true;
    if (help) help.textContent = provinceName ? 'Đang tải danh sách phường / xã…' : 'Chọn tỉnh / thành phố trước.';
    let wards = [];
    try {
      wards = await loadWards(provinceName);
    } catch {
      if (mine !== token) return;
      if (help) help.textContent = 'Không tải được danh sách phường / xã. Kiểm tra mạng rồi chọn lại tỉnh / thành phố.';
    }
    if (mine !== token) return;
    const options = [...(selected && !wards.includes(selected) ? [selected] : []), ...wards];
    locality.replaceChildren(new Option('— Chọn phường / xã —', ''), ...options.map((name) => new Option(wards.includes(name) ? name : `${name} (địa chỉ cũ, nên chọn lại)`, name)));
    locality.value = selected && options.includes(selected) ? selected : '';
    locality.disabled = !provinceName;
    if (help && provinceName && wards.length) help.textContent = `${wards.length} phường / xã thuộc ${provinceName}.`;
    if (help && provinceName && !wards.length && !help.textContent.startsWith('Không tải')) help.textContent = 'Tỉnh / thành phố này chưa có danh mục phường / xã.';
  };

  const onChange = () => fill(province.value, '');
  province.addEventListener('change', onChange);
  fill(province.value, address.locality || '');
  return () => { token += 1; province.removeEventListener('change', onChange); };
}

export { loadProvinces };
