using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SmartRent.Api.Common;
namespace SmartRent.Api.Features.Tenants;

/// <summary>Biểu thức SQL dùng chung: ảnh CCCD 2 mặt nằm trong users.identity_documents, phần tử type='cccd'.</summary>
internal static class IdentityCardSql
{
    public static string Projection(string u) => $"""
        coalesce((select jsonb_build_object('frontFileId',nullif(d->>'frontFileId',''),'backFileId',nullif(d->>'backFileId',''),
            'hasFront',nullif(d->>'frontFileId','') is not null,'hasBack',nullif(d->>'backFileId','') is not null,
            'complete',nullif(d->>'frontFileId','') is not null and nullif(d->>'backFileId','') is not null,
            'updatedAt',d->>'updatedAt','updatedBy',d->>'updatedBy')
          from jsonb_array_elements({u}.identity_documents) d where d->>'type'='cccd' limit 1),
          jsonb_build_object('frontFileId',null,'backFileId',null,'hasFront',false,'hasBack',false,'complete',false,'updatedAt',null,'updatedBy',null))
        """;
}

/// <summary>
/// Ảnh CCCD mặt trước và mặt sau. Khách tự cập nhật hồ sơ của mình; admin cập nhật cho bất kỳ khách nào. Hai bên ghi vào cùng một chỗ nên
/// khách tải lên là admin thấy ngay. Tệp phải là identity_card (riêng tư, đã qua kiểm tra ảnh); khách chỉ dùng được tệp do chính mình tải lên.
/// Nhận frontFileId/backFileId: có khóa với UUID là đặt ảnh, có khóa với null là gỡ ảnh, không có khóa là giữ nguyên.
/// </summary>
public abstract class IdentityCardControllerBase(NpgsqlDataSource db) : LeasingController(db)
{
    private static readonly string[] Sides = ["frontFileId", "backFileId"];

    protected async Task<IActionResult> Save(bool admin, Guid? tenantId, JsonElement body, CancellationToken ct)
    {
        try
        {
            if (body.ValueKind != JsonValueKind.Object)
                throw BusinessData.Invalid("Dữ liệu không hợp lệ.");
            var changes = new Dictionary<string, Guid?>();
            foreach (var side in Sides)
            {
                if (!body.TryGetProperty(side, out var value))
                    continue;
                if (value.ValueKind == JsonValueKind.Null)
                    changes[side] = null;
                else if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var file))
                    changes[side] = file;
                else
                    throw BusinessData.Invalid("ID ảnh CCCD không hợp lệ.");
            }
            if (changes.Count == 0)
                throw BusinessData.Invalid("Chưa chọn ảnh CCCD nào để cập nhật.");

            var (c, t, actor) = await BeginAsync(admin, ct);
            await using (c)
            await using (t)
            {
                var target = tenantId ?? actor;
                var current = await ScalarStringAsync(c, t, "select identity_documents::text from users where id=@id and role='user' for update", ct, P("id", target));
                if (current is null)
                    throw new LeaseHttpException(404, "not_found", "Không tìm thấy khách thuê.");
                foreach (var (_, file) in changes)
                {
                    if (file is null)
                        continue;
                    // Khách chỉ dùng được ảnh do chính mình tải lên; admin dùng được ảnh admin tải cho khách.
                    var owner = await ScalarStringAsync(c, t,
                        "select uploaded_by::text from files where id=@f and purpose='identity_card' and visibility='private' and scan_status='clean'", ct, P("f", file.Value));
                    if (owner is null || (!admin && owner != actor.ToString()))
                        throw BusinessData.Invalid("Ảnh CCCD chưa được tải lên hoặc không hợp lệ. Hãy chọn lại ảnh.");
                }
                var docs = JsonNode.Parse(current)!.AsArray();
                var card = docs.OfType<JsonObject>().FirstOrDefault(d => d["type"]?.GetValue<string>() == "cccd");
                if (card is null)
                {
                    card = new JsonObject { ["type"] = "cccd" };
                    docs.Add(card);
                }
                foreach (var (side, file) in changes)
                    card[side] = file?.ToString();
                card["updatedAt"] = DateTimeOffset.UtcNow.ToString("O");
                card["updatedBy"] = admin ? "admin" : "customer";
                // Gỡ cả hai ảnh thì bỏ phần tử, không để lại mục rỗng.
                var onlyOurKeys = card.All(kv => kv.Key is "type" or "updatedAt" or "updatedBy" or "frontFileId" or "backFileId");
                if (card["frontFileId"] is null && card["backFileId"] is null && onlyOurKeys)
                    docs.Remove(card);
                var json = await ScalarStringAsync(c, t,
                    $"update users set identity_documents=@docs::jsonb where id=@id returning ({IdentityCardSql.Projection("users")})::text", ct,
                    P("docs", docs.ToJsonString()), P("id", target));
                await CommitAsync(t, ct);
                return Content(json!, "application/json");
            }
        }
        catch (LeaseHttpException e) { return LeaseProblem(e); }
        catch (PostgresException e) { return DatabaseProblem(e); }
    }
}

/// <summary>Khách tự cập nhật ảnh CCCD của chính mình.</summary>
[ApiController, Route("api/v1/portal/identity-card")]
public sealed class PortalIdentityCardController(NpgsqlDataSource db) : IdentityCardControllerBase(db)
{
    [HttpPut]
    public Task<IActionResult> Update([FromBody] JsonElement body, CancellationToken ct) => Save(false, null, body, ct);
}

/// <summary>Admin cập nhật ảnh CCCD cho một khách thuê.</summary>
[ApiController, Route("api/v1/tenants/{tenantId:guid}/identity-card")]
public sealed class TenantIdentityCardController(NpgsqlDataSource db) : IdentityCardControllerBase(db)
{
    [HttpPut]
    public Task<IActionResult> Update(Guid tenantId, [FromBody] JsonElement body, CancellationToken ct) => Save(true, tenantId, body, ct);
}
