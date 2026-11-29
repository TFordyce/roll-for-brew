using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Reactions;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Casting;

/// <summary>Slice 5b (spec #533, #556). Each runs under the round-row lock: roll or enter a
/// Pending Spell Die, make the Tea Party Revolt pick, or spend a Courage Token. The actor is the
/// JWT's player resolved with the round (Acting As included). C# decides (<see cref="SpellDice"/>);
/// the spend locks the open window as SQL did. Every successful call bumps <c>rooms.version</c> and sends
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
                var window = await ReactionWindowEndpoints.LockOpenWindow(s, roundId, ct);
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
}
