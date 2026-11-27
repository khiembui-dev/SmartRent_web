using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using SmartRent.Api.Common;
using SmartRent.Api.Features.Payments;
using static SmartRent.Api.Common.BusinessData;

namespace SmartRent.Api.Features.Pay2S;

// Repository Pay2S trên 2 bảng chung gateway_orders/gateway_events (migration 18) và sổ payments của hệ thống. Không chứa khóa API.
// Luồng: khách mở trang thanh toán -> Reserve (khóa theo hóa đơn) -> gọi Pay2S tạo đơn -> SaveCheckout (QR)
//        Pay2S gọi IPN -> Accept (inbox, COMMIT rồi mới trả 200) -> worker ProcessOne ghi phiếu thu cùng transaction.
public sealed class Pay2SStore(NpgsqlDataSource db, Pay2SOptions options)
{
    private const string Provider = "pay2s";
    private const string MemoAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    // orderInfo (nội dung chuyển khoản) phải là chữ/số 10-32 ký tự và không lặp giữa các đơn của tài khoản Pay2S.
    // Dạng: mã hóa đơn bỏ gạch + hậu tố ngẫu nhiên, ví dụ HD-00000178 -> HD00000178K7QM2X. Hậu tố tránh trùng giữa
    // các lần tạo lại QR và giữa máy local với production (dùng chung một tài khoản Pay2S).
    public static string NewMemo(string invoiceCode)
    {
        var prefix = new string(invoiceCode.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        if (prefix.Length is < 1 or > 24) throw Invalid("Mã hóa đơn không tạo được nội dung chuyển khoản. Vui lòng liên hệ chủ trọ.");
        var length = Math.Max(6, 10 - prefix.Length);
        return prefix + new string(Enumerable.Range(0, length).Select(_ => MemoAlphabet[RandomNumberGenerator.GetInt32(MemoAlphabet.Length)]).ToArray());
    }

    private static Task<JsonObject> Invoice(NpgsqlConnection c, NpgsqlTransaction? t, Guid invoice, Guid user, CancellationToken ct) => Row(c, t, """
        select jsonb_build_object('id',i.id,'code',i.code,'status',i.status,'kind',i.kind,
          'contractId',i.contract_id,'adjustment',i.adjusts_invoice_id is not null,'amount',b.outstanding_amount,'paymentStatus',b.payment_status)::text
        from invoices i join contracts k on k.id=i.contract_id join v_invoice_balances b on b.id=i.id
        where i.id=@id and k.user_id=@user and i.status<>'draft'
        """, ct, "id", invoice, "user", user);

    public async Task<JsonObject> StateAsync(Guid invoice, Guid user, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var inv = await Invoice(c, null, invoice, user, ct);
        var state = new JsonObject
        {
            ["available"] = options.Ready,
            ["paymentStatus"] = inv.Text("paymentStatus"),
            ["outstandingAmount"] = inv.Number("amount"),
            ["request"] = null,
            ["review"] = false,
            ["creating"] = false
        };
        if (!options.Ready)
            return state;
        state["review"] = await NeedsReview(c, null, invoice, ct);
        state["pendingManual"] = await PendingManual(c, null, invoice, ct);
        state["creating"] = await Scalar(c, null, "select 'yes' from gateway_orders where invoice_id=@id and provider='pay2s' and state='creating' and created_at>now()-interval '1 minute' limit 1", ct, "id", invoice) is not null;
        // Số dư đổi/hóa đơn hủy/đổi tài khoản nhận thì không đưa QR cũ cho khách.
        if (inv.Text("status") == "issued" && !inv["adjustment"]!.GetValue<bool>() && inv.Number("amount") > 0
            && !state["review"]!.GetValue<bool>() && !state["pendingManual"]!.GetValue<bool>())
        {
            var json = await Scalar(c, null, """
                select jsonb_build_object('id',id,'amount',amount,'content',content,'payUrl',pay_url,'qrUrl',qr_url,'qrImage',qr_image,
                  'bankCode',bank_code,'accountNumber',account_number,'accountName',account_name,'expiresAt',expires_at,'createdAt',created_at)::text
                from gateway_orders r where invoice_id=@id and user_id=@user and provider='pay2s' and bank_key=@bank
                  and state='ready' and amount=@amount and (expires_at is null or expires_at>now())
                  and not exists(select 1 from gateway_events e where e.order_id=r.id and e.state='processed')
                order by created_at desc limit 1
                """, ct, "id", invoice, "user", user, "bank", options.BankKey, "amount", inv.Number("amount"));
            state["request"] = json is null ? null : JsonNode.Parse(json);
        }
        return state;
    }

    private static async Task<bool> NeedsReview(NpgsqlConnection c, NpgsqlTransaction? t, Guid invoice, CancellationToken ct) =>
        await Scalar(c, t, "select 'yes' from gateway_events e join gateway_orders r on r.id=e.order_id where r.invoice_id=@id and e.state='review' limit 1", ct, "id", invoice) is not null;
    private static async Task<bool> PendingManual(NpgsqlConnection c, NpgsqlTransaction? t, Guid invoice, CancellationToken ct) =>
        await Scalar(c, t, "select 'yes' from payments where intended_invoice_id=@id and status='pending' limit 1", ct, "id", invoice) is not null;

    // Khóa theo hóa đơn để 2 tab không tạo 2 đơn. COMMIT trước khi gọi Pay2S, không giữ khóa khi chờ HTTP.
    // Trả null khi đã có đơn dùng được. Đơn cũ khác số tiền được trả về trong "stale" để hủy sau khi tạo đơn mới.
    public async Task<JsonObject?> ReserveAsync(Guid invoice, Guid user, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        await Execute(c, t, "set local lock_timeout='3s'; set local statement_timeout='5s'", ct);
        await Execute(c, t, "select pg_advisory_xact_lock(hashtextextended(@key,0))", ct, "key", "gateway:" + invoice);
        var inv = await Invoice(c, t, invoice, user, ct);
        if (inv.Text("status") != "issued" || inv["adjustment"]!.GetValue<bool>() || inv.Number("amount") <= 0)
            throw new LeaseHttpException(409, "invoice_not_payable", "Hóa đơn không còn khoản cần thanh toán.");
        if (inv.Number("amount") > 10_000_000_000)
            throw Invalid("Số tiền vượt hạn mức thanh toán tự động. Vui lòng liên hệ chủ trọ.");
        if (await NeedsReview(c, t, invoice, ct) || await PendingManual(c, t, invoice, ct))
            throw new LeaseHttpException(409, "payment_review", "Đã có khoản chuyển đang được đối chiếu. Chưa chuyển thêm tiền.");
        if (await Scalar(c, t, """
                select 'yes' from gateway_orders r where invoice_id=@id and provider='pay2s' and bank_key=@bank and state='ready' and amount=@amount
                  and (expires_at is null or expires_at>now()) and not exists(select 1 from gateway_events e where e.order_id=r.id and e.state='processed') limit 1
                """, ct, "id", invoice, "bank", options.BankKey, "amount", inv.Number("amount")) is not null)
        {
            await t.CommitAsync(ct);
            return null;
        }
        if (await Scalar(c, t, "select 'yes' from gateway_orders where invoice_id=@id and provider='pay2s' and state in ('creating','unknown','failed') and created_at>now()-interval '1 minute' limit 1", ct, "id", invoice) is not null)
            throw new LeaseHttpException(409, "payment_creating", "Yêu cầu trước đang được xử lý. Đợi một phút rồi kiểm tra lại.");
        var stale = new JsonArray((await Rows(c, t, """
            select jsonb_build_object('id',id)::text from gateway_orders where invoice_id=@id and provider='pay2s' and state='ready'
            """, ct, "id", invoice)).Select(x => (JsonNode?)JsonValue.Create(x.Text("id"))).ToArray());
        var id = Guid.NewGuid();
        var memo = NewMemo(inv.Text("code") ?? "");
        await Execute(c, t, """
            insert into gateway_orders(id,provider,invoice_id,user_id,bank_key,amount,content,state)
            values(@id,'pay2s',@invoice,@user,@bank,@amount,@content,'creating')
            """, ct, "id", id, "invoice", invoice, "user", user, "bank", options.BankKey, "amount", inv.Number("amount"), "content", memo);
        await t.CommitAsync(ct);
        return new JsonObject { ["id"] = id, ["amount"] = inv.Number("amount"), ["content"] = memo, ["code"] = inv.Text("code"), ["stale"] = stale };
    }

    public async Task SaveCheckoutAsync(Guid id, string requestId, Pay2SCheckout checkout, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await Execute(c, null, """
            update gateway_orders set state='ready',provider_id=@request,content=@content,pay_url=@pay,qr_url=@qr,qr_image=@image,
              bank_code=@bank,account_number=@account,account_name=@name,expires_at=null,updated_at=now()
            where id=@id and state='creating'
            """, ct, "id", id, "request", "pay2s:" + requestId, "content", checkout.OrderInfo, "pay", checkout.PayUrl, "qr", checkout.QrUrl,
            "image", checkout.QrImage, "bank", checkout.BankCode, "account", checkout.AccountNumber, "name", checkout.AccountName);
    }

    public async Task FailedAsync(Guid id, bool uncertain, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await Execute(c, null, "update gateway_orders set state=@state,updated_at=now() where id=@id and state='creating'", ct,
            "id", id, "state", uncertain ? "unknown" : "failed");
    }

    /// <summary>Đơn cũ đã hủy bên Pay2S (số dư đổi nên tạo đơn mới) thì thôi hiển thị.</summary>
    public async Task CancelledAsync(Guid id, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await Execute(c, null, "update gateway_orders set state='cancelled',updated_at=now() where id=@id and provider='pay2s' and state='ready'", ct, "id", id);
    }

    // event_key là khóa bền vững chống thu trùng: IPN gửi lại giống hệt trả 2xx, khác dữ liệu bị từ chối.
    public async Task<bool> AcceptAsync(Pay2SNotification n, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        await Execute(c, t, "set local lock_timeout='2s'; set local statement_timeout='3s'", ct);
        await Execute(c, t, """
            insert into gateway_events(event_key,provider,bank_key,amount,content,reference_code,transaction_date,body_hash,order_ref,result_code,order_id)
            values(@key,'pay2s',@partner,@amount,@content,@reference,@date,@hash,@ref,@result,
              (select id from gateway_orders where provider='pay2s' and id=@order))
            on conflict(event_key) do nothing
            """, ct, "order", Guid.TryParseExact(n.OrderRef, "N", out var order) ? order : (Guid?)null, "key", n.EventKey, "partner", n.PartnerCode, "amount", n.Amount, "content", n.OrderInfo, "reference", n.TransId,
            "date", n.ResponseTime, "hash", n.BodyHash, "ref", n.OrderRef, "result", n.ResultCode);
        var same = await Scalar(c, t, """
            select 'yes' from gateway_events where event_key=@key and provider='pay2s' and bank_key=@partner and amount=@amount
              and order_ref=@ref and result_code=@result and reference_code=@reference
            """, ct, "key", n.EventKey, "partner", n.PartnerCode, "amount", n.Amount, "ref", n.OrderRef, "result", n.ResultCode, "reference", n.TransId);
        await t.CommitAsync(ct);
        return same is not null;
    }

    // Worker khóa một dòng inbox. Ghi payment, thông báo và đánh dấu processed cùng COMMIT: crash không thu hai lần.
    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        await Execute(c, t, "set local lock_timeout='2s'; set local statement_timeout='5s'", ct);
        var json = await Scalar(c, t, "select to_jsonb(e)::text from gateway_events e where state='pending' and next_attempt_at<=now() order by received_at for update skip locked limit 1", ct);
        if (json is null)
            return false;
        var e = JsonNode.Parse(json)!.AsObject();
        var key = e.Text("event_key")!;
        var admin = Guid.Empty;
        try
        {
            var result = (int)e.Number("result_code", -1);
            var orderId = Guid.TryParse(e.Text("order_id"), out var o) ? o : (Guid?)null;
            if (e.Text("provider") != Provider)
                await Finish("review", "legacy_unprocessed", null, null);
            else if (result == 2)
            {
                // Pay2S báo đơn đã hủy/hết hạn: thôi hiển thị QR, lần mở trang sau tạo đơn mới.
                if (orderId is not null)
                    await Execute(c, t, "update gateway_orders set state='cancelled',updated_at=now() where id=@id and state='ready'", ct, "id", orderId);
                await Finish("ignored", "order_cancelled", orderId, null);
            }
            else if (result != 0)
                await Finish("ignored", "result_" + result, orderId, null);
            else if (e.Text("bank_key") != options.PartnerCode)
                await Finish("ignored", "different_partner", orderId, null);
            else
            {
                var adminText = await Scalar(c, t, "select id::text from users where role='admin' and is_active", ct);
                if (adminText is null)
                    throw new InvalidOperationException("payment_admin_unavailable");
                admin = Guid.Parse(adminText);
                var orderJson = orderId is null ? null
                    : await Scalar(c, t, "select to_jsonb(r)::text from gateway_orders r where id=@id and provider='pay2s'", ct, "id", orderId);
                if (orderJson is null)
                    await Review("unknown_order", null);
                else
                    await Record(JsonNode.Parse(orderJson)!.AsObject());
            }
            await t.CommitAsync(ct);
            return true;
        }
        catch
        {
            // Một event lỗi không chặn hàng đợi. Rollback sổ thu rồi đặt backoff bằng transaction riêng.
            using var retry = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await t.RollbackAsync(retry.Token);
            await Execute(c, null, """
                update gateway_events set attempts=attempts+1,reason='processing_retry',
                  next_attempt_at=now()+least(60,attempts+1)*interval '5 seconds'
                where event_key=@id and state='pending'
                """, retry.Token, "id", key);
            throw;
        }

        async Task Record(JsonObject r)
        {
            var user = r.Id("user_id");
            var invoice = r.Id("invoice_id");
            // Cùng thứ tự khóa với guard_payment SQL để tránh deadlock với thao tác quản lý.
            await Execute(c, t, "select lock_customer(@user)", ct, "user", user);
            await Execute(c, t, "select id from invoices where id=@id for update", ct, "id", invoice);
            var inv = await Invoice(c, t, invoice, user, ct);
            var existing = await Scalar(c, t, """
                select to_jsonb(p)::text from payments p where kind in ('receipt','deposit_receipt') and method='bank_transfer'
                  and status<>'rejected' and lower(btrim(external_reference))=lower(btrim(@reference)) for update
                """, ct, "reference", e.Text("reference_code"));
            var old = existing is null ? null : JsonNode.Parse(existing)!.AsObject();
            if (old is not null)
            {
                // Phiếu thu đã được admin ghi trước khi IPN đến: liên kết, không ghi thu lần hai.
                var allocation = old["allocations"]?.AsArray();
                var linked = await Scalar(c, t, "select 'yes' from gateway_events where payment_id=@id and event_key<>@key", ct, "id", old.Id("id"), "key", key) is not null;
                if (!linked && old.Text("status") == "confirmed" && old.Text("kind") == "receipt" && old.Id("user_id") == user
                    && old.Number("amount") == e.Number("amount") && allocation?.Count == 1
                    && allocation[0].Text("invoiceId") == invoice.ToString() && allocation[0].Number("amount") == e.Number("amount"))
                    await Finish("processed", "already_recorded", r.Id("id"), old.Id("id"));
                else
                    await Review("bank_reference_in_use", r);
            }
            else if (e.Number("amount") != r.Number("amount"))
                await Review("amount_mismatch", r);
            else if (inv.Text("status") != "issued" || inv.Number("amount") != e.Number("amount"))
                await Review("invoice_balance_changed", r);
            else
            {
                await Execute(c, t, "select set_config('smartrent.user_id',@actor,true)", ct, "actor", admin.ToString());
                var payment = await PaymentLedger.Append(c, t, admin, user, inv.Id("contractId"), invoice, "receipt", e.Number("amount"),
                    "bank_transfer", e.Text("reference_code"), new JsonArray(new JsonObject { ["invoiceId"] = invoice, ["amount"] = e.Number("amount") }),
                    null, null, "Tự động Pay2S; transId=" + e.Text("reference_code") + "; orderId=" + e.Text("order_ref"),
                    DateTimeOffset.Parse(e.Text("transaction_date")!), true, "pay2s:" + key, e.Text("body_hash")!, ct);
                await Finish("processed", null, r.Id("id"), payment.Id("id"));
                await Execute(c, t, "update gateway_orders set state='paid',updated_at=now() where id=@id", ct, "id", r.Id("id"));
                await Notify(user, "Đã thanh toán hóa đơn", "Ngân hàng đã xác nhận khoản thanh toán cho hóa đơn " + inv.Text("code") + ".", "/invoices/" + invoice);
            }
        }
        Task<int> Finish(string state, string? reason, Guid? order, Guid? payment) => Execute(c, t,
            "update gateway_events set state=@state,reason=@reason,order_id=coalesce(@order,order_id),payment_id=@payment,processed_at=now() where event_key=@id", ct,
            "state", state, "reason", reason, "order", order, "payment", payment, "id", key);
        async Task Review(string reason, JsonObject? order)
        {
            await Finish("review", reason, order?.Id("id"), null);
            await Notify(admin, "Khoản Pay2S cần đối chiếu", "Có khoản thanh toán chưa thể tự phân bổ vào hóa đơn. Xem đối soát chuyển khoản.", "/admin/invoices?paymentReview=1");
        }
        Task<int> Notify(Guid recipient, string title, string body, string url) => Execute(c, t, """
            insert into notifications(recipient_id,event_key,title,body,url) values(@user,@event,@title,@body,@url)
            on conflict(recipient_id,event_key) do nothing
            """, ct, "user", recipient, "event", "pay2s:" + key, "title", title, "body", body, "url", url);
    }
}
