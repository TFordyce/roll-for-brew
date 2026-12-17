using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Problems;
using RollForBrew.Domain.Recap;

namespace RollForBrew.Api.RoundRecap;

public static class RoundRecapEndpoints
{
    public static IEndpointRouteBuilder MapRoundRecap(this IEndpointRouteBuilder app)
    {
        app.MapGet("/rounds/{roundId:guid}/recap", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(await RoundRecapReader.Read(store, http.GetCaller(), roundId, ct));
        }).Produces<JsonObject>().WithName("getRoundRecap");
        return app;
    }
}

public static class RoundRecapReader
{
    public static Task<JsonObject> Read(RoomStore store, Caller caller, Guid roundId, CancellationToken ct = default) =>
        store.Read(caller, async session =>
        {
            var (roomId, isTest, stored) = await RoundHead(session, roundId, ct)
                ?? throw ProblemException.FromInfo(ProblemCatalog.FromSqlState("RFB18")!, null);
            var viewer = await session.CurrentPlayerId(roundId, roomId, isTest, ct);
            var snapshot = await session.Load(roomId, ct);
            var round = snapshot.Rounds.First(r => r.Id == roundId);
            if (!RoundRecapPreview.MayRead(snapshot, round, viewer))
                throw new ProblemException("recap_not_in_room", ProblemClass.Auth, "You are not in this round's room.");
            return RoundRecapPreview.Build(snapshot, round, stored);
        }, ct);

    private static async Task<(Guid RoomId, bool IsTest, StoredResolution Stored)?> RoundHead(
        StoreSession session, Guid roundId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select r.room_id, rm.is_test, r.resolution_trace::text, r.resolution_summary::text
              from public.rounds r
              join public.rooms rm on rm.id = r.room_id
             where r.id = @round
            """, session.Connection, session.Transaction);
        cmd.Parameters.AddWithValue("round", roundId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return (r.GetGuid(0), r.GetBoolean(1), new StoredResolution(Json(r, 2), Json(r, 3)));

        static JsonElement? Json(NpgsqlDataReader r, int column) =>
            r.IsDBNull(column) ? null : JsonSerializer.Deserialize<JsonElement>(r.GetString(column));
    }
}
