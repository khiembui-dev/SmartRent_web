using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SmartRent.Api.Common;
using static SmartRent.Api.Common.BusinessData;

namespace SmartRent.Api.Features.Pay2S;

// Đối soát ngoại lệ của thanh toán tự động Pay2S. Dùng sổ thu hiện có,
// không có nút ép hóa đơn thành "đã thanh toán".
[ApiController, Authorize(Roles = "admin"), Route("api/v1/admin/payment-events")]
public sealed class AdminPaymentEventsController(NpgsqlDataSource db) : BusinessController(db)
{
    [HttpGet]
    public Task<IActionResult> Events(int page = 1, CancellationToken ct = default) => Run(true, async (c, t, a) =>
        Page(await Rows(c, t, """
            select jsonb_build_object('eventKey',e.event_key,'provider',e.provider,'amount',e.amount,'content',e.content,
              'referenceCode',e.reference_code,'orderRef',e.order_ref,'resultCode',e.result_code,'receivedAt',e.received_at,
              'state',e.state,'reason',e.reason,'attempts',e.attempts,'invoiceId',r.invoice_id,'invoiceCode',i.code)::text
            from gateway_events e left join gateway_orders r on r.id=e.order_id left join invoices i on i.id=r.invoice_id
            where e.state in ('review','pending') order by e.received_at desc
            """, ct), page, 25), ct);

    [HttpPost("{eventKey}/retry")]
    public Task<IActionResult> Retry(string eventKey, CancellationToken ct) => Run(true, async (c, t, a) =>
    {
        await Row(c, t, "select to_jsonb(e)::text from gateway_events e where event_key=@id for update", ct, "id", eventKey);
        await Execute(c, t, "update gateway_events set state='pending',next_attempt_at=now(),processed_at=null where event_key=@id and state in ('pending','review')", ct, "id", eventKey);
        return new { accepted = true };
    }, ct);

    // Không tự phân bổ được: sau khi tạo phiếu thu thủ công (mã giao dịch = mã Pay2S), admin liên kết đúng phiếu thu đã xác nhận.
    [HttpPost("{eventKey}/reconcile")]
    public Task<IActionResult> Reconcile(string eventKey, JsonElement body, CancellationToken ct) => Run(true, async (c, t, a) =>
    {
        var b = Object(body); var payment = b.Id("paymentId");
        var e = await Row(c, t, "select to_jsonb(e)::text from gateway_events e where event_key=@id for update", ct, "id", eventKey);
        if (e.Text("state") == "processed")
        {
            if (e.Text("payment_id") != payment.ToString()) throw new LeaseHttpException(409, "reconciliation_conflict", "Giao dịch đã liên kết với phiếu thu khác.");
            return new { reconciled = true };
        }
        if (e.Text("state") != "review") throw new LeaseHttpException(409, "event_not_review", "Khoản này chưa ở trạng thái cần đối chiếu.");
        var valid = await Scalar(c, t, """
            select id::text from payments p where id=@id and status='confirmed' and kind='receipt' and method='bank_transfer'
              and amount=@amount and lower(btrim(external_reference))=lower(btrim(@reference))
              and not exists(select 1 from gateway_events x where x.payment_id=p.id and x.event_key<>@key)
            """, ct, "id", payment, "amount", e.Number("amount"), "reference", e.Text("reference_code"), "key", eventKey);
        if (valid is null) throw Invalid("Phiếu thu phải đã xác nhận, cùng số tiền và mã giao dịch.");
        await Execute(c, t, "update gateway_events set state='processed',reason=@reason,payment_id=@payment,processed_at=now() where event_key=@id", ct,
            "reason", "admin_reconciled:" + a, "payment", payment, "id", eventKey);
        return new { reconciled = true };
    }, ct);

    // Khoản không thuộc hóa đơn nào trên website. Admin loại khỏi hàng chờ sau khi kiểm tra, có ghi lý do.
    [HttpPost("{eventKey}/ignore")]
    public Task<IActionResult> Ignore(string eventKey, JsonElement body, CancellationToken ct) => Run(true, async (c, t, a) =>
    {
        var reason = Object(body).Text("reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) throw Invalid("Nhập lý do đối soát tối đa 500 ký tự.");
        var e = await Row(c, t, "select to_jsonb(e)::text from gateway_events e where event_key=@id for update", ct, "id", eventKey);
        if (e.Text("state") == "ignored") return new { ignored = true };
        if (e.Text("state") != "review") throw new LeaseHttpException(409, "event_not_review", "Chỉ bỏ qua khoản đang cần đối chiếu.");
        await Execute(c, t, "update gateway_events set state='ignored',reason=@reason,processed_at=now() where event_key=@id", ct,
            "reason", "admin_ignored:" + a + ":" + reason, "id", eventKey);
        return new { ignored = true };
    }, ct);
}
