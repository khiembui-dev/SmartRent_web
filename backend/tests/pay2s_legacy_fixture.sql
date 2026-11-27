-- Dựng lại 2 bảng của cổng thanh toán cũ (như database production trước migration 18) để kiểm tra đường nâng cấp.
-- Chỉ chạy trên database tạm của run_pay2s.py.
SET search_path=smartrent,public;
DROP TABLE IF EXISTS gateway_events;
DROP TABLE IF EXISTS gateway_orders;
CREATE TABLE apipay_requests (
  id uuid PRIMARY KEY,
  invoice_id uuid NOT NULL REFERENCES invoices(id),
  user_id uuid NOT NULL REFERENCES users(id),
  bank_public_id text NOT NULL,
  amount numeric(16,0) NOT NULL CHECK(amount BETWEEN 1 AND 300000000),
  content text NOT NULL CHECK(content ~ '^[A-Z0-9]{1,140}$'),
  state text NOT NULL CHECK(state IN ('creating','ready','failed','unknown')),
  provider_id text UNIQUE,
  pay_url text, qr_url text, bank_code text, account_number text, account_name text, expires_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX apipay_requests_invoice_idx ON apipay_requests(invoice_id,created_at DESC);
CREATE INDEX apipay_requests_content_idx ON apipay_requests(bank_public_id,content,created_at DESC);
CREATE TABLE apipay_events (
  transaction_id text PRIMARY KEY,
  bank_public_id text NOT NULL,
  amount numeric(16,0) NOT NULL CHECK(amount>0),
  content text NOT NULL,
  reference_code text NOT NULL,
  transaction_date timestamptz NOT NULL,
  body_hash text NOT NULL,
  request_id uuid REFERENCES apipay_requests(id),
  payment_id uuid REFERENCES payments(id),
  state text NOT NULL DEFAULT 'pending' CHECK(state IN ('pending','processed','review','ignored')),
  reason text,
  received_at timestamptz NOT NULL DEFAULT now(),
  processed_at timestamptz,
  attempts integer NOT NULL DEFAULT 0,
  next_attempt_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX apipay_events_pending_idx ON apipay_events(received_at) WHERE state='pending';
CREATE INDEX apipay_events_request_idx ON apipay_events(request_id);
CREATE UNIQUE INDEX apipay_events_payment_unique ON apipay_events(payment_id) WHERE payment_id IS NOT NULL;

-- Như production: cổng cũ tạo lại QR với cùng nội dung -> 2 đơn trùng content; một khoản cần đối soát, một sự kiện đã bỏ qua.
INSERT INTO apipay_requests(id,invoice_id,user_id,bank_public_id,amount,content,state,provider_id)
SELECT '00000000-0000-0000-0000-0000000000a1',i.id,c.user_id,'legacy-bank',100000,'HD00000093','ready','LEGACY1'
FROM invoices i JOIN contracts c ON c.id=i.contract_id WHERE i.code='HD-001';
INSERT INTO apipay_requests(id,invoice_id,user_id,bank_public_id,amount,content,state,provider_id)
SELECT '00000000-0000-0000-0000-0000000000a2',i.id,c.user_id,'legacy-bank',100000,'HD00000093','ready','LEGACY2'
FROM invoices i JOIN contracts c ON c.id=i.contract_id WHERE i.code='HD-001';
INSERT INTO apipay_requests(id,invoice_id,user_id,bank_public_id,amount,content,state,provider_id)
SELECT '00000000-0000-0000-0000-0000000000a3',i.id,c.user_id,'legacy-bank',100000,'HD00000094','ready','LEGACY3'
FROM invoices i JOIN contracts c ON c.id=i.contract_id WHERE i.code='HD-001';
INSERT INTO apipay_events(transaction_id,bank_public_id,amount,content,reference_code,transaction_date,body_hash,request_id,state,reason)
VALUES ('legacy-review','legacy-bank',50000,'HD00000094','FTLEGACY1',now(),'hash','00000000-0000-0000-0000-0000000000a3','review','amount_mismatch'),
       ('legacy-ignored','legacy-bank',1000,'OTHER','FTLEGACY2',now(),'hash',NULL,'ignored','different_bank');
INSERT INTO notifications(recipient_id,event_key,title,body,url)
SELECT id,'apipay:legacy','Khoản cần đối chiếu','Kiểm tra','/admin/invoices?apipayReview=1' FROM users WHERE role='admin';
