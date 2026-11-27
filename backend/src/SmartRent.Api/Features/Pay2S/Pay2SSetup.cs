namespace SmartRent.Api.Features.Pay2S;

public static partial class Pay2SSetup
{
    [System.Text.RegularExpressions.GeneratedRegex("^/invoices/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/pay$")]
    private static partial System.Text.RegularExpressions.Regex ReturnPath();

    public static void AddPay2S(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection(Pay2SOptions.Section).Get<Pay2SOptions>() ?? new Pay2SOptions());
        services.AddSingleton<Pay2SStore>();
        services.AddHttpClient<IPay2SClient, Pay2SClient>(http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers(); // Không log request/response có khóa và chữ ký.
        services.AddHostedService<Pay2SWorker>();
    }

    // Cổng dành riêng cho tunnel local (start-pay2s-local.ps1): chỉ nhận POST IPN đúng đường dẫn, không query.
    // Trang admin, API dữ liệu và health dev không bị lộ ra Internet qua tunnel.
    // Pay2S bắt redirectUrl HTTPS nên ở local redirectUrl là tunnel; GET /invoices/{id}/pay được chuyển tiếp về frontend local.
    public static void UseIpnListener(WebApplication app)
    {
        var options = app.Services.GetRequiredService<Pay2SOptions>();
        var port = options.IpnListenerPort;
        if (port == 0) return;
        if (port is < 1024 or > 65535)
            throw new InvalidOperationException("Pay2S:IpnListenerPort must be a port between 1024 and 65535.");
        var returnTo = Uri.TryCreate(options.IpnListenerReturnTo, UriKind.Absolute, out var target) && target.IsLoopback
            ? target.GetLeftPart(UriPartial.Authority) : null;
        app.Use(async (context, next) =>
        {
            if (context.Connection.LocalPort == port && returnTo is not null && HttpMethods.IsGet(context.Request.Method)
                && ReturnPath().IsMatch(context.Request.Path.Value ?? ""))
            {
                context.Response.Redirect(returnTo + context.Request.Path.Value);
                return;
            }
            if (context.Connection.LocalPort == port &&
                (!HttpMethods.IsPost(context.Request.Method) || context.Request.Path != Pay2SOptions.IpnPath || context.Request.QueryString.HasValue))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next(context);
        });
    }
}

// Inbox đã COMMIT sống qua restart. Worker chạy ngay trong API, không cần Redis hay job server riêng.
public sealed class Pay2SWorker(Pay2SOptions options, Pay2SStore store, ILogger<Pay2SWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Ready) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                if (await store.ProcessOneAsync(deadline.Token)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Chỉ log mã cố định; không ghi exception/raw body chứa thông tin giao dịch.
                logger.LogWarning("Pay2S inbox processing deferred; notification remains pending.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
