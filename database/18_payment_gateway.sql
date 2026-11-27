-- 18: Hai bảng kỹ thuật cho thanh toán tự động Pay2S (không đổi 13 bảng nghiệp vụ, không xóa phiếu thu).
--   gateway_orders  mỗi dòng là một đơn/QR đã tạo ở Pay2S cho một hóa đơn
--   gateway_events  IPN đã xác minh chữ ký; event_key duy nhất chống ghi thu trùng
-- Database mới: tạo thẳng hai bảng. Database đã từng dùng cổng thanh toán cũ (bảng apipay_requests/apipay_events):
-- đổi tên sang hai bảng trên, chuẩn hóa cột, dọn dữ liệu kỹ thuật không gắn với tiền. Phiếu thu đã ghi giữ nguyên trong payments.
-- Chạy bằng postgres; chạy lại an toàn.
BEGIN;
SET LOCAL search_path=smartrent,public;
SET LOCAL lock_timeout='5s';

DO $$
DECLARE
  item text[];
BEGIN
  IF to_regclass('smartrent.gateway_orders') IS NULL AND to_regclass('smartrent.apipay_requests') IS NOT NULL THEN
    ALTER TABLE apipay_requests RENAME TO gateway_orders;
  END IF;
  IF to_regclass('smartrent.gateway_events') IS NULL AND to_regclass('smartrent.apipay_events') IS NOT NULL THEN
    ALTER TABLE apipay_events RENAME TO gateway_events;
  END IF;
  -- Tên cột trung lập với nhà cung cấp.
  FOREACH item SLICE 1 IN ARRAY ARRAY[
    ['gateway_orders','bank_public_id','bank_key'],
    ['gateway_events','bank_public_id','bank_key'],
    ['gateway_events','transaction_id','event_key'],
    ['gateway_events','request_id','order_id']]
  LOOP
    IF EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='smartrent' AND table_name=item[1] AND column_name=item[2]) THEN
      EXECUTE format('ALTER TABLE %I RENAME COLUMN %I TO %I', item[1], item[2], item[3]);
    END IF;
  END LOOP;
  -- Tên ràng buộc theo bảng mới.
  FOREACH item SLICE 1 IN ARRAY ARRAY[
    ['gateway_orders','apipay_requests_pkey','gateway_orders_pkey'],
    ['gateway_orders','apipay_requests_provider_id_key','gateway_orders_provider_id_key'],
    ['gateway_orders','apipay_requests_invoice_id_fkey','gateway_orders_invoice_id_fkey'],
    ['gateway_orders','apipay_requests_user_id_fkey','gateway_orders_user_id_fkey'],
    ['gateway_events','apipay_events_pkey','gateway_events_pkey'],
    ['gateway_events','apipay_events_request_id_fkey','gateway_events_order_id_fkey'],
    ['gateway_events','apipay_events_payment_id_fkey','gateway_events_payment_id_fkey']]
  LOOP
    IF to_regclass('smartrent.' || item[1]) IS NOT NULL
       AND EXISTS(SELECT 1 FROM pg_constraint WHERE conname=item[2] AND conrelid=('smartrent.' || item[1])::regclass)
       AND NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname=item[3] AND conrelid=('smartrent.' || item[1])::regclass) THEN
      EXECUTE format('ALTER TABLE %I RENAME CONSTRAINT %I TO %I', item[1], item[2], item[3]);
    END IF;
  END LOOP;
  -- Bảng đổi tên từ cổng cũ: mọi dòng đang có là của cổng cũ ('apipay'); dòng mới mặc định 'pay2s' (đặt ở dưới).
  -- Phải gán trước khi dọn dữ liệu và trước chỉ mục nội dung duy nhất của Pay2S (cổng cũ dùng lại nội dung khi tạo lại QR).
  FOREACH item SLICE 1 IN ARRAY ARRAY[['gateway_orders'],['gateway_events']]
  LOOP
    IF to_regclass('smartrent.' || item[1]) IS NOT NULL
       AND NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='smartrent' AND table_name=item[1] AND column_name='provider') THEN
      EXECUTE format('ALTER TABLE %I ADD COLUMN provider text NOT NULL DEFAULT %L', item[1], 'apipay');
    END IF;
  END LOOP;
END $$;

ALTER INDEX IF EXISTS apipay_requests_invoice_idx RENAME TO gateway_orders_invoice_idx;
ALTER INDEX IF EXISTS apipay_requests_content_idx RENAME TO gateway_orders_content_idx;
ALTER INDEX IF EXISTS apipay_events_pending_idx RENAME TO gateway_events_pending_idx;
ALTER INDEX IF EXISTS apipay_events_request_idx RENAME TO gateway_events_order_idx;
ALTER INDEX IF EXISTS apipay_events_payment_unique RENAME TO gateway_events_payment_unique;

CREATE TABLE IF NOT EXISTS gateway_orders (
  id uuid PRIMARY KEY,                          -- cũng là orderId gửi Pay2S (dạng 32 ký tự hex)
  provider text NOT NULL DEFAULT 'pay2s',
  invoice_id uuid NOT NULL REFERENCES invoices(id),
  user_id uuid NOT NULL REFERENCES users(id),
  bank_key text NOT NULL,                       -- partnerCode:bank_id:số tài khoản@tên miền IPN
  amount numeric(16,0) NOT NULL,
  content text NOT NULL,                        -- orderInfo = nội dung chuyển khoản
  state text NOT NULL,
  provider_id text UNIQUE,                      -- requestId đã gửi
  pay_url text,
  qr_url text,
  qr_image text,
  bank_code text,
  account_number text,
  account_name text,
  expires_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS gateway_events (
  event_key text PRIMARY KEY,                   -- P2S-{transId}-{resultCode}
  provider text NOT NULL DEFAULT 'pay2s',
  bank_key text NOT NULL,                       -- partnerCode trong IPN
  amount numeric(16,0) NOT NULL,
  content text NOT NULL,
  reference_code text NOT NULL,                 -- transId
  transaction_date timestamptz NOT NULL,
  body_hash text NOT NULL,
  order_ref text,                               -- orderId nguyên văn trong IPN
  result_code integer,
  order_id uuid REFERENCES gateway_orders(id),
  payment_id uuid REFERENCES payments(id),
  state text NOT NULL DEFAULT 'pending',
  reason text,
  received_at timestamptz NOT NULL DEFAULT now(),
  processed_at timestamptz,
  attempts integer NOT NULL DEFAULT 0,
  next_attempt_at timestamptz NOT NULL DEFAULT now()
);

-- Database đổi tên từ bảng cũ: bổ sung cột mới.
ALTER TABLE gateway_orders ADD COLUMN IF NOT EXISTS provider text NOT NULL DEFAULT 'pay2s';
ALTER TABLE gateway_orders ALTER COLUMN provider SET DEFAULT 'pay2s';
ALTER TABLE gateway_orders ADD COLUMN IF NOT EXISTS qr_image text;
ALTER TABLE gateway_events ADD COLUMN IF NOT EXISTS provider text NOT NULL DEFAULT 'pay2s';
ALTER TABLE gateway_events ALTER COLUMN provider SET DEFAULT 'pay2s';
ALTER TABLE gateway_events ADD COLUMN IF NOT EXISTS order_ref text;
ALTER TABLE gateway_events ADD COLUMN IF NOT EXISTS result_code integer;

-- Dọn dữ liệu kỹ thuật của cổng cũ: bỏ đơn/QR và thông báo không gắn với tiền. Khoản tiền về nhưng chưa phân bổ
-- (pending/review) giữ lại để admin đối soát; phiếu thu đã ghi vẫn còn nguyên trong payments.
DO $$ BEGIN
  IF EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='smartrent' AND table_name='gateway_orders' AND column_name='provider') THEN
    UPDATE gateway_events SET state='review', reason='legacy_unprocessed' WHERE provider<>'pay2s' AND state='pending';
    DELETE FROM gateway_events WHERE provider<>'pay2s' AND state IN ('processed','ignored');
    DELETE FROM gateway_orders o WHERE provider<>'pay2s' AND NOT EXISTS(SELECT 1 FROM gateway_events e WHERE e.order_id=o.id);
    UPDATE notifications SET url=replace(url,'apipayReview=1','paymentReview=1') WHERE url LIKE '%apipayReview=1%';
  END IF;
END $$;

ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS apipay_requests_amount_check;
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS gateway_orders_amount_check;
ALTER TABLE gateway_orders ADD CONSTRAINT gateway_orders_amount_check CHECK(amount >= 1);
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS apipay_requests_content_check;
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS gateway_orders_content_check;
ALTER TABLE gateway_orders ADD CONSTRAINT gateway_orders_content_check CHECK(content ~ '^[A-Za-z0-9]{1,140}$');
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS apipay_requests_state_check;
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS gateway_orders_state_check;
ALTER TABLE gateway_orders ADD CONSTRAINT gateway_orders_state_check
  CHECK(state IN ('creating','ready','failed','unknown','paid','cancelled'));
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS gateway_orders_provider_check;
ALTER TABLE gateway_orders ADD CONSTRAINT gateway_orders_provider_check CHECK(provider IN ('pay2s','apipay'));
ALTER TABLE gateway_orders DROP CONSTRAINT IF EXISTS gateway_orders_qr_image_check;
ALTER TABLE gateway_orders ADD CONSTRAINT gateway_orders_qr_image_check
  CHECK(qr_image IS NULL OR (qr_image LIKE 'data:image/%' AND length(qr_image) <= 400000));

ALTER TABLE gateway_events DROP CONSTRAINT IF EXISTS apipay_events_amount_check;
ALTER TABLE gateway_events DROP CONSTRAINT IF EXISTS gateway_events_amount_check;
ALTER TABLE gateway_events ADD CONSTRAINT gateway_events_amount_check CHECK(amount >= 0);
ALTER TABLE gateway_events DROP CONSTRAINT IF EXISTS apipay_events_state_check;
ALTER TABLE gateway_events DROP CONSTRAINT IF EXISTS gateway_events_state_check;
ALTER TABLE gateway_events ADD CONSTRAINT gateway_events_state_check CHECK(state IN ('pending','processed','review','ignored'));
ALTER TABLE gateway_events DROP CONSTRAINT IF EXISTS gateway_events_provider_check;
ALTER TABLE gateway_events ADD CONSTRAINT gateway_events_provider_check CHECK(provider IN ('pay2s','apipay'));

DROP INDEX IF EXISTS gateway_orders_content_idx;
CREATE UNIQUE INDEX IF NOT EXISTS gateway_orders_pay2s_content_unique ON gateway_orders(content) WHERE provider='pay2s';
CREATE INDEX IF NOT EXISTS gateway_orders_invoice_idx ON gateway_orders(invoice_id,created_at DESC);
CREATE INDEX IF NOT EXISTS gateway_events_pending_idx ON gateway_events(received_at) WHERE state='pending';
CREATE INDEX IF NOT EXISTS gateway_events_order_idx ON gateway_events(order_id);
CREATE UNIQUE INDEX IF NOT EXISTS gateway_events_payment_unique ON gateway_events(payment_id) WHERE payment_id IS NOT NULL;
-- Mã hóa đơn sau khi bỏ gạch và viết hoa là duy nhất: phần đầu nội dung chuyển khoản không trỏ về hai hóa đơn.
CREATE UNIQUE INDEX IF NOT EXISTS invoices_transfer_content_unique ON invoices(upper(replace(code,'-',''))) WHERE code IS NOT NULL;

COMMENT ON TABLE gateway_orders IS 'Đơn thanh toán/QR đã tạo ở Pay2S cho hóa đơn. Không lưu khóa API.';
COMMENT ON TABLE gateway_events IS 'IPN Pay2S đã xác minh chữ ký; event_key duy nhất chống thu trùng. Worker ghi sổ payments cùng transaction.';
COMMENT ON COLUMN gateway_orders.content IS 'Nội dung chuyển khoản (orderInfo), duy nhất mỗi đơn: mã hóa đơn bỏ gạch + hậu tố ngẫu nhiên.';
COMMENT ON COLUMN gateway_orders.bank_key IS 'Tài khoản nhận tiền và nơi nhận IPN: partnerCode:bank_id:số tài khoản@tên miền IPN. Đổi thì không dùng lại QR cũ.';
COMMENT ON COLUMN gateway_events.event_key IS 'P2S-transId-resultCode (orderId thay transId khi đơn bị hủy).';

DO $$ BEGIN
 IF EXISTS(SELECT FROM pg_roles WHERE rolname='smartrent_app') THEN
   GRANT SELECT,INSERT,UPDATE ON gateway_orders,gateway_events TO smartrent_app;
 END IF;
END $$;
COMMIT;
