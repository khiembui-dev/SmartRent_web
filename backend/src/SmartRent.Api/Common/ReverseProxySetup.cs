using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace SmartRent.Api.Common;

// Production chạy sau Caddy. Chỉ tin X-Forwarded-For/Proto từ proxy khai báo trong ReverseProxy:TrustedProxies
// (biến môi trường ReverseProxy__TrustedProxies), không tin header do client bất kỳ gửi.
// Rate limit (theo IP) và kiểm tra HTTPS của IPN Pay2S dựa vào kết quả của bước này nên phải chạy trước chúng.
public static class ReverseProxySetup
{
    public static void AddReverseProxy(WebApplicationBuilder builder)
    {
        var proxies = TrustedProxies(builder.Configuration);
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
            o.ForwardLimit = 1;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            foreach (var address in proxies) o.KnownProxies.Add(address);
        });
    }

    public static void UseReverseProxy(WebApplication app)
    {
        if (TrustedProxies(app.Configuration).Count > 0) app.UseForwardedHeaders();
    }

    private static List<IPAddress> TrustedProxies(IConfiguration configuration) =>
        (configuration["ReverseProxy:TrustedProxies"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(IPAddress.Parse)
            .ToList();
}
