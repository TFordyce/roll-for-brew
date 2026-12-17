using System.Text.Json.Nodes;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.RoundAdvance;

public static class RoundAdvanceEndpoints
{
    public static IEndpointRouteBuilder MapRoundAdvance(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/advance", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(store, AdvanceRound.Entry.Advance, roundId, http, ct))
            .Produces<JsonObject>().WithName("advanceLayer");

        app.MapPost("/rounds/{roundId:guid}/finalize", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(store, AdvanceRound.Entry.Finalize, roundId, http, ct))
            .Produces<JsonObject>().WithName("finalizeLayer");
        return app;
    }

    private static async Task<IResult> Run(
        RoomStore store, AdvanceRound.Entry entry, Guid roundId, HttpContext http, CancellationToken ct)
    {
        var outcome = await store.Command(roundId, http.GetCaller(),
            snapshot => AdvanceRound.Decide(snapshot, roundId, entry, new RandomDieRoller()), ct);
        // Present only when this call committed: it tells the TS action the broadcasts have gone.
        if (outcome.Version is { } version) outcome.Result["version"] = version;
        return Results.Json((JsonNode?)outcome.Result);
    }
}
