using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Problems;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.RoomReads;

/// <summary>Room and round reads that were PostgREST <c>.from</c> / <c>.rpc</c> calls (#663).
/// <c>rooms</c>, <c>room_players</c> and <c>rounds</c> were readable by every signed-in player,
/// so these reads are too. The two that were functions keep their own gates:
/// <c>round_has_any_rolls</c> (caller present in the round's room) and
/// <c>get_in_deck_spell_cards</c> (admin, Test Room only).</summary>
public static class RoomReadEndpoints
{
    public sealed record RosterEntryResponse(string PlayerId, string? DisplayName, string Email, string? AvatarUrl, int Modifier, bool IsTest);
    public sealed record TestRoomResponse(Guid? RoomId);
    public sealed record RoundSummaryResponse(
        Guid Id, Guid RoomId, string StartedBy, string Status, DateTime StartedAt, DateTime? ClosedAt, int CurrentLayer);
    public sealed record ActiveRoundResponse(RoundSummaryResponse? Round);
    public sealed record HasRollsResponse(bool HasAnyRolls);
    public sealed record LayerRollersResponse(int Layer, IReadOnlyList<string> ExpectedRollerIds, IReadOnlyList<string> RolledIds);
    public sealed record RecentRoundResponse(
        Guid Id, Guid RoomId, DateOnly? RoomDate, string Status, DateTime StartedAt,
        string? StartedByDisplayName, string StartedByEmail, string? BrewerDisplayName, string? BrewerEmail, int? CupsMade);
    public sealed record PlayerModifierResponse(string PlayerId, int Modifier);

    public static IEndpointRouteBuilder MapRoomReads(this IEndpointRouteBuilder app)
    {
        app.MapGet("/rooms/{roomId:guid}/roster", async (Guid roomId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s =>
                (from rp in s.Db.RoomPlayers.AsNoTracking()
                 join p in s.Db.Players on rp.PlayerId equals p.Id
                 where rp.RoomId == roomId
                 orderby rp.Modifier descending, rp.PlayerId
                 select new RosterEntryResponse(rp.PlayerId, p.DisplayName, p.Email, p.AvatarUrl, rp.Modifier, p.IsTest))
                .ToListAsync(ct), ct)))
            .Produces<List<RosterEntryResponse>>().WithName("getRoomRoster");

        app.MapGet("/rooms/test", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new TestRoomResponse(await store.Read(http.GetCaller(), s =>
                s.Db.Rooms.AsNoTracking().Where(r => r.IsTest).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct), ct))))
            .Produces<TestRoomResponse>().WithName("getTestRoom");

        app.MapGet("/rooms/{roomId:guid}/active-round", async (Guid roomId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new ActiveRoundResponse(await store.Read(http.GetCaller(), s =>
                Summaries(s.Db.Rounds.Where(r => r.RoomId == roomId && (r.Status == "open" || r.Status == "closed"))).SingleOrDefaultAsync(ct), ct))))
            .Produces<ActiveRoundResponse>().WithName("getActiveRound");

        // Today's room's modifier for each player, 0 when they are not in it (get_todays_modifiers).
        app.MapGet("/rooms/today/modifiers", async ([FromQuery] string[]? ids, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var wanted = (ids ?? []).Distinct().ToArray();
            if (wanted.Length == 0) return Results.Ok(new List<PlayerModifierResponse>());
            var found = await store.Read(http.GetCaller(), s =>
                (from rp in s.Db.RoomPlayers.AsNoTracking()
                 join r in s.Db.Rooms.FromSql($"select * from public.rooms where date = (now() at time zone 'Europe/London')::date")
                     on rp.RoomId equals r.Id
                 where wanted.Contains(rp.PlayerId)
                 select new PlayerModifierResponse(rp.PlayerId, rp.Modifier)).ToListAsync(ct), ct);
            var byId = found.ToDictionary(f => f.PlayerId, f => f.Modifier);
            return Results.Ok(wanted.Select(id => new PlayerModifierResponse(id, byId.GetValueOrDefault(id))).ToList());
        }).Produces<List<PlayerModifierResponse>>().WithName("getTodaysModifiers");

        app.MapGet("/rounds/{roundId:guid}", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var round = await store.Read(http.GetCaller(), s => Summaries(s.Db.Rounds.Where(r => r.Id == roundId)).SingleOrDefaultAsync(ct), ct)
                ?? throw RoundNotFound();
            return Results.Ok(round);
        }).Produces<RoundSummaryResponse>().WithName("getRound");

        app.MapGet("/rounds/{roundId:guid}/has-rolls", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new HasRollsResponse(await store.Read(http.GetCaller(), async s =>
            {
                var me = await s.CurrentPlayerId(ct: ct);
                var round = await RoundHeader.Find(s.Db, roundId, ct) ?? throw RoundNotFound();
                if (!await s.Db.RoomPlayers.AnyAsync(rp => rp.RoomId == round.RoomId && rp.PlayerId == me, ct))
                    throw new ProblemException("not_present_in_round_room", ProblemClass.Auth, "You are not present in this round's room.");
                return await s.Db.Rolls.AnyAsync(r => r.RoundId == roundId, ct);
            }, ct))))
            .Produces<HasRollsResponse>().WithName("getRoundHasAnyRolls");

        // Who the Layer waits on and who has rolled it, from the same readiness the stall check uses.
        app.MapGet("/rounds/{roundId:guid}/layers/{layer:int}/rollers", async (Guid roundId, int layer, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), async s =>
            {
                var round = await RoundHeader.Find(s.Db, roundId, ct) ?? throw RoundNotFound();
                var state = LayerReadiness.Of(await s.Load(round.RoomId, ct), roundId, layer);
                return new LayerRollersResponse(layer, state.ExpectedRollerIds, state.RolledIds);
            }, ct)))
            .Produces<LayerRollersResponse>().WithName("getLayerRollers");

        app.MapGet("/rounds/recent", async ([FromQuery] int? limit, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var take = Math.Clamp(limit ?? 50, 1, 200);
            return Results.Ok(await store.Read(http.GetCaller(), s =>
                (from r in s.Db.Rounds.AsNoTracking()
                 join room in s.Db.Rooms on r.RoomId equals room.Id
                 join starter in s.Db.Players on r.StartedBy equals starter.Id
                 join b in s.Db.Players on r.BrewerId equals b.Id into brewers
                 from brewer in brewers.DefaultIfEmpty()
                 orderby r.StartedAt descending
                 select new RecentRoundResponse(r.Id, r.RoomId, room.Date, r.Status, r.StartedAt,
                     starter.DisplayName, starter.Email, brewer == null ? null : brewer.DisplayName, brewer == null ? null : brewer.Email, r.CupsMade))
                .Take(take).ToListAsync(ct), ct));
        }).Produces<List<RecentRoundResponse>>().WithName("listRecentRounds");

        return app;
    }

    /// <summary>Filter <paramref name="rounds"/> first: EF cannot translate a filter on the projected record.</summary>
    private static IQueryable<RoundSummaryResponse> Summaries(IQueryable<RollForBrew.Api.Data.Schema.Round> rounds) =>
        rounds.AsNoTracking().Select(r => new RoundSummaryResponse(r.Id, r.RoomId, r.StartedBy, r.Status, r.StartedAt, r.ClosedAt, r.CurrentLayer));

    private static ProblemException RoundNotFound() => new("round_not_found", ProblemClass.Missing, "Round not found.");
}
