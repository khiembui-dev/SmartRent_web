// Đọc số tiền thành chữ tiếng Việt cho dòng "Bằng chữ" trên hóa đơn: 3.990.000 -> "Ba triệu chín trăm chín mươi nghìn đồng".
const DIGITS = ['không', 'một', 'hai', 'ba', 'bốn', 'năm', 'sáu', 'bảy', 'tám', 'chín'];
const UNITS = ['', 'nghìn', 'triệu', 'tỷ', 'nghìn tỷ', 'triệu tỷ'];

/** Đọc nhóm 3 chữ số. full: nhóm không đứng đầu nên phải đọc đủ "không trăm", "linh". */
function readGroup(n, full) {
  const hundreds = Math.floor(n / 100);
  const tens = Math.floor((n % 100) / 10);
  const ones = n % 10;
  const words = [];
  if (hundreds || full) words.push(DIGITS[hundreds], 'trăm');
  if (tens > 1) {
    words.push(DIGITS[tens], 'mươi');
    if (ones === 1) words.push('mốt');
    else if (ones === 5) words.push('lăm');
    else if (ones) words.push(DIGITS[ones]);
  } else if (tens === 1) {
    words.push('mười');
    if (ones === 5) words.push('lăm');
    else if (ones) words.push(DIGITS[ones]);
  } else if (ones) {
    if (hundreds || full) words.push('linh');
    words.push(DIGITS[ones]);
  }
  return words.join(' ');
}

export function vndInWords(amount) {
  if (amount == null || Number.isNaN(Number(amount))) return '';
  const value = Math.round(Math.abs(Number(amount)));
  if (value === 0) return 'Không đồng';
  if (value >= 1e18) return '';
  const groups = [];
  for (let rest = value; rest > 0; rest = Math.floor(rest / 1000)) groups.push(rest % 1000);
  const words = [];
  for (let i = groups.length - 1; i >= 0; i -= 1) {
    if (!groups[i]) continue;
    words.push(readGroup(groups[i], i < groups.length - 1));
    if (UNITS[i]) words.push(UNITS[i]);
  }
  const text = `${Number(amount) < 0 ? 'âm ' : ''}${words.join(' ')} đồng`;
  return text.charAt(0).toUpperCase() + text.slice(1);
}
