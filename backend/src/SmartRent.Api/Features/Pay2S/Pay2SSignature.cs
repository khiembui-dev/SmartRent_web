using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmartRent.Api.Features.Pay2S;

// Chữ ký theo tài liệu Pay2S: HMAC-SHA256(secretKey, chuỗi "key=value" nối bằng "&", đúng thứ tự, không URL-encode),
// kết quả hex chữ thường 64 ký tự. bankAccounts trong chuỗi ký là chữ "Array", không phải JSON.
public static class Pay2SSignature
{
    public static string Sign(string secret, string raw) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();

    /// <summary>Tạo đơn (Collection Link V1).</summary>
    public static string CreateRaw(string accessKey, long amount, string ipnUrl, string orderId, string orderInfo,
        string partnerCode, string redirectUrl, string requestId, string requestType) =>
        "accessKey=" + accessKey + "&amount=" + amount.ToString(CultureInfo.InvariantCulture) + "&bankAccounts=Array"
        + "&ipnUrl=" + ipnUrl + "&orderId=" + orderId + "&orderInfo=" + orderInfo + "&partnerCode=" + partnerCode
        + "&redirectUrl=" + redirectUrl + "&requestId=" + requestId + "&requestType=" + requestType;

    /// <summary>Hủy đơn đang chờ.</summary>
    public static string CancelRaw(string accessKey, string orderId, string partnerCode, string requestId) =>
        "accessKey=" + accessKey + "&orderId=" + orderId + "&partnerCode=" + partnerCode + "&requestId=" + requestId + "&requestType=cancel";

    /// <summary>So chữ ký hằng thời gian; chỉ nhận đúng 64 ký tự hex.</summary>
    public static bool Verify(string secret, string raw, string? signature)
    {
        if (string.IsNullOrEmpty(secret) || signature is null || signature.Length != 64) return false;
        byte[] received;
        try { received = Convert.FromHexString(signature); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(raw));
        return CryptographicOperations.FixedTimeEquals(expected, received);
    }
}

/// <summary>Kết quả thanh toán Pay2S gửi về ipnUrl, đã xác minh m2signature.</summary>
public sealed record Pay2SNotification(string EventKey, string OrderRef, string PartnerCode, decimal Amount, int ResultCode,
    string Message, string OrderInfo, string TransId, DateTimeOffset ResponseTime, string BodyHash);

public static class Pay2SIpn
{
    // Thứ tự khóa của chuỗi ký m2signature theo tài liệu IPN. accessKey lấy từ cấu hình server, không lấy từ body.
    private static readonly string[] SignedKeys =
        ["amount", "extraData", "message", "orderId", "orderInfo", "orderType", "partnerCode", "payType", "requestId", "responseTime", "resultCode", "transId"];

    /// <summary>Đọc các trường dạng chuỗi đúng như Pay2S gửi (số giữ nguyên văn bản JSON) để ký lại.</summary>
    public static Dictionary<string, string> Fields(byte[] raw)
    {
        using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            fields[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString() ?? "",
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "",
                _ => p.Value.GetRawText()
            };
        }
        return fields;
    }

    public static string SignedRaw(Dictionary<string, string> fields, string accessKey) =>
        "accessKey=" + accessKey + string.Concat(SignedKeys.Select(k => "&" + k + "=" + (fields.TryGetValue(k, out var v) ? v : "")));

    public static bool Verify(Dictionary<string, string> fields, string accessKey, string secretKey) =>
        Pay2SSignature.Verify(secretKey, SignedRaw(fields, accessKey), fields.TryGetValue("m2signature", out var s) ? s : null);

    /// <summary>Chuẩn hóa sau khi đã xác minh chữ ký. Dữ liệu sai định dạng ném JsonException để trả 400.</summary>
    public static Pay2SNotification Parse(Dictionary<string, string> fields, byte[] raw)
    {
        string Get(string key, int max, bool required)
        {
            var value = fields.TryGetValue(key, out var v) ? v.Trim() : "";
            if ((required && value.Length == 0) || value.Length > max) throw new JsonException();
            return value;
        }
        var orderId = Get("orderId", 80, true);
        var resultCode = int.Parse(Get("resultCode", 9, true), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var transId = Get("transId", 128, resultCode == 0);
        var amountText = Get("amount", 24, true);
        var amount = decimal.Parse(amountText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        if (amount < 0 || amount != decimal.Truncate(amount) || amount > 9999999999999999m || (resultCode == 0 && amount == 0))
            throw new JsonException();
        var time = long.TryParse(Get("responseTime", 20, false), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.UtcNow;
        var key = "P2S-" + (transId.Length > 0 ? transId : orderId) + "-" + resultCode.ToString(CultureInfo.InvariantCulture);
        return new(key, orderId, Get("partnerCode", 64, true), amount, resultCode, Get("message", 200, false),
            Get("orderInfo", 140, false), transId, time, Convert.ToHexString(SHA256.HashData(raw)));
    }
}
