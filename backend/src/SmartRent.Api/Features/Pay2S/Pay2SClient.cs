using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartRent.Api.Features.Pay2S;

/// <summary>Đơn gửi sang Pay2S. OrderId/RequestId do server sinh, số tiền lấy từ số dư hóa đơn.</summary>
public sealed record Pay2SOrder(string OrderId, string RequestId, long Amount, string OrderInfo, string RedirectUrl);

/// <summary>QR và thông tin chuyển khoản Pay2S trả về.</summary>
public sealed record Pay2SCheckout(string OrderInfo, string PayUrl, string? QrUrl, string? QrImage,
    string BankCode, string AccountNumber, string AccountName);

public interface IPay2SClient
{
    Task<Pay2SCheckout> CreateAsync(Pay2SOrder order, CancellationToken ct);
    /// <summary>Hủy đơn đang chờ. true khi Pay2S xác nhận đã hủy; lỗi mạng/409 trả false (đơn có thể đã được trả).</summary>
    Task<bool> CancelAsync(string orderId, CancellationToken ct);
}

// Lỗi cố định: không mang response thô/inner exception có thể chứa khóa hoặc dữ liệu ngân hàng.
public sealed class Pay2SException(string code, string message, bool uncertain = false) : Exception(message)
{
    public string Code { get; } = code;
    /// <summary>Có thể Pay2S đã tạo đơn dù client không nhận được phản hồi hợp lệ.</summary>
    public bool Uncertain { get; } = uncertain;
}

public sealed partial class Pay2SClient(HttpClient http, Pay2SOptions options) : IPay2SClient
{
    [GeneratedRegex("^[A-Za-z0-9]{1,140}$")]
    private static partial Regex MemoPattern();

    public async Task<Pay2SCheckout> CreateAsync(Pay2SOrder order, CancellationToken ct)
    {
        if (!options.Ready) throw new Pay2SException("payment_unavailable", "Thanh toán tự động chưa được cấu hình.");
        if (order.Amount < 1 || order.Amount > 10_000_000_000)
            throw new Pay2SException("invalid_amount", "Số tiền thanh toán không hợp lệ.");
        const string requestType = "pay2s";
        var signature = Pay2SSignature.Sign(options.SecretKey, Pay2SSignature.CreateRaw(options.AccessKey, order.Amount, options.IpnUrl,
            order.OrderId, order.OrderInfo, options.PartnerCode, order.RedirectUrl, order.RequestId, requestType));
        using var request = new HttpRequestMessage(HttpMethod.Post, options.ApiBaseUrl.TrimEnd('/') + "/v1/gateway/api/create")
        {
            Content = JsonContent.Create(new
            {
                accessKey = options.AccessKey, partnerCode = options.PartnerCode, partnerName = options.PartnerName,
                requestId = order.RequestId, amount = order.Amount, orderId = order.OrderId, orderInfo = order.OrderInfo,
                bankAccounts = new[] { new { account_number = options.AccountNumber, bank_id = options.BankId } },
                redirectUrl = order.RedirectUrl, ipnUrl = options.IpnUrl, requestType, signature
            })
        };
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            // Giới hạn body; không log hay trả message của dịch vụ ngoài.
            await response.Content.LoadIntoBufferAsync(1_048_576, ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new Pay2SException("provider_rejected", status is 401 or 403
                    ? "Dịch vụ thanh toán chưa xác thực được. Vui lòng liên hệ chủ trọ."
                    : "Dịch vụ thanh toán chưa tạo được mã QR. Vui lòng thử lại sau.", status >= 500 || status == 408);
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var d = json.RootElement;
            if (Text(d, "resultCode") != "0")
                throw new Pay2SException("provider_rejected", "Dịch vụ thanh toán chưa tạo được mã QR. Vui lòng thử lại sau.");
            if (!options.Sandbox && (Text(d, "isDemo") == "true" || Text(d, "environment") == "demo"))
                throw new Pay2SException("provider_rejected", "Khóa Pay2S đang ở môi trường thử nghiệm. Vui lòng liên hệ chủ trọ.");
            // Pay2S phải trả đúng đơn và số tiền đã gửi; khác thì không đưa QR cho khách.
            if (Text(d, "orderId") != order.OrderId || Text(d, "amount") is not { } amount
                || !long.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var returned) || returned != order.Amount)
                throw new JsonException();
            var bank = d.GetProperty("qrList").EnumerateArray()
                .OrderByDescending(x => Text(x, "account_number") == options.AccountNumber).First();
            var payUrl = Text(d, "payUrl");
            var qrUrl = Text(bank, "qrUrl");
            var qrImage = DataImage(Text(bank, "qrCode"));
            if (!SafeUrl(payUrl)) throw new JsonException();
            if (!SafeUrl(qrUrl)) qrUrl = null;
            if (qrUrl is null && qrImage is null) throw new JsonException();
            var memo = Text(d, "orderInfo");
            memo = memo is not null && MemoPattern().IsMatch(memo) ? memo : order.OrderInfo;
            return new(memo, payUrl!, qrUrl, qrImage, Text(bank, "bank_id") ?? options.BankId,
                Text(bank, "account_number") ?? options.AccountNumber, Text(bank, "account_name") ?? "");
        }
        catch (Pay2SException) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or
                                       KeyNotFoundException or FormatException or InvalidOperationException)
        {
            // Timeout có thể xảy ra SAU khi Pay2S tạo đơn. Không tự retry POST.
            throw new Pay2SException("provider_unavailable", "Chưa nhận được phản hồi thanh toán hợp lệ. Hãy đợi một phút rồi thử lại.", true);
        }
    }

    public async Task<bool> CancelAsync(string orderId, CancellationToken ct)
    {
        if (!options.Ready) return false;
        var requestId = Guid.NewGuid().ToString("N");
        var signature = Pay2SSignature.Sign(options.SecretKey, Pay2SSignature.CancelRaw(options.AccessKey, orderId, options.PartnerCode, requestId));
        using var request = new HttpRequestMessage(HttpMethod.Post, options.ApiBaseUrl.TrimEnd('/') + "/v1/gateway/api/cancel")
        {
            Content = JsonContent.Create(new
            {
                accessKey = options.AccessKey, partnerCode = options.PartnerCode, orderId, requestId, requestType = "cancel", signature
            })
        };
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await response.Content.LoadIntoBufferAsync(65_536, ct);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return Text(json.RootElement, "resultCode") == "0" || Text(json.RootElement, "status") == "cancelled";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static bool SafeUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo == "" && Pay2SOptions.IsPay2SHost(uri.Host);

    // Ảnh QR: nhận data URI ảnh hoặc base64 PNG thuần; chặn SVG (có thể chứa script) và dữ liệu quá lớn.
    private static string? DataImage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 400_000) return null;
        var prefix = value.StartsWith("data:image/png;base64,", StringComparison.Ordinal) ? "data:image/png;base64,"
            : value.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ? "data:image/jpeg;base64,"
            : value.StartsWith("data:image/webp;base64,", StringComparison.Ordinal) ? "data:image/webp;base64,"
            : value.StartsWith("iVBORw0KGgo", StringComparison.Ordinal) ? "" : null;
        if (prefix is null) return null;
        var data = value[prefix.Length..];
        Span<byte> probe = stackalloc byte[3];
        if (!Convert.TryFromBase64String(data.Length >= 4 ? data[..4] : data, probe, out _)) return null;
        return (prefix.Length == 0 ? "data:image/png;base64," : prefix) + data;
    }
}
