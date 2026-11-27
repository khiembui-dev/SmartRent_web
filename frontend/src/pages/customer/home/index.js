// Trang ngoài: cảnh 3D nền và 5 chương nội dung hiện lần lượt theo thanh cuộn (xem createChapters).
// Giới thiệu phòng đang trống, bảng giá thật và mời khách vào trang Thuê phòng.
import { asset, icon, link } from '../../../components/ui.js';
import { publicApi } from '../../../services/api.js';
import { favoriteButton } from '../../../services/favorites.js';
import { session } from '../../../services/session.js';
import { formatArea, formatNumber, formatVnd } from '../../../utils/format.js';
import { html, setHtml } from '../../../utils/html.js';
import { priceRange } from '../common.js';
import template from './home.html?raw';
import './home.scss';

// Tên và biểu tượng các khoản phí trong feeSummary của API công khai; khoản lạ vẫn hiện bằng mã.
const FEES = {
  RENT: { label: 'Tiền phòng', icon: 'house-door' },
  ELECTRICITY: { label: 'Điện', icon: 'lightning-charge', note: 'theo công tơ riêng' },
  WATER: { label: 'Nước', icon: 'droplet', note: 'theo đồng hồ riêng' },
  SERVICE: { label: 'Dịch vụ', icon: 'stars' },
  INTERNET: { label: 'Internet', icon: 'wifi' },
  GARBAGE: { label: 'Rác', icon: 'trash3' },
  PARKING: { label: 'Gửi xe', icon: 'bicycle' },
};
const FEE_ORDER = Object.keys(FEES);

function roomCard(room) {
  const place = [room.locality, room.province].filter(Boolean).join(', ');
  return html`<article class="home-room">
    <a class="home-room-link" href="${link(`/rooms/${room.slug}`)}">
      <div class="home-room-media">
        ${room.coverImageUrl
          ? html`<img src="${asset(room.coverImageUrl)}" alt="" loading="lazy" decoding="async">`
          : html`<div class="home-room-noimg">${icon('image')}<span>Chưa có ảnh phòng</span></div>`}
        <span class="sr-plate home-room-code">${room.roomCode}</span>
        ${room.hasVideo ? html`<span class="home-room-tag">${icon('camera-video')}Có video</span>` : ''}
      </div>
      <div class="home-room-body">
        <h3>${room.title}</h3>
        <ul class="home-room-facts">
          <li>${icon('aspect-ratio')}${formatArea(room.areaM2)}</li>
          <li>${icon('people')}${room.capacity} người</li>
          ${room.roomType?.name ? html`<li>${icon('door-open')}${room.roomType.name}</li>` : ''}
        </ul>
        ${place ? html`<p class="home-room-place">${icon('geo-alt')}${place}</p>` : ''}
        <div class="home-room-foot">
          <p class="home-room-price"><strong>${room.rent == null ? 'Liên hệ' : formatVnd(room.rent)}</strong>${room.rent == null ? '' : ' / tháng'}</p>
          ${room.requiredDeposit > 0 ? html`<p class="home-room-deposit">Cọc ${formatVnd(room.requiredDeposit)}</p>` : ''}
        </div>
      </div>
    </a>
    ${favoriteButton({ id: room.id, title: room.title, slug: room.slug })}
  </article>`;
}

function rateRow({ iconName, label, amount, unit, note }) {
  return html`<div class="home-rate">
    <dt>${icon(iconName)}<span>${label}${note ? html`<small>${note}</small>` : ''}</span></dt>
    <dd><strong>${amount}</strong>${unit ? html`<span> / ${unit}</span>` : ''}</dd>
  </div>`;
}

function renderPricing(root, filters) {
  const fees = [...(filters.feeSummary || [])].sort((a, b) => {
    const ia = FEE_ORDER.indexOf(a.code);
    const ib = FEE_ORDER.indexOf(b.code);
    return (ia < 0 ? 99 : ia) - (ib < 0 ? 99 : ib);
  });
  const rows = fees.map((fee) => {
    const meta = FEES[fee.code] || { label: fee.code, icon: 'receipt' };
    return rateRow({ iconName: meta.icon, label: meta.label, note: meta.note, amount: priceRange(fee), unit: fee.unitLabel });
  });
  if (filters.depositRange?.min != null) {
    rows.push(rateRow({ iconName: 'shield-check', label: 'Tiền cọc', note: 'ghi trên hợp đồng', amount: priceRange(filters.depositRange) }));
  }
  setHtml(root, rows.length ? html`${rows}` : html`<div class="home-rates-loading">Chưa có bảng giá công khai.</div>`);
}

/** Giá gọn cho ô số liệu: 2.200.000 -> "2,2 triệu". */
function compactVnd(value) {
  if (value == null) return '—';
  if (value >= 1e6) return `${formatNumber(Math.round(value / 1e5) / 10, 1)} triệu`;
  return formatVnd(value);
}

/** Gán thứ tự hiện lần lượt cho các mục trong danh sách [data-stagger]. */
function stagger(root) {
  root.querySelectorAll('[data-stagger], .home-hero-stats').forEach((list) => {
    [...list.children].forEach((item, index) => item.style.setProperty('--i', String(Math.min(index, 8))));
  });
}

/**
 * Chương nội dung theo thanh cuộn:
 * - Ghim sân khấu giữa phần màn hình dưới thanh đầu trang khi nó vừa khung (desktop); cao hơn khung thì cuộn bình thường.
 * - Vào chương thì hiện dần, cuối chương mờ đi để lộ tòa nhà 3D một nhịp trước khi chương sau hiện.
 * - Mục lục chương bên phải, vạch tiến độ. Không đổi chiều cao section nên cú máy 3D (tour/path.js) giữ đúng nhịp.
 */
function createChapters({ root, reduceMotion, getScene }) {
  const body = document.body;
  const sections = [...root.querySelectorAll('.home-section')];
  const links = [...root.querySelectorAll('[data-chapter]')];
  const progress = root.querySelector('[data-progress]');
  const header = document.querySelector('.sr-site-head');
  const desktop = window.matchMedia('(min-width: 992px)');
  let frame = 0;

  const update = () => {
    frame = 0;
    const vh = window.innerHeight;
    const pinned = desktop.matches;
    let active = sections[0];
    sections.forEach((section, index) => {
      const r = section.getBoundingClientRect();
      // Desktop: vào khi đầu chương qua 60% màn hình, rời khi cuối chương lên trên 84%: giữa hai chương chỉ còn tòa nhà.
      // Màn hình nhỏ không ghim nên giữ nội dung lâu hơn để đọc.
      const enter = index === 0 ? r.bottom > 0 : r.top < vh * (pinned ? 0.6 : 0.88);
      // Chương cuối không có chương sau nên giữ nguyên tới chân trang.
      const leave = index < sections.length - 1 && r.bottom < vh * (pinned ? 0.84 : 0.12);
      section.classList.toggle('is-in', enter && !leave);
      section.classList.toggle('is-past', leave);
      if (r.top <= vh * 0.5) active = section;
    });
    links.forEach((link) => {
      const on = link.dataset.chapter === active.id;
      link.classList.toggle('is-active', on);
      if (on) link.setAttribute('aria-current', 'step');
      else link.removeAttribute('aria-current');
    });
    const max = document.documentElement.scrollHeight - vh;
    progress?.style.setProperty('--progress', max > 0 ? Math.min(1, Math.max(0, window.scrollY / max)).toFixed(4) : '0');
    body.classList.toggle('is-scrolled', window.scrollY > 40);
  };
  const schedule = () => { if (!frame) frame = requestAnimationFrame(update); };

  const layout = () => {
    const headerHeight = header?.offsetHeight || 0;
    const room = window.innerHeight - headerHeight;
    body.style.setProperty('--home-header', `${headerHeight}px`);
    sections.forEach((section) => {
      const stage = section.querySelector('[data-stage]');
      if (!stage) return;
      const height = stage.offsetHeight;
      const pin = desktop.matches && height <= room - 32;
      stage.classList.toggle('is-pinned', pin);
      if (!pin) return;
      // Chương mở đầu ghim gần đầu trang; các chương sau ghim giữa phần màn hình dưới thanh đầu trang.
      const free = room - height;
      const top = headerHeight + (section.id === 'hero' ? Math.max(16, Math.min(56, free / 2)) : Math.max(16, free / 2));
      stage.style.setProperty('--stick-top', `${Math.round(top)}px`);
    });
    schedule();
  };

  // Mục lục chương: cuộn mượt bằng Lenis của cảnh 3D nếu đã có.
  const onClick = (event) => {
    const link = event.target instanceof Element ? event.target.closest('[data-chapter]') : null;
    if (!link) return;
    const target = root.querySelector(link.getAttribute('href'));
    if (!target) return;
    event.preventDefault();
    const scene = getScene();
    if (target.id === 'hero') window.scrollTo({ top: 0, behavior: reduceMotion ? 'auto' : 'smooth' });
    else if (scene) scene.scrollTo(target);
    else target.scrollIntoView({ behavior: reduceMotion ? 'auto' : 'smooth', block: 'start' });
  };

  if (!reduceMotion) body.classList.add('has-reveal');
  stagger(root);
  const resizeObserver = new ResizeObserver(layout);
  sections.forEach((section) => { const stage = section.querySelector('[data-stage]'); if (stage) resizeObserver.observe(stage); });
  window.addEventListener('scroll', schedule, { passive: true });
  window.addEventListener('resize', layout);
  desktop.addEventListener('change', layout);
  root.addEventListener('click', onClick);
  layout();

  return {
    refresh() { stagger(root); layout(); },
    destroy() {
      cancelAnimationFrame(frame);
      resizeObserver.disconnect();
      window.removeEventListener('scroll', schedule);
      window.removeEventListener('resize', layout);
      desktop.removeEventListener('change', layout);
      root.removeEventListener('click', onClick);
      body.classList.remove('has-reveal', 'is-scrolled');
      body.style.removeProperty('--home-header');
    },
  };
}

export default async function HomePage(ctx) {
  ctx.setTitle('Tìm phòng trọ, căn hộ dịch vụ');
  document.body.classList.add('sr-page-home');
  ctx.outlet.innerHTML = template;
  const $ = (selector) => ctx.outlet.querySelector(selector);
  const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  let scene = null;
  let destroyed = false;
  const chapters = createChapters({ root: ctx.outlet, reduceMotion, getScene: () => scene });
  // Đăng ký dọn dẹp trước mọi lệnh chờ: rời trang khi đang tải vẫn gỡ class phạm vi CSS khỏi body.
  ctx.onCleanup(() => {
    destroyed = true;
    chapters.destroy();
    document.body.classList.remove('sr-page-home');
    scene?.destroy();
  });

  ctx.outlet.querySelectorAll('[data-home-link]').forEach((a) => { a.href = link(a.getAttribute('href')); });

  // Lời mời đổi theo người đang xem: khách lạ, khách thuê hay chủ trọ.
  const user = session.user;
  if (session.isAdmin) {
    setHtml($('#heroAside'), html`Bạn đang đăng nhập bằng tài khoản quản trị. <a href="${link('/admin')}">Mở trang quản trị</a>`);
  } else if (session.isCustomer) {
    setHtml($('#heroAside'), html`Chào ${user?.displayName || 'bạn'}. Xem <a href="${link('/my-room')}">phòng đang thuê</a> hoặc <a href="${link('/invoices')}">hóa đơn</a> của bạn.`);
  } else {
    setHtml($('#heroAside'), html`Đã thuê phòng ở SmartRent? <a href="${link('/login')}">Đăng nhập</a> để xem hóa đơn và hợp đồng.`);
  }
  setHtml($('#portalAside'), session.isCustomer
    ? html`<a class="home-btn is-light" href="${link('/my-room')}">Xem phòng của tôi</a>`
    : html`Tài khoản được cấp khi bạn nhận phòng. ${session.isAuthenticated ? '' : html`<a href="${link('/login')}">Đăng nhập</a> nếu bạn đã là cư dân.`}`);
  setHtml($('#homeCta'), session.isAuthenticated
    ? html`<div><h3>Tìm được phòng ưng ý?</h3><p>Chọn phòng đang trống và đặt lịch xem trực tiếp ở trang từng phòng.</p></div>
      <div class="home-cta-actions"><a class="home-btn is-light" href="${link('/rooms')}">Xem phòng đang trống</a></div>`
    : html`<div><h3>Muốn xem phòng trực tiếp?</h3><p>Tạo tài khoản miễn phí rồi đặt lịch ngay ở trang từng phòng.</p></div>
      <div class="home-cta-actions"><a class="home-btn is-light" href="${link('/register')}">Tạo tài khoản</a><a class="home-btn is-ghost" href="${link('/rooms')}">Xem phòng đang trống</a></div>`);

  // Dải phòng trượt ngang: nút trước/sau chỉ hiện khi có phòng bị che.
  const rail = $('#roomRail');
  const railNav = $('#roomRailNav');
  const updateRailNav = () => {
    const overflow = rail.scrollWidth - rail.clientWidth > 4;
    railNav.hidden = !overflow;
    if (!overflow) return;
    railNav.querySelector('[data-rail="-1"]').disabled = rail.scrollLeft < 4;
    railNav.querySelector('[data-rail="1"]').disabled = rail.scrollLeft > rail.scrollWidth - rail.clientWidth - 4;
  };
  // Trượt tới mép thẻ kế tiếp. Tự chạy bằng requestAnimationFrame: ở trang này scrollBy({behavior:'smooth'})
  // của trình duyệt bị bỏ qua (Lenis và vòng vẽ 3D chiếm mỗi khung hình), còn đặt scrollLeft thì luôn chạy.
  let railFrame = 0;
  const glideRail = (direction) => {
    const origin = rail.getBoundingClientRect().left - rail.scrollLeft;
    const edges = [...rail.querySelectorAll('.home-room')].map((card) => Math.round(card.getBoundingClientRect().left - origin));
    const max = rail.scrollWidth - rail.clientWidth;
    const current = rail.scrollLeft;
    const next = direction > 0 ? edges.find((x) => x > current + 4) : [...edges].reverse().find((x) => x < current - 4);
    const target = Math.max(0, Math.min(max, next ?? (direction > 0 ? max : 0)));
    cancelAnimationFrame(railFrame);
    if (reduceMotion) {
      rail.scrollLeft = target;
      return;
    }
    rail.style.scrollSnapType = 'none'; // tránh bám mép giữa chừng
    const start = performance.now();
    const step = (now) => {
      const t = Math.min(1, (now - start) / 380);
      rail.scrollLeft = current + (target - current) * (1 - (1 - t) ** 3);
      if (t < 1) railFrame = requestAnimationFrame(step);
      else {
        rail.style.scrollSnapType = '';
        updateRailNav();
      }
    };
    railFrame = requestAnimationFrame(step);
  };
  railNav.addEventListener('click', (event) => {
    const button = event.target instanceof Element ? event.target.closest('[data-rail]') : null;
    if (button) glideRail(Number(button.dataset.rail));
  });
  ctx.onCleanup(() => cancelAnimationFrame(railFrame));
  rail.addEventListener('scroll', updateRailNav, { passive: true });
  const resizeObserver = new ResizeObserver(updateRailNav);
  resizeObserver.observe(rail);
  ctx.onCleanup(() => resizeObserver.disconnect());

  const note = $('#roomResultNote');
  try {
    const [filters, rooms] = await Promise.all([publicApi.filters(), publicApi.rooms({ pageSize: 12, sort: 'price' }, { signal: ctx.signal })]);
    if (destroyed) return;

    const rent = filters.feeSummary?.find((f) => f.code === 'RENT');
    // Số liệu thật ở phần mở đầu: số phòng trống, số khu nhà, giá thấp nhất.
    $('[data-stat="rooms"]').textContent = formatNumber(filters.totalListings || 0);
    $('[data-stat="properties"]').textContent = formatNumber(filters.propertyCount || 0);
    $('[data-stat="price"]').textContent = compactVnd(rent?.min);
    const live = filters.totalListings
      ? `${filters.totalListings} phòng đang trống ở ${filters.propertyCount} khu nhà${rent?.min ? `, giá từ ${formatVnd(rent.min)}/tháng` : ''}`
      : 'Hiện đã kín phòng. Phòng mới sẽ hiện ở đây khi có.';
    $('#heroLiveText').textContent = live;
    $('#heroLive').hidden = false;
    $('#heroLive').classList.toggle('is-full', !filters.totalListings);

    renderPricing($('#pricingGrid'), filters);
    $('#ratesScope').textContent = filters.propertyCount > 1 ? `Khoảng giá của ${filters.propertyCount} khu nhà` : 'Cập nhật từ hệ thống';

    if (rooms.items.length) {
      setHtml(rail, html`${rooms.items.map((r) => roomCard(r))}`);
      note.textContent = rooms.totalItems > rooms.items.length
        ? `Đang hiện ${rooms.items.length} trong ${rooms.totalItems} phòng, xếp theo giá thuê từ thấp đến cao.`
        : `${rooms.totalItems} phòng, xếp theo giá thuê từ thấp đến cao.`;
    } else {
      setHtml(rail, html`<div class="home-rail-empty">${icon('door-closed')}<span>Hiện chưa có phòng trống. Phòng mới sẽ hiện ở đây khi chủ nhà đăng tin.</span></div>`);
      note.textContent = 'Chưa có phòng trống.';
    }
  } catch (error) {
    if (destroyed || error?.isAborted) return;
    setHtml(rail, html`<div class="home-rail-empty">${icon('exclamation-circle')}<span>${error.message || 'Chưa tải được danh sách phòng.'} Tải lại trang để thử lần nữa.</span></div>`);
    note.textContent = 'Chưa tải được danh sách phòng.';
    setHtml($('#pricingGrid'), html`<div class="home-rates-loading">Chưa tải được bảng giá.</div>`);
  }
  if (destroyed) return;
  updateRailNav();
  chapters.refresh();

  // Cảnh 3D nặng nên nạp sau cùng: nội dung đã dùng được trong lúc chờ.
  const { createHomeScene } = await import('./tour/index.js').catch((error) => {
    console.warn('Không tải được cảnh 3D:', error);
    return {};
  });
  if (destroyed || !createHomeScene) return;
  scene = createHomeScene({ canvas: $('#webgl'), reduceMotion });
}
