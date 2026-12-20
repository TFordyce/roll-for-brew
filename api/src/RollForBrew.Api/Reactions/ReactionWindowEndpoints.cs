using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.Reactions;

/// <summary>Slice 6a (spec #533, #558): passing, Skip-voting, timing out and (stall recovery)
/// closing the round's Reaction Window. Each runs directly through <see cref="RoomStore.Command{T}"/>;
/// the round-row lock serialises all window mutations and <c>RoundSnapshot.Windows</c> carries the open window.</summary>
public static class ReactionWindowEndpoints
{
    public sealed record WindowResponse(bool Closed, long? Version);
    public sealed record TimeOutResponse(IReadOnlyList<string> PlayerIds, long? Version);

    public static IEndpointRouteBuilder MapReactionWindows(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/reaction-window/pass", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => ReactionWindows.Pass(snap, roundId, player),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new WindowResponse(outcome.Result, outcome.Version));
        })
        .Produces<WindowResponse>().WithName("passReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-window/skip-vote", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => ReactionWindows.VoteSkip(snap, roundId, player),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new WindowResponse(outcome.Result, outcome.Version));
        })
        .Produces<WindowResponse>().WithName("voteSkipReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-window/time-out", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                snap => ReactionWindows.TimeOut(snap, roundId),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new TimeOutResponse(outcome.Result, outcome.Version));
        })
        .Produces<TimeOutResponse>().WithName("timeOutReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-windows/{windowId:guid}/close", async (Guid roundId, Guid windowId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                snap => ReactionWindows.CloseIfNoSources(snap, roundId, windowId),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound), ct);
            return Results.Ok(new WindowResponse(outcome.Result, outcome.Version));
        })
        .Produces<WindowResponse>().WithName("closeReactionWindow");
        return app;
    }
}
