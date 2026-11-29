using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Casting;

/// <summary>Slice 5b (spec #533, #556). Each runs under the round-row lock: roll or enter a
/// Pending Spell Die, make the Tea Party Revolt pick, or spend a Courage Token. The actor is the
/// JWT's player resolved with the round (Acting As included). C# decides (<see cref="SpellDice"/>);
/// the spend keeps one SQL bridge. Every successful call bumps <c>rooms.version</c> and sends
/// <c>room-changed</c>.</summary>
public static class SpellDiceEndpoints
{
    public sealed record EnterDieRequest(int? Value);
    public sealed record RevoltPickRequest(string TargetPlayerId);

    public sealed record DieRollResponse(int Value, long? Version);
    public sealed record SpendResponse(Guid CastId, long? Version);

    public static IEndpointRouteBuilder MapSpellDice(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/casts/{castId:guid}/die/roll", (Guid roundId, Guid castId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, "cast_not_found", async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellDice.Roll(snap, roundId, castId, player, new RandomDieRoller()), ct);
                return new DieRollResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<DieRollResponse>().WithName("resolvePendingSpellDieInApp");

        app.MapPut("/rounds/{roundId:guid}/casts/{castId:guid}/die", (Guid roundId, Guid castId, EnterDieRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, "cast_not_found", async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellDice.Enter(snap, roundId, castId, player, body.Value), ct);
                return new RoundCommandEndpoints.CommandResponse(outcome.Version);
            }, ct))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("resolvePendingSpellDieManual");

        app.MapPut("/rounds/{roundId:guid}/revolt-pick", (Guid roundId, RevoltPickRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, "round_not_found", async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellDice.PickRevoltTarget(snap, roundId, player, body.TargetPlayerId), ct);
                return new RoundCommandEndpoints.CommandResponse(outcome.Version);
            }, ct))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("setTeaPartyRevoltTarget");

        app.MapPost("/rounds/{roundId:guid}/courage-tokens/spend", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, "round_not_found", async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var window = await LockOpenWindow(s, roundId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellDice.SpendCourageToken(snap, roundId, player, window), ct);
                return new SpendResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<SpendResponse>().WithName("spendCourageToken");
        return app;
    }

    private static async Task<IResult> Run<T>(
        HttpContext http, RoomStore store, Guid roundId, string missing, Func<StoreSession, RoundLock, Task<T>> work, CancellationToken ct) =>
        Results.Ok(await store.Advance(http.GetCaller(), roundId, (round, s) =>
            round is null ? throw new CommandRefusal(missing, missing == "round_not_found" ? "round not found" : "cast not found") : work(s, round), ct));

    /// <summary>The round's newest open window, row-locked as spend_courage_token locked it, so a
    /// spend serialises with the SQL Reaction casts and passes that take only this lock.</summary>
    private static async Task<OpenWindow?> LockOpenWindow(StoreSession s, Guid roundId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, layer from public.spell_reaction_windows
             where round_id = @round and status = 'open'
             order by opened_at desc
             limit 1
               for update
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("round", roundId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new OpenWindow(r.GetGuid(0), r.GetInt32(1)) : null;
    }
}
