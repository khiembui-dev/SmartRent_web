using System.Text.RegularExpressions;

namespace SmartRent.Api.Features.Pay2S;

// Cấu hình cổng thanh toán Pay2S (Collection Link V1), đọc từ mục "Pay2S":
// - máy local: .NET User Secrets (backend/configure-pay2s-local.ps1), bật bằng backend/start-pay2s-local.ps1;
// - server: appsettings.Production.json do deploy/tools/prepare_server_config.py tạo ngoài Git.
// Không đặt khóa trong appsettings.json, .env hay biến VITE_* (repo công khai).
public sealed class Pay2SOptions
{
    public const string Section = "Pay2S";
    public const string IpnPath = "/api/v1/pay2s/ipn";

    public bool Enabled { get; set; }
    public string PartnerCode { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    /// <summary>Mã ngân hàng theo danh mục Pay2S, ví dụ MBB (MB Bank), VCB, TCB, ACB.</summary>
    public string BankId { get; set; } = "MBB";
    /// <summary>Số tài khoản nhận tiền đã liên kết trong mục Ngân hàng của Pay2S.</summary>
    public string AccountNumber { get; set; } = "";
    /// <summary>URL HTTPS công khai Pay2S gọi về khi đơn hoàn tất, đường dẫn phải là /api/v1/pay2s/ipn.</summary>
    public string IpnUrl { get; set; } = "";
    /// <summary>Gốc website HTTPS để Pay2S đưa khách quay lại (redirectUrl; Pay2S từ chối HTTP). Trống thì lấy gốc của IpnUrl.</summary>
    public string ReturnBaseUrl { get; set; } = "";
    public string ApiBaseUrl { get; set; } = "https://payment.pay2s.vn";
    public string PartnerName { get; set; } = "SmartRent";
    /// <summary>Cho phép khóa môi trường thử nghiệm (Pay2S trả isDemo=true). Production để false.</summary>
    public bool Sandbox { get; set; }
    /// <summary>Cổng riêng cho tunnel local: chỉ nhận POST IPN, chặn mọi route khác. 0 = không dùng.</summary>
    public int IpnListenerPort { get; set; }
    /// <summary>Chỉ local: frontend HTTP (ví dụ http://localhost:5174). Khi khách được Pay2S đưa về /invoices/{id}/pay qua tunnel,
    /// cổng IPN chuyển tiếp sang địa chỉ này. Trống = không chuyển tiếp.</summary>
    public string IpnListenerReturnTo { get; set; } = "";

    public bool Ready => Enabled
        && Filled(PartnerCode, 64) && Filled(AccessKey, 256) && Filled(SecretKey, 256)
        && Regex.IsMatch(BankId, "^[A-Z0-9]{2,20}$") && Regex.IsMatch(AccountNumber, "^[A-Za-z0-9]{4,40}$")
        && SafeUrl(IpnUrl, httpsOnly: true, requiredPath: IpnPath)
        && SafeUrl(EffectiveReturnBase, httpsOnly: true, requiredPath: null)
        && Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out var api) && api.Scheme == "https" && IsPay2SHost(api.Host);

    /// <summary>Tài khoản nhận tiền + nơi nhận IPN. Đổi đối tác/ngân hàng/số tài khoản hoặc tên miền IPN (tunnel local đổi mỗi
    /// lần chạy) thì không dùng lại QR cũ: đơn cũ sẽ báo kết quả về địa chỉ không còn nhận, nên tạo đơn mới và hủy đơn cũ.</summary>
    public string BankKey => PartnerCode + ":" + BankId + ":" + AccountNumber
        + "@" + (Uri.TryCreate(IpnUrl, UriKind.Absolute, out var ipn) ? ipn.Host : "");

    public string EffectiveReturnBase => !string.IsNullOrWhiteSpace(ReturnBaseUrl)
        ? ReturnBaseUrl.TrimEnd('/')
        : Uri.TryCreate(IpnUrl, UriKind.Absolute, out var ipn) ? ipn.GetLeftPart(UriPartial.Authority) : "";

    public string ReturnUrl(Guid invoice) => EffectiveReturnBase + "/invoices/" + invoice + "/pay";

    public static bool IsPay2SHost(string host) =>
        host.Equals("pay2s.vn", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".pay2s.vn", StringComparison.OrdinalIgnoreCase);

    private static bool Filled(string value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && value.Trim() == value;

    private static bool SafeUrl(string value, bool httpsOnly, string? requiredPath) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == "https" || (!httpsOnly && uri.Scheme == "http"))
        && uri.UserInfo == "" && uri.Query == "" && uri.Fragment == ""
        && (requiredPath is null || uri.AbsolutePath == requiredPath);
}
