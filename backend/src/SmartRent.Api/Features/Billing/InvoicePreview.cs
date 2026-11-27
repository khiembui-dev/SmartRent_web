using System.Text.Json.Nodes;
using Npgsql;
using SmartRent.Api.Common;
using static SmartRent.Api.Common.BusinessData;

namespace SmartRent.Api.Features.Billing;

/// <summary>
/// Bản xem trước hóa đơn tháng trước khi xuất. Dùng đúng BillingEngine.Lines như lúc phát hành nên số xem trước
/// khớp số chốt. Không ghi gì vào database: số điện nước admin vừa gõ (chưa lưu) chỉ dùng để tính trong bộ nhớ.
/// Kèm kiểm tra thông minh: thiếu số, số mới nhỏ hơn số cũ, dùng bất thường so với trung bình 3 kỳ, tính theo ngày,
/// hợp đồng đã hết hạn, nợ các hóa đơn trước, tiền cọc đang giữ.
/// </summary>
internal static class InvoicePreview
{
    private static readonly (string Kind, string Name, string Unit)[] Meters = [("electricity", "điện", "kWh"), ("water", "nước", "m³")];
    // Tự khai báo dấu phân cách thay vì dùng văn hóa vi-VN: máy chủ Linux bật invariant globalization vẫn chạy được.
    private static readonly System.Globalization.NumberFormatInfo Vi = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
    /// <summary>Số kiểu Việt Nam trong lời nhắc: 1.250,5 (dấu chấm phân nghìn, dấu phẩy thập phân).</summary>
    private static string N(decimal? value) => value is null ? "" : value.Value.ToString("#,##0.###", Vi);

    public static async Task<JsonObject> Build(NpgsqlConnection c, NpgsqlTransaction t, JsonObject period, Guid contractId, IReadOnlyDictionary<string, decimal> typed, CancellationToken ct)
    {
        var contract = await BillingEngine.Contract(c, t, contractId, ct);
        var room = contract["room"]!;
        var property = contract["property"]!;
        if (room.Id("property_id") != period.Id("property_id"))
            throw Invalid("Hợp đồng không thuộc cơ sở của kỳ này.");
        var periodId = period.Id("id");
        var month = DateOnly.Parse(period.Text("month_start")!);
        var existingJson = await Scalar(c, t, "select to_jsonb(i)::text from invoices i where contract_id=@id and period_id=@period and kind='periodic' and status<>'void'", ct, "id", contractId, "period", periodId);
        var existing = existingJson is null ? null : JsonNode.Parse(existingJson)!.AsObject();
        var tenant = await Row(c, t, "select jsonb_build_object('id',id,'code',code,'fullName',display_name,'phone',phone,'email',email)::text from users where id=@id", ct, "id", contract.Id("user_id"));
        var blockers = new JsonArray();
        var warnings = new JsonArray();
        void Block(string code, string message) => blockers.Add(new JsonObject { ["code"] = code, ["message"] = message });
        void Warn(string level, string message) => warnings.Add(new JsonObject { ["level"] = level, ["message"] = message });

        var result = new JsonObject
        {
            ["tenancyId"] = contractId,
            ["period"] = new JsonObject { ["id"] = periodId, ["monthStart"] = period.Text("month_start"), ["status"] = period.Text("status") },
            ["property"] = new JsonObject
            {
                ["id"] = property.Id("id"), ["name"] = property.Text("name"),
                ["address"] = string.Join(", ", new[] { property.Text("address_line"), property.Text("locality"), property.Text("province") }.Where(x => !string.IsNullOrWhiteSpace(x)))
            },
            ["room"] = new JsonObject { ["id"] = room.Id("id"), ["code"] = room.Text("code"), ["name"] = room.Text("name"), ["floorLabel"] = room.Text("floor_label") },
            ["tenant"] = tenant,
            ["contract"] = new JsonObject { ["id"] = contractId, ["code"] = contract.Text("code") }
        };

        // Đã phát hành: trả đúng số đã chốt trên hóa đơn, không tính lại.
        if (existing?.Text("status") == "issued")
        {
            var issued = await Row(c, t, "select jsonb_build_object('id',i.id,'code',i.code,'issuedOn',i.issued_on,'dueOn',i.due_on,'totalAmount',i.total_amount,'paymentStatus',b.payment_status,'outstandingAmount',b.outstanding_amount)::text from invoices i join v_invoice_balances b on b.id=i.id where i.id=@id", ct, "id", existing.Id("id"));
            result["status"] = "issued";
            result["invoice"] = issued;
            result["serviceFrom"] = existing.Text("service_from");
            result["serviceTo"] = existing.Text("service_to");
            result["issueOn"] = issued.Text("issuedOn");
            result["dueOn"] = issued.Text("dueOn");
            result["meters"] = MetersOf(existing);
            result["lines"] = Annotate(existing["lines"]!.AsArray());
            result["total"] = existing.Number("total_amount");
            Block("already_issued", $"Hóa đơn {issued.Text("code")} đã phát hành nên không xuất lại.");
            await Extras(c, t, result, contractId, existing.Id("id"), ct);
            result["blockers"] = blockers;
            result["warnings"] = warnings;
            result["canIssue"] = false;
            return result;
        }

        result["status"] = "preview";
        if (period.Text("status") != "open")
            Block("period_locked", "Tháng này đã khóa. Mở khóa tháng trước khi xuất hóa đơn.");
        var start = DateOnly.Parse(contract.Text("starts_on")!);
        var from = month > start ? month : start;
        var to = month.AddMonths(1);
        if (contract.Text("move_out_on") is string move && DateOnly.Parse(move) < to)
            to = DateOnly.Parse(move);
        result["serviceFrom"] = from.ToString("yyyy-MM-dd");
        result["serviceTo"] = to.ToString("yyyy-MM-dd");
        result["issueOn"] = Today.ToString("yyyy-MM-dd");
        if (from >= to)
        {
            Block("no_service_days", "Phòng không có ngày thuê nào trong tháng này.");
            return Finish(result, blockers, warnings, new JsonArray(), new JsonObject());
        }

        JsonNode? version = null;
        try { version = BillingEngine.Version(contract, from); }
        catch (LeaseHttpException) { Block("unsigned_contract", "Hợp đồng chưa có bản đã ký nên chưa tính tiền được."); }
        if (version is not null)
        {
            var dueAfter = (int)version.Number("dueAfterDays", 5);
            result["dueOn"] = Today.AddDays(dueAfter).ToString("yyyy-MM-dd");
            result["dueAfterDays"] = dueAfter;
            // Hợp đồng đã quá hạn nhưng khách còn ở: vẫn tính theo giá bản cuối (giống lúc phát hành), nhắc admin gia hạn.
            if (version.Text("endsOn") is string ends && DateOnly.Parse(ends) < to && contract.Text("status") == "active")
                Warn("warn", $"Hợp đồng hết hạn ngày {DateOnly.Parse(ends).AddDays(-1):dd/MM/yyyy} nhưng khách vẫn ở. Tiền phòng vẫn tính theo giá cuối; nên gia hạn hợp đồng.");
        }

        var inv = new JsonObject { ["service_from"] = from.ToString("yyyy-MM-dd"), ["service_to"] = to.ToString("yyyy-MM-dd") };
        var meters = new JsonObject();
        var readingsOk = true;
        foreach (var (kind, name, unit) in Meters)
        {
            var rate = version?["rates"]?.AsArray().FirstOrDefault(x => x.Text("category") == kind && x.Text("method") == "metered");
            if (rate is null)
            {
                meters[kind] = null;
                continue;
            }
            JsonObject? previous;
            if (existing?[kind + "_start"] is not null)
                previous = new JsonObject { ["value"] = Copy(existing[kind + "_start"]), ["observedAt"] = Copy(existing[kind + "_from_at"]) };
            else
                previous = await BillingEngine.Previous(c, t, contract, kind, from, existing is null ? null : existing.Id("id"), ct);
            decimal? end = typed.TryGetValue(kind, out var v) ? v : existing?[kind + "_end"] is null ? null : existing.Number(kind + "_end");
            var average = await Average(c, t, contractId, kind, from, ct);
            decimal? usage = previous is null || end is null ? null : end - previous.Number("value");
            if (previous is null)
            {
                Block("missing_initial_reading", $"Thiếu chỉ số {name} đầu kỳ. Bổ sung số lúc nhận phòng trước khi tính tiền.");
                readingsOk = false;
            }
            else if (end is null)
            {
                Block("missing_reading", $"Chưa nhập số {name} tháng này.");
            }
            else if (usage < 0)
            {
                Block("reading_below_previous", $"Số {name} mới ({N(end)}) nhỏ hơn số cũ ({N(previous.Number("value"))}).");
                readingsOk = false;
            }
            else if (usage == 0)
                Warn("warn", $"Tháng này dùng 0 {unit} {name}. Kiểm tra lại số nếu phòng vẫn có người ở.");
            else if (average is > 0 && (usage > average * 2 || usage < average * 0.3m))
                Warn("warn", $"Lượng {name} {N(usage)} {unit} {(usage > average ? "cao" : "thấp")} bất thường so với trung bình 3 kỳ trước ({N(average)} {unit}). Kiểm tra lại số trước khi xuất.");
            inv[kind + "_start"] = Copy(previous?["value"]);
            inv[kind + "_from_at"] = Copy(previous?["observedAt"]);
            if (end is not null && usage >= 0)
                inv[kind + "_end"] = end;
            meters[kind] = new JsonObject
            {
                ["name"] = name, ["unit"] = unit, ["unitPrice"] = rate.Number("unitPrice"),
                ["start"] = Copy(previous?["value"]), ["startAt"] = Copy(previous?["observedAt"]),
                ["end"] = end, ["endAt"] = typed.ContainsKey(kind) ? null : Copy(existing?[kind + "_to_at"]),
                ["usage"] = usage, ["average"] = average, ["typed"] = typed.ContainsKey(kind),
                ["anomaly"] = usage is > 0 && average is > 0 && (usage > average * 2 || usage < average * 0.3m)
            };
        }

        var lines = new JsonArray();
        if (version is not null && readingsOk)
        {
            try { lines = await BillingEngine.Lines(c, t, contract, inv, false, ct); }
            catch (LeaseHttpException e) { Block("calculation_failed", e.Message); }
        }
        foreach (var line in lines)
            if (line.Number("denominator", 1) > 1 && line.Number("numerator", 1) < line.Number("denominator", 1) && line.Text("category") == "rent")
                Warn("info", $"Tiền phòng tính theo ngày ở: {N(line.Number("numerator"))}/{N(line.Number("denominator"))} ngày của tháng.");
        await Extras(c, t, result, contractId, existing is null ? null : existing.Id("id"), ct);
        if (result["previousDebt"]?["total"] is JsonNode debt && debt.GetValue<decimal>() > 0)
            Warn("info", "Khách còn nợ hóa đơn trước. Hóa đơn này chỉ gồm tiền tháng này; nợ cũ hiển thị để nhắc khách.");
        return Finish(result, blockers, warnings, lines, meters);
    }

    private static JsonObject Finish(JsonObject result, JsonArray blockers, JsonArray warnings, JsonArray lines, JsonObject meters)
    {
        result["meters"] ??= meters;
        result["lines"] = Annotate(lines);
        result["total"] = lines.Sum(x => x.Number("amount"));
        result["blockers"] = blockers;
        result["warnings"] = warnings;
        result["canIssue"] = blockers.Count == 0 && lines.Count > 0;
        if (blockers.Count == 0 && lines.Count == 0)
            blockers.Add(new JsonObject { ["code"] = "no_lines", ["message"] = "Chưa có khoản thu nào cho tháng này." });
        return result;
    }

    /// <summary>Nhóm hiển thị: tiền phòng, điện nước, phí dịch vụ; kèm ghi chú tính theo ngày hoặc thu một lần.</summary>
    private static JsonArray Annotate(JsonArray lines) => new(lines.Select(l =>
    {
        var line = l!.DeepClone().AsObject();
        var category = line.Text("category");
        line["group"] = category == "rent" ? "rent" : category is "electricity" or "water" ? "utility" : "service";
        var numerator = line.Number("numerator", 1);
        var denominator = line.Number("denominator", 1);
        line["prorated"] = denominator > 1 && numerator < denominator;
        return (JsonNode)line;
    }).ToArray());

    private static JsonObject MetersOf(JsonObject inv)
    {
        var meters = new JsonObject();
        foreach (var (kind, name, unit) in Meters)
        {
            if (inv[kind + "_end"] is null && inv[kind + "_start"] is null)
            {
                meters[kind] = null;
                continue;
            }
            var line = inv["lines"]?.AsArray().FirstOrDefault(x => x.Text("category") == kind);
            meters[kind] = new JsonObject
            {
                ["name"] = name, ["unit"] = unit, ["unitPrice"] = line is null ? null : line.Number("unitPrice"),
                ["start"] = Copy(inv[kind + "_start"]), ["startAt"] = Copy(inv[kind + "_from_at"]),
                ["end"] = Copy(inv[kind + "_end"]), ["endAt"] = Copy(inv[kind + "_to_at"]),
                ["usage"] = inv[kind + "_end"] is null || inv[kind + "_start"] is null ? null : inv.Number(kind + "_end") - inv.Number(kind + "_start"),
                ["average"] = null, ["typed"] = false, ["anomaly"] = false
            };
        }
        return meters;
    }

    /// <summary>Lượng dùng trung bình 3 hóa đơn đã phát hành gần nhất trước kỳ này.</summary>
    private static async Task<decimal?> Average(NpgsqlConnection c, NpgsqlTransaction t, Guid contractId, string kind, DateOnly before, CancellationToken ct)
    {
        if (kind is not ("electricity" or "water"))
            throw Invalid("Loại chỉ số không hợp lệ.");
        var text = await Scalar(c, t, $"""
            select round(avg(used),1)::text from (select {kind}_end-{kind}_start used from invoices
              where contract_id=@id and status='issued' and adjusts_invoice_id is null and kind='periodic' and {kind}_end is not null and {kind}_start is not null and service_from<@day
              order by service_from desc limit 3) x
            """, ct, "id", contractId, "day", before);
        return decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Nợ các hóa đơn trước (chỉ để nhắc, không cộng vào hóa đơn này) và tiền cọc đang giữ.</summary>
    private static async Task Extras(NpgsqlConnection c, NpgsqlTransaction t, JsonObject result, Guid contractId, Guid? except, CancellationToken ct)
    {
        var debts = await Rows(c, t, """
            select jsonb_build_object('id',i.id,'code',i.code,'monthStart',bp.month_start,'dueOn',i.due_on,'outstanding',b.outstanding_amount,'isOverdue',b.is_overdue)::text
            from invoices i join v_invoice_balances b on b.id=i.id left join billing_periods bp on bp.id=i.period_id
            where i.contract_id=@id and i.status='issued' and i.adjusts_invoice_id is null and b.outstanding_amount>0 and i.id<>coalesce(@except::uuid,'00000000-0000-0000-0000-000000000000')
            order by i.due_on
            """, ct, "id", contractId, "except", except);
        result["previousDebt"] = new JsonObject { ["total"] = debts.Sum(x => x.Number("outstanding")), ["invoices"] = new JsonArray(debts.Select(x => (JsonNode)x).ToArray()) };
        var held = await Scalar(c, t, "select held::text from v_deposit_balances where contract_id=@id", ct, "id", contractId);
        result["depositHeld"] = decimal.TryParse(held, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var h) ? h : 0;
    }
}
