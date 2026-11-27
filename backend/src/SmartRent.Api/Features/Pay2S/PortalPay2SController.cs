using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartRent.Api.Common;
using static SmartRent.Api.Common.BusinessData;

namespace SmartRent.Api.Features.Pay2S;

// Trang thanh toán của khách: đọc trạng thái và tạo QR Pay2S cho hóa đơn của chính khách.
[ApiController, Authorize(Roles = "user"), Route("api/v1/portal/pay2s")]
public sealed class PortalPay2SController(Pay2SOptions options, Pay2SStore store, IPay2SClient client) : ControllerBase
{
    [HttpGet("invoices/{id:guid}/payment-request")]
    public Task<IActionResult> State(Guid id, CancellationToken ct) => Safe(async user => await store.StateAsync(id, user, ct));

    // Không nhận amount, userId, tài khoản ngân hàng hay URL từ trình duyệt: nguồn là hóa đơn + cấu hình server.
    [HttpPost("invoices/{id:guid}/payment-request")]
    public Task<IActionResult> Create(Guid id, CancellationToken ct) => Safe(async user =>
    {
        if (!options.Ready) throw new LeaseHttpException(503, "payment_unavailable", "Chủ trọ chưa bật thanh toán tự động. Vui lòng liên hệ chủ trọ.");
        var reserved = await store.ReserveAsync(id, user, ct);
        if (reserved is not null)
        {
            // Client đóng tab không hủy thao tác đã gửi tới Pay2S; vẫn cố lưu kết quả để lần mở sau dùng lại.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var order = reserved.Id("id");
            var requestId = Guid.NewGuid().ToString("N");
            try
            {
                var checkout = await client.CreateAsync(new Pay2SOrder(order.ToString("N"), requestId, (long)reserved.Number("amount"),
                    reserved.Text("content")!, options.ReturnUrl(id)), deadline.Token);
                await store.SaveCheckoutAsync(order, requestId, checkout, deadline.Token);
            }
            catch (Pay2SException e)
            {
                using var save = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await store.FailedAsync(order, e.Uncertain, save.Token);
                throw;
            }
            // Số dư đã đổi: hủy đơn cũ bên Pay2S để khách không trả theo QR cũ. Lỗi hủy không chặn QR mới;
            // nếu khách vẫn trả đơn cũ, IPN khác số dư sẽ vào hàng đối soát.
            foreach (var stale in reserved["stale"]?.AsArray() ?? [])
            {
                if (Guid.TryParse(stale?.GetValue<string>(), out var old) && await client.CancelAsync(old.ToString("N"), deadline.Token))
                    await store.CancelledAsync(old, deadline.Token);
            }
        }
        return await store.StateAsync(id, user, ct);
    });

    private async Task<IActionResult> Safe(Func<Guid, Task<JsonObject>> action)
    {
        Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var user)) return Unauthorized();
        try { return Ok(await action(user)); }
        catch (LeaseHttpException e) { return StatusCode(e.Status, new { code = e.Code, detail = e.Message }); }
        catch (Pay2SException e) { return StatusCode(502, new { code = e.Code, detail = e.Message }); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or TimeoutException or OperationCanceledException)
        { return StatusCode(503, new { code = "payment_retry", detail = "Chưa kết nối được dịch vụ thanh toán. Vui lòng kiểm tra lại sau." }); }
    }
}
