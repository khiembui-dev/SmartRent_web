using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SmartRent.Api.Features.Tenants;
using static SmartRent.Api.Tests.PortalContractIntegrationTests;

namespace SmartRent.Api.Tests;

// Dùng tài khoản khách khác với test phòng yêu thích để hai test chạy song song không khóa nhau.
// Ảnh CCCD: khách và admin ghi vào cùng một hồ sơ; chỉ nhận tệp identity_card riêng tư, khách chỉ dùng tệp của chính mình.
public class IdentityCardIntegrationTests
{
    private static NpgsqlDataSource Db() => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SMARTRENT_TEST_CONNECTION_STRING")) { SearchPath = "smartrent,public" }.ConnectionString);

    private static ControllerContext Context(Guid userId, string role) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString()), new Claim(ClaimTypes.Role, role)], "test"))
        }
    };

    // Một người gọi cả API khách lẫn API admin, như hai bên thật dùng chung một hồ sơ.
    private sealed class Caller(NpgsqlDataSource db, Guid userId, string role)
    {
        private readonly PortalIdentityCardController _portal = new(db) { ControllerContext = Context(userId, role) };
        private readonly TenantIdentityCardController _tenant = new(db) { ControllerContext = Context(userId, role) };
        public Task<IActionResult> ForSelf(JsonElement body, CancellationToken ct) => _portal.Update(body, ct);
        public Task<IActionResult> ForTenant(Guid tenant, JsonElement body, CancellationToken ct) => _tenant.Update(tenant, body, ct);
    }

    private static Caller Controller(NpgsqlDataSource db, Guid userId, string role) => new(db, userId, role);

    private static async Task<Guid> One(NpgsqlDataSource db, string sql, params object[] args)
    {
        await using var cmd = db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task Exec(NpgsqlDataSource db, string sql, params object[] args)
    {
        await using var cmd = db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        await cmd.ExecuteNonQueryAsync();
    }

    private static Task<Guid> File(NpgsqlDataSource db, Guid uploader, string purpose, string tag) => One(db,
        "insert into files(uploaded_by,storage_key,file_name,content_type,byte_size,visibility,purpose,scan_status) values($1,$2,$3,'image/jpeg',10,'private',$4,'clean') returning id",
        uploader, "test/" + tag + "-" + Guid.NewGuid().ToString("N"), tag + ".jpg", purpose);

    private static JsonObject Card(IActionResult result) => JsonNode.Parse(Assert.IsType<ContentResult>(result).Content!)!.AsObject();
    private static (int Status, string? Code) Problem(IActionResult result)
    {
        var o = Assert.IsAssignableFrom<ObjectResult>(result);
        return (o.StatusCode ?? 0, JsonSerializer.SerializeToNode(o.Value)?["code"]?.GetValue<string>());
    }
    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [LocalDatabaseFact]
    public async Task CustomerAndAdminShareOneCccdRecord()
    {
        await using var db = Db();
        var user = await One(db, "select id from users where role='user' and login_enabled order by created_at desc limit 1");
        var admin = await One(db, "select id from users where role='admin'");
        await using var backup = db.CreateCommand("select identity_documents::text from users where id=$1");
        backup.Parameters.AddWithValue(user);
        var original = (string)(await backup.ExecuteScalarAsync())!;
        var created = new List<Guid>();
        try
        {
            await Exec(db, "update users set identity_documents='[]' where id=$1", user);
            var front = await File(db, user, "identity_card", "front"); created.Add(front);
            var back = await File(db, user, "identity_card", "back"); created.Add(back);
            var notCard = await File(db, user, "other", "other"); created.Add(notCard);
            var byAdmin = await File(db, admin, "identity_card", "admin"); created.Add(byAdmin);
            var self = Controller(db, user, "user");

            // Khách đặt từng mặt; đủ hai mặt mới complete.
            var one = Card(await self.ForSelf(Body($$"""{"frontFileId":"{{front}}"}"""), default));
            Assert.True(one["hasFront"]!.GetValue<bool>());
            Assert.False(one["complete"]!.GetValue<bool>());
            Assert.Equal("customer", one["updatedBy"]!.GetValue<string>());
            var both = Card(await self.ForSelf(Body($$"""{"backFileId":"{{back}}"}"""), default));
            Assert.True(both["complete"]!.GetValue<bool>());
            Assert.Equal(front.ToString(), both["frontFileId"]!.GetValue<string>());

            // Từ chối: tệp không phải CCCD, tệp của người khác, thân yêu cầu rỗng.
            Assert.Equal((422, "validation_failed"), Problem(await self.ForSelf(Body($$"""{"frontFileId":"{{notCard}}"}"""), default)));
            Assert.Equal((422, "validation_failed"), Problem(await self.ForSelf(Body($$"""{"frontFileId":"{{byAdmin}}"}"""), default)));
            Assert.Equal((422, "validation_failed"), Problem(await self.ForSelf(Body("{}"), default)));
            Assert.Equal((422, "validation_failed"), Problem(await self.ForSelf(Body($$"""{"frontFileId":"{{Guid.NewGuid()}}"}"""), default)));

            // Hồ sơ trong danh sách admin phản ánh đúng ảnh khách vừa tải.
            await using (var read = db.CreateCommand("select (identity_documents->0->>'frontFileId')||'/'||(identity_documents->0->>'backFileId') from users where id=$1"))
            { read.Parameters.AddWithValue(user); Assert.Equal($"{front}/{back}", (string)(await read.ExecuteScalarAsync())!); }

            // Khách không gọi được API của admin; admin thay ảnh mặt trước cho khách.
            Assert.Equal((403, "admin_required"), Problem(await Controller(db, user, "user").ForTenant(user, Body($$"""{"frontFileId":"{{byAdmin}}"}"""), default)));
            var asAdmin = Controller(db, admin, "admin");
            var replaced = Card(await asAdmin.ForTenant(user, Body($$"""{"frontFileId":"{{byAdmin}}"}"""), default));
            Assert.Equal(byAdmin.ToString(), replaced["frontFileId"]!.GetValue<string>());
            Assert.Equal("admin", replaced["updatedBy"]!.GetValue<string>());
            Assert.True(replaced["complete"]!.GetValue<bool>());
            Assert.Equal((403, "customer_required"), Problem(await asAdmin.ForSelf(Body($$"""{"frontFileId":"{{front}}"}"""), default)));
            Assert.Equal((404, "not_found"), Problem(await asAdmin.ForTenant(admin, Body($$"""{"frontFileId":"{{byAdmin}}"}"""), default)));

            // Gỡ cả hai ảnh thì không còn mục CCCD trong hồ sơ.
            var cleared = Card(await asAdmin.ForTenant(user, Body("""{"frontFileId":null,"backFileId":null}"""), default));
            Assert.False(cleared["hasFront"]!.GetValue<bool>() || cleared["hasBack"]!.GetValue<bool>());
            await using (var count = db.CreateCommand("select jsonb_array_length(identity_documents) from users where id=$1"))
            { count.Parameters.AddWithValue(user); Assert.Equal(0, (int)(await count.ExecuteScalarAsync())!); }
        }
        finally
        {
            await Exec(db, "update users set identity_documents=$2::jsonb where id=$1", user, original);
            foreach (var id in created) await Exec(db, "delete from files where id=$1", id);
        }
    }
}
