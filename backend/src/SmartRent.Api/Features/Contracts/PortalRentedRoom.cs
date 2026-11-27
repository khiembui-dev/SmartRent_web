using System.Text.Json.Nodes;
using Npgsql;
using SmartRent.Api.Features.Rooms;
using static SmartRent.Api.Common.BusinessData;

namespace SmartRent.Api.Features.Contracts;

internal static class PortalRentedRoom
{
    // The caller has already selected a tenancy visible to this actor.
    public static async Task<JsonObject> Read(NpgsqlConnection c, NpgsqlTransaction t, JsonObject stay, CancellationToken ct)
    {
        var joinedOn = stay.Text("resident_joined_on");
        var months = await Rows(c, t, """
            select jsonb_build_object('month',p.month_start,
                'electricity',jsonb_build_array(jsonb_build_object('start',i.electricity_start,'end',i.electricity_end)),
                'water',jsonb_build_array(jsonb_build_object('start',i.water_start,'end',i.water_end)))::text
            from invoices i join billing_periods p on p.id=i.period_id
            where i.contract_id=@id and i.kind='periodic' and i.status='issued'
              and (@since::date is null or i.service_from>=@since::date)
            order by p.month_start desc
            """, ct, "id", stay.Id("id"), "since", joinedOn);
        var room = stay["room"]!;
        return new JsonObject
        {
            ["name"] = room.Text("name"), ["roomType"] = room.Text("room_type_name"),
            ["areaM2"] = Copy(room["area_m2"]), ["capacity"] = Copy(room["capacity"]), ["floorLabel"] = room.Text("floor_label"),
            ["description"] = room.Text("description"), ["rulesText"] = room.Text("rules_text"), ["amenities"] = Copy(room["amenities"]),
            ["address"] = Copy(room["address_override"]) ?? HousingAddress.Property(stay["property"]!),
            ["moveInOn"] = joinedOn ?? stay.Text("move_in_on"), ["startsOn"] = stay.Text("starts_on"), ["monthlyReadings"] = Array(months)
        };
    }
}
