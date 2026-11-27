using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SmartRent.Api.Features.Pay2S;

// IPN: Pay2S gọi máy chủ khi đơn hoàn tất (resultCode 0) hoặc bị hủy (2). Trạng thái cuối chỉ lấy từ đây,
// không tin redirectUrl hay nút "đã chuyển tiền" trên trình duyệt.
// Pay2S chờ tối đa 10 giây, cần HTTP 200 + {"success": true}; lỗi thì gửi lại sau 5s, 15s, 60s, 300s.
[ApiController, AllowAnonymous, Route("api/v1/pay2s")]
public sealed class Pay2SIpnController(Pay2SOptions options, Pay2SStore store) : ControllerBase
{
    private const int MaxBody = 65536;

    [HttpPost("ipn"), RequestSizeLimit(MaxBody)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (!options.Ready) return StatusCode(503, new { success = false, code = "payment_unavailable" });
        if (!Request.IsHttps) return BadRequest(new { success = false, code = "https_required" });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            using var raw = new MemoryStream();
            var buffer = new byte[8192]; int count;
            while ((count = await Request.Body.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (raw.Length + count > MaxBody) return StatusCode(413, new { success = false });
                raw.Write(buffer, 0, count);
            }
            var bytes = raw.ToArray();
            var fields = Pay2SIpn.Fields(bytes);
            // Chữ ký dựng lại từ đúng giá trị nhận được + accessKey của server, so hằng thời gian.
            if (!Pay2SIpn.Verify(fields, options.AccessKey, options.SecretKey))
                return Unauthorized(new { success = false, code = "invalid_signature" });
            var notification = Pay2SIpn.Parse(fields, bytes);
            // Chỉ ACK sau COMMIT inbox. Worker ghi sổ độc lập, không gọi API ngoài trong request IPN.
            if (!await store.AcceptAsync(notification, deadline.Token))
                return Conflict(new { success = false, code = "notification_conflict" });
            return Ok(new { success = true });
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or OverflowException)
        { return BadRequest(new { success = false, code = "invalid_notification" }); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or OperationCanceledException or TimeoutException or IOException)
        { return StatusCode(503, new { success = false, code = "ipn_retry" }); }
    }
}
