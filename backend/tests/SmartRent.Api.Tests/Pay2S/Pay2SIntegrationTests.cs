using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SmartRent.Api.Common;
using SmartRent.Api.Features.Pay2S;

namespace SmartRent.Api.Tests.Pay2S;

// Chỉ chạy trên DB tạm do run_pay2s.py tạo. Không ghi payment thử vào DB local của người dùng, không gọi Pay2S.
public class Pay2SIntegrationTests
{
    public sealed class Pay2SDatabaseFactAttribute : FactAttribute
    { public Pay2SDatabaseFactAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMARTRENT_PAY2S_TEST_CONNECTION"))) Skip = "Run python backend/tests/run_pay2s.py"; } }

    private static NpgsqlDataSource Db()
    {
        var b = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SMARTRENT_PAY2S_TEST_CONNECTION")) { SearchPath = "smartrent,public" };
        Assert.StartsWith("smartrent_audit_", b.Database); return NpgsqlDataSource.Create(b.ConnectionString);
    }
    private static async Task<string> Sql(NpgsqlDataSource db, string sql, params object[] args)
    {
        await using var cmd = db.CreateCommand(sql); foreach (var x in args) cmd.Parameters.AddWithValue(x);
        return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? "";
    }
    private static async Task<(Guid Invoice, Guid User)> Invoice(NpgsqlDataSource db, string? code = null)
    {
        var user = Guid.Parse(await Sql(db, "select user_id from contracts where code='HDTH-001'"));
        var id = Guid.NewGuid();
        await Sql(db, """
            insert into invoices(id,code,contract_id,kind,status,service_from,service_to,lines,issued_on,due_on,issued_at,issued_by)
            select $1,$2,c.id,'opening_balance','issued',current_date,current_date+1,
              '[{"id":"pay2s","code":"RENT","category":"rent","description":"Pay2S test","unit":"month","quantity":1,"unitPrice":100000}]'::jsonb,
              current_date,current_date+7,now(),(select id from users where role='admin') from contracts c where code='HDTH-001'
            """, id, code ?? "P2S-" + id.ToString("N")[..12]);
        return (id, user);
    }
    private static Task Partial(NpgsqlDataSource db, Guid invoice, decimal amount) => Sql(db, """
        insert into payments(code,user_id,contract_id,intended_invoice_id,amount,method,status,confirmed_at,confirmed_by,allocations)
        select 'P2SPART-'||gen_random_uuid()::text,c.user_id,c.id,i.id,$2,'cash','confirmed',now(),(select id from users where role='admin'),
          jsonb_build_array(jsonb_build_object('invoiceId',i.id,'amount',$2)) from invoices i join contracts c on c.id=i.contract_id where i.id=$1
        """, invoice, amount);

    private sealed class FakeClient : IPay2SClient
    {
        public int Calls; public readonly List<string> Cancelled = [];
        public Task<Pay2SCheckout> CreateAsync(Pay2SOrder order, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new Pay2SCheckout(order.OrderInfo, "https://payment.pay2s.vn/pay/" + order.OrderId,
                "https://payment.pay2s.vn/quicklink/MBB/0123456789/TEST?amount=" + order.Amount, "data:image/png;base64,iVBORw0KGgo=", "MBB", "0123456789", "TEST"));
        }
        public Task<bool> CancelAsync(string orderId, CancellationToken ct) { Cancelled.Add(orderId); return Task.FromResult(true); }
    }
    private sealed class UncertainClient : IPay2SClient
    {
        public Task<Pay2SCheckout> CreateAsync(Pay2SOrder order, CancellationToken ct) => throw new Pay2SException("provider_unavailable", "Chưa nhận phản hồi.", true);
        public Task<bool> CancelAsync(string orderId, CancellationToken ct) => Task.FromResult(false);
    }

    private static PortalPay2SController Portal(Pay2SStore store, IPay2SClient client, Guid user, Pay2SOptions? options = null) => new(options ?? Pay2STests.Options, store, client)
    { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString()), new Claim(ClaimTypes.Role, "user")], "test")) } } };
    private static JsonObject Body(IActionResult result) => Assert.IsType<JsonObject>(Assert.IsType<OkObjectResult>(result).Value);
    private static async Task Drain(Pay2SStore store) { for (var n = 0; n < 30 && await store.ProcessOneAsync(default); n++) { } }
    private static string OrderRef(JsonNode request) => Guid.Parse(request["id"]!.ToString()).ToString("N");

    private static async Task<IActionResult> Ipn(Pay2SStore store, byte[] raw)
    {
        var api = new Pay2SIpnController(Pay2STests.Options, store) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        api.Request.Scheme = "https"; api.Request.Body = new MemoryStream(raw);
        return await api.Receive(default);
    }

    [Pay2SDatabaseFact]
    public async Task CreateIsReusableOwnerScopedAndSignedIpnPaysExactlyOnce()
    {
        await using var db = Db(); var f = await Invoice(db); var store = new Pay2SStore(db, Pay2STests.Options); var client = new FakeClient();
        var portal = Portal(store, client, f.User);
        var first = Body(await portal.Create(f.Invoice, default)); var request = first["request"]!;
        Assert.Equal(100000, request["amount"]!.GetValue<decimal>());
        Assert.StartsWith("data:image/png", request["qrImage"]!.ToString());
        var again = Body(await portal.Create(f.Invoice, default));
        Assert.Equal(request["id"]!.ToString(), again["request"]!["id"]!.ToString()); Assert.Equal(1, client.Calls);
        Assert.Equal(404, Assert.IsType<ObjectResult>(await Portal(store, client, Guid.NewGuid()).Create(f.Invoice, default)).StatusCode);

        var transId = "T" + Guid.NewGuid().ToString("N");
        var raw = Pay2STests.IpnBody(Pay2STests.Options, OrderRef(request), 100000, 0, transId);
        var ok = Assert.IsType<OkObjectResult>(await Ipn(store, raw));
        Assert.Contains("\"success\":true", JsonSerializer.Serialize(ok.Value));
        Assert.IsType<OkObjectResult>(await Ipn(store, raw)); // Pay2S gửi lại: vẫn 200, không thu hai lần.
        // Store mới mô phỏng restart sau ACK: event vẫn còn trong SQL và chỉ một worker ghi được.
        var restarted = new Pay2SStore(db, Pay2STests.Options);
        await Task.WhenAll(restarted.ProcessOneAsync(default), store.ProcessOneAsync(default)); await Drain(store);
        Assert.Equal("paid", await Sql(db, "select payment_status from v_invoice_balances where id=$1", f.Invoice));
        Assert.Equal("1", await Sql(db, "select count(*)::text from payments where external_reference=$1", transId));
        Assert.Equal("paid", await Sql(db, "select state from gateway_orders where id=$1", Guid.Parse(request["id"]!.ToString())));
        Assert.IsType<OkObjectResult>(await Ipn(store, raw)); await Drain(store);
        Assert.Equal("1", await Sql(db, "select count(*)::text from payments where external_reference=$1", transId));
        Assert.Equal(409, Assert.IsType<ObjectResult>(await portal.Create(f.Invoice, default)).StatusCode);
    }

    [Pay2SDatabaseFact]
    public async Task BadSignatureOrHttpIsRejectedBeforeInbox()
    {
        await using var db = Db(); var store = new Pay2SStore(db, Pay2STests.Options);
        var forged = Pay2STests.IpnBody(new Pay2SOptions { AccessKey = "AK", SecretKey = "wrong" }, Guid.NewGuid().ToString("N"), 100000, 0, "FORGED1");
        Assert.Equal(401, Assert.IsType<UnauthorizedObjectResult>(await Ipn(store, forged)).StatusCode);
        var api = new Pay2SIpnController(Pay2STests.Options, store) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        api.Request.Body = new MemoryStream(Pay2STests.IpnBody(Pay2STests.Options, "X", 1, 0, "HTTP1"));
        Assert.IsType<BadRequestObjectResult>(await api.Receive(default));
        Assert.Equal("0", await Sql(db, "select count(*)::text from gateway_events where event_key in ('P2S-FORGED1-0','P2S-HTTP1-0')"));
    }

    [Pay2SDatabaseFact]
    public async Task WrongAmountUnknownOrderOtherPartnerAndCancelNeverPay()
    {
        await using var db = Db(); var store = new Pay2SStore(db, Pay2STests.Options);
        foreach (var mode in new[] { "less", "unknown", "partner", "cancel", "failed" })
        {
            var f = await Invoice(db); var state = Body(await Portal(store, new FakeClient(), f.User).Create(f.Invoice, default));
            var order = mode == "unknown" ? Guid.NewGuid().ToString("N") : OrderRef(state["request"]!);
            var trans = "T" + Guid.NewGuid().ToString("N");
            var raw = Pay2STests.IpnBody(Pay2STests.Options, order, mode == "less" ? 50000 : 100000,
                mode == "cancel" ? 2 : mode == "failed" ? 7 : 0, mode == "cancel" ? "" : trans, mode == "partner" ? "OTHERPARTNER" : "PAY2STEST");
            Assert.IsType<OkObjectResult>(await Ipn(store, raw)); await Drain(store);
            Assert.Equal("100000", await Sql(db, "select outstanding_amount::text from v_invoice_balances where id=$1", f.Invoice));
            var key = mode == "cancel" ? "P2S-" + order + "-2" : "P2S-" + trans + (mode == "failed" ? "-7" : "-0");
            var expected = mode switch { "less" => "review:amount_mismatch", "unknown" => "review:unknown_order", "partner" => "ignored:different_partner",
                "cancel" => "ignored:order_cancelled", _ => "ignored:result_7" };
            Assert.Equal(expected, await Sql(db, "select state||':'||reason from gateway_events where event_key=$1", key));
            if (mode == "cancel")
            {
                Assert.Equal("cancelled", await Sql(db, "select state from gateway_orders where id=$1", Guid.Parse(state["request"]!["id"]!.ToString())));
                Assert.Null((await store.StateAsync(f.Invoice, f.User, default))["request"]);
            }
        }
    }

    [Pay2SDatabaseFact]
    public async Task ConcurrentReservationCreatesOneOrderAndBalanceChangeGoesToReview()
    {
        await using var db = Db(); var f = await Invoice(db); var store = new Pay2SStore(db, Pay2STests.Options);
        async Task<bool> Reserve() { try { return await store.ReserveAsync(f.Invoice, f.User, default) is not null; } catch (LeaseHttpException e) { Assert.Equal(409, e.Status); return false; } }
        var results = await Task.WhenAll(Reserve(), Reserve()); Assert.Single(results, x => x);
        var order = Guid.Parse(await Sql(db, "select id from gateway_orders where invoice_id=$1", f.Invoice));
        await Sql(db, "update gateway_orders set state='ready' where id=$1", order);
        await Partial(db, f.Invoice, 1000);
        var trans = "T" + Guid.NewGuid().ToString("N");
        await Ipn(store, Pay2STests.IpnBody(Pay2STests.Options, order.ToString("N"), 100000, 0, trans)); await Drain(store);
        Assert.Equal("review:invoice_balance_changed", await Sql(db, "select state||':'||reason from gateway_events where event_key=$1", "P2S-" + trans + "-0"));
        Assert.Equal("99000", await Sql(db, "select outstanding_amount::text from v_invoice_balances where id=$1", f.Invoice));
        Assert.True((await store.StateAsync(f.Invoice, f.User, default))["review"]!.GetValue<bool>());
    }

    [Pay2SDatabaseFact]
    public async Task UncertainCreationBlocksRetryForAMinuteAndLateIpnStillPays()
    {
        await using var db = Db(); var f = await Invoice(db); var store = new Pay2SStore(db, Pay2STests.Options);
        Assert.Equal(502, Assert.IsType<ObjectResult>(await Portal(store, new UncertainClient(), f.User).Create(f.Invoice, default)).StatusCode);
        var order = Guid.Parse(await Sql(db, "select id from gateway_orders where invoice_id=$1", f.Invoice));
        Assert.Equal("unknown", await Sql(db, "select state from gateway_orders where id=$1", order));
        Assert.Equal(409, Assert.IsType<ObjectResult>(await Portal(store, new FakeClient(), f.User).Create(f.Invoice, default)).StatusCode);
        // Pay2S thực ra đã tạo đơn và khách đã trả: IPN đến muộn vẫn ghi đúng hóa đơn.
        await Ipn(store, Pay2STests.IpnBody(Pay2STests.Options, order.ToString("N"), 100000, 0, "T" + Guid.NewGuid().ToString("N"))); await Drain(store);
        Assert.Equal("paid", await Sql(db, "select payment_status from v_invoice_balances where id=$1", f.Invoice));
    }

    [Pay2SDatabaseFact]
    public async Task BalanceChangeCreatesNewMemoAndCancelsTheOldOrder()
    {
        await using var db = Db(); var f = await Invoice(db, "HD-" + Random.Shared.Next(10000000, 99999999));
        var store = new Pay2SStore(db, Pay2STests.Options); var client = new FakeClient(); var portal = Portal(store, client, f.User);
        var first = Body(await portal.Create(f.Invoice, default))["request"]!;
        Assert.Matches("^HD[0-9]{8}[A-Z2-9]{6}$", first["content"]!.ToString());
        await Partial(db, f.Invoice, 50000);
        var second = Body(await portal.Create(f.Invoice, default))["request"]!;
        Assert.Equal(50000, second["amount"]!.GetValue<decimal>());
        Assert.NotEqual(first["content"]!.ToString(), second["content"]!.ToString());
        Assert.Equal(new[] { OrderRef(first) }, client.Cancelled);
        Assert.Equal("cancelled", await Sql(db, "select state from gateway_orders where id=$1", Guid.Parse(first["id"]!.ToString())));
        await Ipn(store, Pay2STests.IpnBody(Pay2STests.Options, OrderRef(second), 50000, 0, "T" + Guid.NewGuid().ToString("N"))); await Drain(store);
        Assert.Equal("paid", await Sql(db, "select payment_status from v_invoice_balances where id=$1", f.Invoice));
    }

    [Pay2SDatabaseFact]
    public async Task NewIpnHostCreatesNewOrderAndCancelsTheOldOne()
    {
        // Tunnel local đổi địa chỉ mỗi lần chạy: đơn cũ báo IPN về địa chỉ chết nên không được dùng lại.
        await using var db = Db(); var f = await Invoice(db); var client = new FakeClient();
        var first = Body(await Portal(new Pay2SStore(db, Pay2STests.Options), client, f.User).Create(f.Invoice, default))["request"]!;
        var moved = Pay2STests.Options; moved.IpnUrl = "https://tunnel-two.example.com/api/v1/pay2s/ipn";
        var second = Body(await Portal(new Pay2SStore(db, moved), client, f.User, moved).Create(f.Invoice, default))["request"]!;
        Assert.NotEqual(first["id"]!.ToString(), second["id"]!.ToString());
        Assert.Equal(new[] { OrderRef(first) }, client.Cancelled);
        Assert.Equal("cancelled", await Sql(db, "select state from gateway_orders where id=$1", Guid.Parse(first["id"]!.ToString())));
        Assert.EndsWith("@tunnel-two.example.com", await Sql(db, "select bank_key from gateway_orders where id=$1", Guid.Parse(second["id"]!.ToString())));
    }

    [Pay2SDatabaseFact]
    public async Task AdminCanReconcileOnePaymentOrIgnoreUnrelatedMoneyWithAuditReason()
    {
        await using var db = Db(); var f = await Invoice(db); var store = new Pay2SStore(db, Pay2STests.Options);
        var unknownTrans = "T" + Guid.NewGuid().ToString("N");
        await Ipn(store, Pay2STests.IpnBody(Pay2STests.Options, Guid.NewGuid().ToString("N"), 100000, 0, unknownTrans)); await Drain(store);
        var unknown = "P2S-" + unknownTrans + "-0";
        var actor = Guid.Parse(await Sql(db, "select id from users where role='admin'"));
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        AdminPaymentEventsController Controller(string role) => new(db) { ControllerContext = new() {
            HttpContext = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim(ClaimTypes.Role, role)], "test")) } } };
        var api = Controller("admin");
        var reason = JsonSerializer.SerializeToElement(new { reason = "Khoản ngoài hóa đơn" });
        Assert.Equal(403, Assert.IsType<ObjectResult>(await Controller("user").Ignore(unknown, reason, default)).StatusCode);
        Assert.IsType<OkObjectResult>(await api.Ignore(unknown, reason, default));
        Assert.StartsWith("admin_ignored:" + actor, await Sql(db, "select reason from gateway_events where event_key=$1", unknown));

        var known = Body(await Portal(store, new FakeClient(), f.User).Create(f.Invoice, default));
        var trans = "T" + Guid.NewGuid().ToString("N");
        await Ipn(store, Pay2STests.IpnBody(Pay2STests.Options, OrderRef(known["request"]!), 50000, 0, trans)); await Drain(store);
        var key = "P2S-" + trans + "-0";
        Assert.True((await store.StateAsync(f.Invoice, f.User, default))["review"]!.GetValue<bool>());
        var payment = Guid.NewGuid();
        await Sql(db, """
            insert into payments(id,code,user_id,contract_id,intended_invoice_id,amount,method,external_reference,status,confirmed_at,confirmed_by,allocations)
            select $1,'P2SMANUAL-'||$1::text,c.user_id,c.id,i.id,50000,'bank_transfer',$3,'confirmed',now(),(select id from users where role='admin'),
              jsonb_build_array(jsonb_build_object('invoiceId',i.id,'amount',50000)) from invoices i join contracts c on c.id=i.contract_id where i.id=$2
            """, payment, f.Invoice, trans);
        Assert.Equal(422, Assert.IsType<ObjectResult>(await api.Reconcile(key, JsonSerializer.SerializeToElement(new { paymentId = Guid.NewGuid() }), default)).StatusCode);
        var link = JsonSerializer.SerializeToElement(new { paymentId = payment });
        Assert.IsType<OkObjectResult>(await api.Reconcile(key, link, default));
        Assert.IsType<OkObjectResult>(await api.Reconcile(key, link, default));
        Assert.False((await store.StateAsync(f.Invoice, f.User, default))["review"]!.GetValue<bool>());
        Assert.Equal("50000", await Sql(db, "select outstanding_amount::text from v_invoice_balances where id=$1", f.Invoice));
        var list = Assert.IsType<OkObjectResult>(await api.Events(1, default));
        Assert.DoesNotContain(key, JsonSerializer.Serialize(list.Value));
    }
}
