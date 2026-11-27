using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace SmartRent.Api.Common;

// Cấu hình vận hành: khóa ký link bền vững, healthcheck SQL và giới hạn các thao tác công khai nhạy cảm.
public static class ProductionSetup
{
    public static void AddProductionInfrastructure(WebApplicationBuilder builder)
    {
        var protection = builder.Services.AddDataProtection();
        if (builder.Environment.IsProduction())
        {
            var path = builder.Configuration["DataProtection:KeysPath"]
                ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
            Directory.CreateDirectory(path);
            protection.PersistKeysToFileSystem(new DirectoryInfo(path)).SetApplicationName("SmartRent.Production");
        }
        builder.Services.AddHealthChecks().AddCheck<DatabaseReadiness>("postgresql");
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (!builder.Environment.IsProduction() || !HttpMethods.IsPost(context.Request.Method))
                    return RateLimitPartition.GetNoLimiter("unlimited");
                var path = context.Request.Path.Value?.ToLowerInvariant();
                var (bucket, permits, minutes) = path switch
                {
                    "/api/v1/auth/login" => ("login", 20, 1),
                    "/api/v1/auth/register" => ("register", 10, 10),
                    "/api/v1/auth/forgot-password" or "/api/v1/auth/reset-password" => ("password", 5, 15),
                    "/api/v1/files" => ("upload", 60, 1),
                    _ => ("", 0, 0)
                };
                if (permits == 0) return RateLimitPartition.GetNoLimiter("unlimited");
                // Forwarded headers đã chạy trước limiter, IP chỉ lấy từ proxy được khai báo tin cậy.
                return RateLimitPartition.GetFixedWindowLimiter(bucket + ":" + context.Connection.RemoteIpAddress,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permits, Window = TimeSpan.FromMinutes(minutes), QueueLimit = 0, AutoReplenishment = true
                    });
            });
            options.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                await context.HttpContext.Response.WriteAsJsonAsync(new { code = "rate_limited", detail = "Có quá nhiều yêu cầu. Vui lòng thử lại sau." }, ct);
            };
        });
    }

    public static void UseProductionInfrastructure(WebApplication app)
    {
        app.UseRateLimiter();
        app.MapGet("/api/v1/health/live", () => Results.Ok(new { status = "ok" }));
        app.MapHealthChecks("/api/v1/health/ready");
    }
}

// Chỉ trả Healthy/Unhealthy; không trả tên database, connection string hay chi tiết lỗi cho trình duyệt.
public sealed class DatabaseReadiness(NpgsqlDataSource db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await using var command = db.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync(deadline.Token);
            return HealthCheckResult.Healthy();
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
