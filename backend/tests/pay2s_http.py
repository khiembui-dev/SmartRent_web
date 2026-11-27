"""HTTP pipeline checks on run_pay2s.py's disposable database; never calls Pay2S servers."""
import hashlib
import hmac
import json
import os
import pathlib
import re
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import uuid

ROOT = pathlib.Path(__file__).resolve().parents[2]
connection = os.environ["SMARTRENT_PAY2S_TEST_CONNECTION"]
database = re.search(r"(?i)Database=([^;]+)", connection)[1]
assert re.fullmatch(r"smartrent_audit_[a-f0-9]{12}", database)
BASE = "http://127.0.0.1:5083/api/v1"
ACCESS, SECRET, PARTNER = "http-fixture-access", "http-fixture-secret", "PAY2SHTTP"
checks = 0


def sql(statement):
    p = subprocess.run(["docker", "compose", "exec", "-T", "db", "psql", "-U", "postgres", "-d", database,
                        "-v", "ON_ERROR_STOP=1", "-At"], input=statement.encode(), capture_output=True, cwd=ROOT, check=True)
    return p.stdout.decode("utf-8").strip()


def request(path, method="GET", raw=None, token=None, https=False, ipn_port=False):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    if https:
        headers["X-Forwarded-Proto"] = "https"
    target = BASE.replace(":5083/", ":5084/") if ipn_port else BASE
    try:
        with urllib.request.urlopen(urllib.request.Request(target + path, data=raw, method=method, headers=headers), timeout=9) as response:
            return response.status, response.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()


def expect(status, path, **kwargs):
    global checks
    actual, body = request(path, **kwargs)
    assert actual == status, (path, actual, status, body[:200])
    checks += 1
    return body


def ipn(order_id, amount, trans_id, result_code=0, secret=SECRET):
    """Body IPN như Pay2S gửi: chữ ký m2signature theo thứ tự khóa trong tài liệu."""
    values = {"amount": str(amount), "extraData": "", "message": "Paymentsuccessful", "orderId": order_id, "orderInfo": "HTTPFIXTURE01",
              "orderType": "pay2s", "partnerCode": PARTNER, "payType": "qr", "requestId": "INV-HTTP", "responseTime": "1764300000000",
              "resultCode": str(result_code), "transId": trans_id}
    raw = "accessKey=" + ACCESS + "".join("&" + k + "=" + v for k, v in values.items())
    body = dict(values, accessKey=ACCESS, amount=amount, responseTime=1764300000000, resultCode=result_code, requestTrace="REQ-HTTP",
                m2signature=hmac.new(secret.encode(), raw.encode(), hashlib.sha256).hexdigest())
    return json.dumps(body).encode()


for number in [5083, 5084]:
    with socket.socket() as port:
        if port.connect_ex(("127.0.0.1", number)) == 0:
            raise SystemExit("Pay2S test port is already in use; stop the previous test API.")

ids = json.loads(sql("""select jsonb_build_object('admin',(select id from smartrent.users where role='admin'),
 'user',(select id from smartrent.users where code='KH-001'),
 'invoice',(select id from smartrent.invoices where code='HD-001'))::text"""))
tokens = {role: secrets.token_urlsafe(32) for role in ["admin", "user"]}
for role, token in tokens.items():
    sql("insert into smartrent.auth_tokens(user_id,kind,token_hash,expires_at) values('%s','session','%s',now()+interval '1 hour')" %
        (ids[role], hashlib.sha256(token.encode()).hexdigest().upper()))

# Hóa đơn mới + đơn Pay2S đã sẵn sàng (như sau khi khách mở trang thanh toán) để IPN thật đi qua toàn bộ pipeline.
invoice, order = str(uuid.uuid4()), uuid.uuid4()
sql(f"""set search_path=smartrent,public;
insert into invoices(id,code,contract_id,kind,status,service_from,service_to,lines,issued_on,due_on,issued_at,issued_by)
select '{invoice}','P2SHTTP-{order.hex[:8]}',c.id,'opening_balance','issued',current_date,current_date+1,
  '[{{"id":"http","code":"RENT","category":"rent","description":"Pay2S HTTP","unit":"month","quantity":1,"unitPrice":120000}}]'::jsonb,
  current_date,current_date+7,now(),(select id from users where role='admin') from contracts c where code='HDTH-001';
insert into gateway_orders(id,provider,invoice_id,user_id,bank_key,amount,content,state,pay_url)
select '{order}','pay2s','{invoice}',c.user_id,'{PARTNER}:MBB:0123456789',120000,'HTTPFIXTURE01','ready','https://payment.pay2s.vn/pay/x'
from contracts c where code='HDTH-001';""")

env = dict(os.environ, ConnectionStrings__SmartRent=connection, ASPNETCORE_ENVIRONMENT="Development",
           Pay2S__Enabled="true", Pay2S__PartnerCode=PARTNER, Pay2S__AccessKey=ACCESS, Pay2S__SecretKey=SECRET,
           Pay2S__BankId="MBB", Pay2S__AccountNumber="0123456789", Pay2S__IpnUrl="https://fixture.invalid/api/v1/pay2s/ipn",
           Pay2S__ReturnBaseUrl="https://fixture.invalid", Pay2S__IpnListenerReturnTo="http://localhost:5174",
           Pay2S__IpnListenerPort="5084", Pay2S__Sandbox="false",
           ReverseProxy__TrustedProxies="127.0.0.1,::1")
with tempfile.TemporaryDirectory(prefix="smartrent_pay2s_http_") as directory:
    with open(pathlib.Path(directory) / "api.log", "w", encoding="utf-8") as log:
        api = subprocess.Popen(["dotnet", str(ROOT / "backend/src/SmartRent.Api/bin/Debug/net10.0/SmartRent.Api.dll"),
                                "--urls", "http://127.0.0.1:5083;http://127.0.0.1:5084", "--contentRoot", str(ROOT / "backend/src/SmartRent.Api")],
                               cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            for _ in range(100):
                if api.poll() is not None:
                    raise RuntimeError("Pay2S test API did not start.")
                try:
                    status, _ = request("/dev/database-check")
                    if status == 200:
                        break
                except OSError:
                    time.sleep(0.1)
            else:
                raise RuntimeError("Pay2S test API startup timed out.")
            payment = "/portal/pay2s/invoices/" + ids["invoice"] + "/payment-request"
            expect(401, payment)
            expect(403, payment, token=tokens["admin"])
            state = json.loads(expect(200, payment, token=tokens["user"]))
            assert state["available"] and state["pendingManual"] and state["request"] is None, state
            expect(404, "/portal/pay2s/invoices/" + str(uuid.uuid4()) + "/payment-request", token=tokens["user"])
            # Hóa đơn demo có báo chuyển khoản chờ duyệt: POST không gọi Pay2S, không tạo thêm QR.
            expect(409, payment, method="POST", raw=b'{"amount":1}', token=tokens["user"])
            expect(401, "/admin/payment-events")
            expect(403, "/admin/payment-events", token=tokens["user"])
            expect(200, "/admin/payment-events", token=tokens["admin"])
            body = ipn(order.hex, 120000, "HTTP" + uuid.uuid4().hex)
            expect(400, "/pay2s/ipn", method="POST", raw=body)  # HTTP thuần không đủ.
            expect(401, "/pay2s/ipn", method="POST", raw=ipn(order.hex, 120000, "FORGED", secret="wrong"), https=True)
            expect(400, "/pay2s/ipn", method="POST", raw=b"not json", https=True)
            expect(404, "/dev/database-check", ipn_port=True)
            expect(404, "/portal/invoices/" + ids["invoice"], token=tokens["user"], ipn_port=True)
            expect(404, "/pay2s/ipn", ipn_port=True)
            expect(404, "/pay2s/ipn?unexpected=1", method="POST", raw=body, https=True, ipn_port=True)
            # Pay2S đưa khách về redirectUrl HTTPS (tunnel); cổng IPN chỉ chuyển tiếp đúng dạng /invoices/{id}/pay về frontend local.
            class NoRedirect(urllib.request.HTTPRedirectHandler):
                def redirect_request(self, *args, **kwargs):
                    return None
            back = "/invoices/" + invoice + "/pay"
            try:
                urllib.request.build_opener(NoRedirect).open("http://127.0.0.1:5084" + back, timeout=9)
                raise AssertionError("return path should redirect")
            except urllib.error.HTTPError as e:
                assert e.code == 302 and e.headers["Location"] == "http://localhost:5174" + back, (e.code, e.headers["Location"])
            expect(404, "/invoices/" + invoice + "/other", ipn_port=True)
            checks += 1
            acked = json.loads(expect(200, "/pay2s/ipn", method="POST", raw=body, https=True, ipn_port=True))
            assert acked == {"success": True}, acked
            assert json.loads(expect(200, "/pay2s/ipn", method="POST", raw=body, https=True)) == {"success": True}
            for _ in range(60):
                if sql(f"select payment_status from smartrent.v_invoice_balances where id='{invoice}'") == "paid":
                    break
                time.sleep(0.25)
            else:
                raise AssertionError("Worker did not record the Pay2S payment.")
            assert sql(f"select count(*) from smartrent.payments where intended_invoice_id='{invoice}' and status='confirmed'") == "1"
            assert sql(f"select state from smartrent.gateway_orders where id='{order}'") == "paid"
            checks += 3

            # Mốc "tiền phòng đã đóng đến" tự lùi về sau khi Pay2S báo đã trả hóa đơn tiền phòng.
            rent = json.loads(sql("""set search_path=smartrent,public;
select jsonb_build_object('invoice',i.id,'contract',i.contract_id,'user',c.user_id,'amount',b.outstanding_amount,'from',i.service_from)::text
from invoices i join v_invoice_balances b on b.id=i.id join contracts c on c.id=i.contract_id join users u on u.id=c.user_id
where i.status='issued' and i.kind='periodic' and not i.metered_only and b.outstanding_amount>0 and c.status='active'
  and u.is_active and u.login_enabled
order by i.service_from limit 1""").splitlines()[-1])
            # Trả hết các hóa đơn còn nợ khác của hợp đồng (chỉ trên DB tạm) để mốc chỉ phụ thuộc hóa đơn được Pay2S thanh toán.
            sql(f"""set search_path=smartrent,public;
insert into payments(code,user_id,contract_id,intended_invoice_id,amount,method,status,confirmed_at,confirmed_by,allocations)
select 'P2SHTTP-SETTLE-'||i.id::text,c.user_id,c.id,i.id,b.outstanding_amount,'cash','confirmed',now(),(select id from users where role='admin'),
  jsonb_build_array(jsonb_build_object('invoiceId',i.id,'amount',b.outstanding_amount))
from invoices i join v_invoice_balances b on b.id=i.id join contracts c on c.id=i.contract_id
where i.contract_id='{rent['contract']}' and i.status='issued' and b.outstanding_amount>0 and i.id<>'{rent['invoice']}';""")
            last_day = sql(f"""select max(service_to)-1 from smartrent.invoices where contract_id='{rent['contract']}' and status='issued'
  and kind in ('periodic','final') and not metered_only""").splitlines()[-1]
            rent_token = secrets.token_urlsafe(32)
            sql("insert into smartrent.auth_tokens(user_id,kind,token_hash,expires_at) values('%s','session','%s',now()+interval '1 hour')" %
                (rent["user"], hashlib.sha256(rent_token.encode()).hexdigest().upper()))

            def paid_through():
                tenancies = json.loads(expect(200, "/portal/tenancies", token=rent_token))
                contract = next(t for t in tenancies if t["id"] == rent["contract"])["contract"]
                return (contract.get("rentPaid") or {}).get("paidThrough")

            before = paid_through()
            first_rent = sql(f"""select min(service_from) from smartrent.invoices where contract_id='{rent['contract']}' and status='issued'
  and kind in ('periodic','final') and not metered_only""").splitlines()[-1]
            expected_before = None if rent["from"] == first_rent else sql(f"select date '{rent['from']}'-1").splitlines()[-1]
            assert before == expected_before, (before, expected_before)
            rent_order = uuid.uuid4()
            sql(f"""set search_path=smartrent,public;
insert into gateway_orders(id,provider,invoice_id,user_id,bank_key,amount,content,state,pay_url)
values('{rent_order}','pay2s','{rent['invoice']}','{rent['user']}','{PARTNER}:MBB:0123456789',{rent['amount']},'HTTPRENT{rent_order.hex[:8].upper()}','ready','https://payment.pay2s.vn/pay/y');""")
            amount = int(float(rent["amount"]))
            assert json.loads(expect(200, "/pay2s/ipn", method="POST", raw=ipn(rent_order.hex, amount, "RENT" + uuid.uuid4().hex), https=True)) == {"success": True}
            for _ in range(60):
                if sql(f"select payment_status from smartrent.v_invoice_balances where id='{rent['invoice']}'") == "paid":
                    break
                time.sleep(0.25)
            else:
                raise AssertionError("Worker did not record the rent payment.")
            after = paid_through()
            assert after == last_day and (before is None or after > before), (before, after, last_day)
            print(f"Rent paid-through advanced after Pay2S IPN: {before} -> {after}")
            checks += 2
        finally:
            api.terminate()
            try:
                api.wait(10)
            except subprocess.TimeoutExpired:
                api.kill()
print(f"Pay2S HTTP checks passed: {checks}")
