using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Casting;

/// <summary>Slice 5b (spec #533, #556). Each runs under <see cref="RoomStore.Command{T}"/>:
/// roll or enter a Pending Spell Die, make the Tea Party Revolt pick, or spend a Courage Token.</summary>
public static class SpellDiceEndpoints
{
    public sealed record EnterDieRequest(int? Value);
    public sealed record RevoltPickRequest(string TargetPlayerId);

    public sealed record DieRollResponse(int Value, long? Version);
    public sealed record SpendResponse(Guid CastId, long? Version);

    public static IEndpointRouteBuilder MapSpellDice(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/casts/{castId:guid}/die/roll", async (Guid roundId, Guid castId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellDice.Roll(snap, roundId, castId, player, new RandomDieRoller()),
                new CommandOptions(MissingRefusal: Refusals.CastNotFound), ct);
            return Results.Ok(new DieRollResponse(outcome.Result, outcome.Version));
        })
        .Produces<DieRollResponse>().WithName("resolvePendingSpellDieInApp");

        app.MapPut("/rounds/{roundId:guid}/casts/{castId:guid}/die", async (Guid roundId, Guid castId, EnterDieRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellDice.Enter(snap, roundId, castId, player, body.Value),
                new CommandOptions(MissingRefusal: Refusals.CastNotFound), ct);
            return Results.Ok(new RoundCommandEndpoints.CommandResponse(outcome.Version));
        })
        .Produces<RoundCommandEndpoints.CommandResponse>().WithName("resolvePendingSpellDieManual");

        app.MapPut("/rounds/{roundId:guid}/revolt-pick", async (Guid roundId, RevoltPickRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellDice.PickRevoltTarget(snap, roundId, player, body.TargetPlayerId),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new RoundCommandEndpoints.CommandResponse(outcome.Version));
        })
        .Produces<RoundCommandEndpoints.CommandResponse>().WithName("setTeaPartyRevoltTarget");

        app.MapPost("/rounds/{roundId:guid}/courage-tokens/spend", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellDice.SpendCourageToken(snap, roundId, player),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new SpendResponse(outcome.Result, outcome.Version));
        })
        .Produces<SpendResponse>().WithName("spendCourageToken");
        return app;
    }
}
