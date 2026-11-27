using System.Net;
using System.Text;
using System.Text.Json;
using SmartRent.Api.Features.Pay2S;

namespace SmartRent.Api.Tests.Pay2S;

// Kiểm tra chữ ký, request/response tạo đơn và IPN của Pay2S bằng HTTP giả; không gọi máy chủ Pay2S.
public class Pay2STests
{
    public static Pay2SOptions Options => new()
    {
        Enabled = true, PartnerCode = "PAY2STEST", AccessKey = "AK", SecretKey = "unit-secret", BankId = "MBB", AccountNumber = "0123456789",
        IpnUrl = "https://example.com/api/v1/pay2s/ipn", ReturnBaseUrl = "https://example.com"
    };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => callback(request); }

    private static Pay2SOrder Order => new("ORDER1", "REQ1", 250000, "HD00000178ABCDEF", "https://example.com/invoices/x/pay");
    private const string QrPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    public static object Success(string orderId = "ORDER1", long amount = 250000, object? extra = null) => new
    {
        partnerCode = "PAY2STEST", requestId = "REQ1", orderId, orderInfo = "HD00000178ABCDEF", amount, message = "Thành công", resultCode = 0,
        qrList = new[] { new { bank_id = "MBB", account_number = "0123456789", account_name = "BUI THE KHIEM", qrCode = QrPng,
            qrUrl = "https://payment.pay2s.vn/quicklink/MBB/0123456789/BUI%20THE%20KHIEM?amount=250000&memo=HD00000178ABCDEF" } },
        payUrl = "https://payment.pay2s.vn/pay/ORDER1", isDemo = false, environment = "production"
    };

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    [Fact(DisplayName = "Pay2S: chuỗi ký tạo đơn đúng thứ tự tài liệu và khớp HMAC tính độc lập")]
    public void CreateSignatureMatchesDocumentedRawString()
    {
        var raw = Pay2SSignature.CreateRaw("AK", 250000, "https://example.com/api/v1/pay2s/ipn", "ORDER1", "HD00000178ABCDEF",
            "PAY2STEST", "https://example.com/invoices/x/pay", "REQ1", "pay2s");
        Assert.Equal("accessKey=AK&amount=250000&bankAccounts=Array&ipnUrl=https://example.com/api/v1/pay2s/ipn&orderId=ORDER1&orderInfo=HD00000178ABCDEF"
            + "&partnerCode=PAY2STEST&redirectUrl=https://example.com/invoices/x/pay&requestId=REQ1&requestType=pay2s", raw);
        // Giá trị tính bằng Python hmac.new(b'unit-secret', raw, sha256).hexdigest().
        Assert.Equal("75ded3f9abb0fd018b2ee8b18c9f2d7c3c940b520e4f8aebad4ae68df0216a08", Pay2SSignature.Sign("unit-secret", raw));
        Assert.Equal("accessKey=AK&orderId=O&partnerCode=P&requestId=R&requestType=cancel", Pay2SSignature.CancelRaw("AK", "O", "P", "R"));
    }

    [Fact(DisplayName = "Pay2S: tạo đơn gửi đúng trường, chữ ký và đọc QR")]
    public async Task CreateSendsSignedOrderAndReadsQr()
    {
        var handler = new Handler(async request =>
        {
            Assert.Equal("https://payment.pay2s.vn/v1/gateway/api/create", request.RequestUri!.ToString());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var b = body.RootElement;
            Assert.Equal(250000, b.GetProperty("amount").GetInt64());
            Assert.Equal("pay2s", b.GetProperty("requestType").GetString());
            Assert.Equal("https://example.com/api/v1/pay2s/ipn", b.GetProperty("ipnUrl").GetString());
            var bank = b.GetProperty("bankAccounts")[0];
            Assert.Equal("MBB", bank.GetProperty("bank_id").GetString()); Assert.Equal("0123456789", bank.GetProperty("account_number").GetString());
            Assert.False(b.TryGetProperty("secretKey", out _));
            Assert.Equal("75ded3f9abb0fd018b2ee8b18c9f2d7c3c940b520e4f8aebad4ae68df0216a08", b.GetProperty("signature").GetString());
            return Json(Success());
        });
        var result = await new Pay2SClient(new HttpClient(handler), Options).CreateAsync(Order, default);
        Assert.Equal("HD00000178ABCDEF", result.OrderInfo);
        Assert.Equal("https://payment.pay2s.vn/pay/ORDER1", result.PayUrl);
        Assert.StartsWith("data:image/png;base64,", result.QrImage);
        Assert.Equal("BUI THE KHIEM", result.AccountName); Assert.Equal("MBB", result.BankCode);
    }

    [Fact(DisplayName = "Pay2S: phản hồi demo bị từ chối khi không bật Sandbox")]
    public async Task DemoResponseNeedsSandboxFlag()
    {
        var demo = JsonSerializer.SerializeToNode(Success())!.AsObject(); demo["isDemo"] = true; demo["environment"] = "demo";
        var client = new Pay2SClient(new HttpClient(new Handler(_ => Task.FromResult(Json(demo)))), Options);
        var error = await Assert.ThrowsAsync<Pay2SException>(() => client.CreateAsync(Order, default));
        Assert.False(error.Uncertain);
        var sandbox = Options; sandbox.Sandbox = true;
        Assert.NotNull(await new Pay2SClient(new HttpClient(new Handler(_ => Task.FromResult(Json(demo)))), sandbox).CreateAsync(Order, default));
    }

    [Theory(DisplayName = "Pay2S: lỗi không lộ thông điệp nhà cung cấp; 5xx coi là chưa chắc")]
    [InlineData(401, false)] [InlineData(409, false)] [InlineData(500, true)]
    public async Task ErrorsAreSafe(int status, bool uncertain)
    {
        var client = new Pay2SClient(new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            { Content = new StringContent("{\"status\":false,\"message\":\"AK unit-secret bank data\"}") }))), Options);
        var error = await Assert.ThrowsAsync<Pay2SException>(() => client.CreateAsync(Order, default));
        Assert.Equal(uncertain, error.Uncertain); Assert.Equal("provider_rejected", error.Code);
        Assert.DoesNotContain("unit-secret", error.ToString()); Assert.Null(error.InnerException);
    }

    [Fact(DisplayName = "Pay2S: resultCode khác 0, sai đơn/số tiền hoặc link lạ không đưa QR cho khách")]
    public async Task InvalidSuccessBodiesAreRejected()
    {
        async Task<Pay2SException> Fail(object body) => await Assert.ThrowsAsync<Pay2SException>(() =>
            new Pay2SClient(new HttpClient(new Handler(_ => Task.FromResult(Json(body)))), Options).CreateAsync(Order, default));
        Assert.False((await Fail(new { resultCode = 99, message = "x" })).Uncertain);
        Assert.True((await Fail(Success(orderId: "OTHER"))).Uncertain);
        Assert.True((await Fail(Success(amount: 1))).Uncertain);
        var phishing = JsonSerializer.SerializeToNode(Success())!.AsObject(); phishing["payUrl"] = "https://evil.example/pay";
        Assert.True((await Fail(phishing)).Uncertain);
        var calls = 0;
        var client = new Pay2SClient(new HttpClient(new Handler(_ => { calls++; throw new HttpRequestException("unit-secret"); })), Options);
        var network = await Assert.ThrowsAsync<Pay2SException>(() => client.CreateAsync(Order, default));
        Assert.True(network.Uncertain); Assert.Equal(1, calls); Assert.DoesNotContain("unit-secret", network.ToString());
    }

    [Fact(DisplayName = "Pay2S: IPN xác minh m2signature theo đúng thứ tự, sửa số tiền là sai chữ ký")]
    public void IpnSignatureIsVerifiedAgainstServerAccessKey()
    {
        var body = IpnBody(Options, "ORDER1", 250000, 0, "T123");
        var fields = Pay2SIpn.Fields(body);
        Assert.Equal("89ad4a4048a5ee76b5e7a6b4e0c4d8c30cdf6717dd9063f4a4f4a3818e859961", fields["m2signature"]);
        Assert.True(Pay2SIpn.Verify(fields, "AK", "unit-secret"));
        Assert.False(Pay2SIpn.Verify(fields, "OTHER-ACCESS", "unit-secret"));
        fields["amount"] = "1";
        Assert.False(Pay2SIpn.Verify(fields, "AK", "unit-secret"));
        var n = Pay2SIpn.Parse(Pay2SIpn.Fields(body), body);
        Assert.Equal("P2S-T123-0", n.EventKey); Assert.Equal(250000, n.Amount); Assert.Equal("ORDER1", n.OrderRef);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1764300000000), n.ResponseTime);
    }

    [Fact(DisplayName = "Pay2S: IPN thành công thiếu transId hoặc số tiền âm bị từ chối")]
    public void IpnParseRejectsMalformedValues()
    {
        var missing = Pay2SIpn.Fields(IpnBody(Options, "ORDER1", 250000, 0, ""));
        Assert.Throws<JsonException>(() => Pay2SIpn.Parse(missing, []));
        var cancelled = Pay2SIpn.Parse(Pay2SIpn.Fields(IpnBody(Options, "ORDER1", 250000, 2, "")), []);
        Assert.Equal("P2S-ORDER1-2", cancelled.EventKey);
        Assert.ThrowsAny<Exception>(() => Pay2SIpn.Parse(Pay2SIpn.Fields(IpnBody(Options, "ORDER1", -5, 0, "T")), []));
    }

    [Fact(DisplayName = "Pay2S: nội dung chuyển khoản là mã hóa đơn + hậu tố, 10-32 chữ số/chữ cái")]
    public void MemoFollowsPay2SRules()
    {
        var memo = Pay2SStore.NewMemo("HD-00000178");
        Assert.Matches("^HD00000178[A-Z2-9]{6}$", memo);
        Assert.NotEqual(memo, Pay2SStore.NewMemo("HD-00000178"));
        Assert.Matches("^HD1[A-Z2-9]{7}$", Pay2SStore.NewMemo("HD-1"));
        Assert.InRange(Pay2SStore.NewMemo(new string('A', 24)).Length, 10, 32);
    }

    [Fact(DisplayName = "Pay2S: chỉ sẵn sàng khi đủ khóa, IPN HTTPS đúng đường dẫn và tài khoản hợp lệ")]
    public void ReadyNeedsCompleteSafeConfiguration()
    {
        Assert.True(Options.Ready);
        Assert.Equal("https://example.com/invoices/" + Guid.Empty + "/pay", Options.ReturnUrl(Guid.Empty));
        var o = Options; o.IpnUrl = "http://example.com/api/v1/pay2s/ipn"; Assert.False(o.Ready);
        o = Options; o.IpnUrl = "https://example.com/other"; Assert.False(o.Ready);
        o = Options; o.SecretKey = ""; Assert.False(o.Ready);
        o = Options; o.BankId = "mb bank"; Assert.False(o.Ready);
        o = Options; o.ApiBaseUrl = "https://evil.example"; Assert.False(o.Ready);
        o = Options; o.ReturnBaseUrl = ""; Assert.True(o.Ready); Assert.Equal("https://example.com", o.EffectiveReturnBase);
        // Pay2S trả 400 "redirectUrl phải sử dụng HTTPS": cấu hình HTTP không được coi là sẵn sàng.
        o = Options; o.ReturnBaseUrl = "http://localhost:5174"; Assert.False(o.Ready);
    }

    /// <summary>Body IPN như Pay2S gửi, ký bằng secret của options (dùng chung cho test tích hợp).</summary>
    public static byte[] IpnBody(Pay2SOptions o, string orderId, long amount, int resultCode, string transId, string partner = "PAY2STEST")
    {
        var values = new Dictionary<string, string>
        {
            ["amount"] = amount.ToString(), ["extraData"] = "", ["message"] = resultCode == 0 ? "Paymentsuccessful" : "Paymentcancelled",
            ["orderId"] = orderId, ["orderInfo"] = "HD00000178ABCDEF", ["orderType"] = "pay2s", ["partnerCode"] = partner, ["payType"] = "qr",
            ["requestId"] = "INV9", ["responseTime"] = "1764300000000", ["resultCode"] = resultCode.ToString(), ["transId"] = transId
        };
        var raw = "accessKey=" + o.AccessKey + string.Concat(values.Select(v => "&" + v.Key + "=" + v.Value));
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            accessKey = o.AccessKey, amount, extraData = "", message = values["message"], orderId, orderInfo = values["orderInfo"], orderType = "pay2s",
            partnerCode = partner, payType = "qr", requestId = "INV9", requestTrace = "REQ1", responseTime = 1764300000000, resultCode, transId,
            m2signature = Pay2SSignature.Sign(o.SecretKey, raw)
        });
    }
}
