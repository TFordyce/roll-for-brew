using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Rolls;

/// <summary>Roll submission (spec #533, slice 3b). Each runs through <see cref="RoomStore.Command{T}"/>.
/// The roller is the JWT's player (Acting As in the Test Room only); the <c>_as</c> and proxy variants
/// name their target and require an admin. A roll that completes a Layer is advanced by the caller's
/// next <c>advanceLayer</c> call.</summary>
public static class RollEndpoints
{
    public sealed record RollResponse(int Value, long? Version);
    public sealed record ManualRollRequest(int Value);
    public sealed record RollAsRequest(string PlayerId);
    public sealed record ManualRollAsRequest(string PlayerId, int Value);
    public sealed record ProxyRollRequest(string PlayerId, int Value);

    public static IEndpointRouteBuilder MapRolls(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/rolls", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var dice = new RandomDieRoller();
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => RollSubmission.Auto(snap, roundId, player, dice, asAdmin: false)
                    .AndThenAdvance(snap, roundId, AdvanceRound.Entry.Advance, dice), ct: ct);
            return Results.Ok(new RollResponse(outcome.Result, outcome.Version));
        })
        .Produces<RollResponse>().WithName("submitRoll");

        app.MapPost("/rounds/{roundId:guid}/rolls/as", async (Guid roundId, RollAsRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var dice = new RandomDieRoller();
            var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
            {
                await RequireAdmin(ctx.Session, ct);
                return RollSubmission.Auto(ctx.Snapshot, roundId, body.PlayerId, dice, asAdmin: true)
                    .AndThenAdvance(ctx.Snapshot, roundId, AdvanceRound.Entry.Advance, dice);
            }, new CommandOptions(ResolveActor: false), ct);
            return Results.Ok(new RollResponse(outcome.Result, outcome.Version));
        })
        .Produces<RollResponse>().WithName("submitRollAs");

        app.MapPost("/rounds/{roundId:guid}/rolls/manual", async (Guid roundId, ManualRollRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => RollSubmission.Manual(snap, roundId, player, body.Value, asAdmin: false)
                    .AndThenAdvance(snap, roundId, AdvanceRound.Entry.Advance, new RandomDieRoller()), ct: ct);
            return Results.Ok(new RollResponse(outcome.Result, outcome.Version));
        })
        .Produces<RollResponse>().WithName("submitManualRoll");

        app.MapPost("/rounds/{roundId:guid}/rolls/manual/as", async (Guid roundId, ManualRollAsRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
            {
                RequireValue(body.Value);
                await RequireAdmin(ctx.Session, ct);
                return RollSubmission.Manual(ctx.Snapshot, roundId, body.PlayerId, body.Value, asAdmin: true)
                    .AndThenAdvance(ctx.Snapshot, roundId, AdvanceRound.Entry.Advance, new RandomDieRoller());
            }, new CommandOptions(ResolveActor: false), ct);
            return Results.Ok(new RollResponse(outcome.Result, outcome.Version));
        })
        .Produces<RollResponse>().WithName("submitManualRollAs");

        app.MapPost("/rounds/{roundId:guid}/rolls/proxy", async (Guid roundId, ProxyRollRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
            {
                RequireValue(body.Value);
                await RequireAdmin(ctx.Session, ct);
                await using var exists = new NpgsqlCommand("select exists (select 1 from public.players where id = @id)", ctx.Session.Connection, ctx.Session.Transaction);
                exists.Parameters.AddWithValue("id", body.PlayerId);
                if (!(bool)(await exists.ExecuteScalarAsync(ct))!)
                    throw Refusals.TargetPlayerNotFound.Exception("target player not found");
                return RollSubmission.Proxy(ctx.Snapshot, roundId, body.PlayerId, body.Value);
            }, new CommandOptions(ViewerOverride: body.PlayerId, ResolveActor: false), ct);
            return Results.Ok(new RollResponse(body.Value, outcome.Version));
        })
        .Produces<RollResponse>().WithName("adminProxyRoll");
        return app;
    }

    private static void RequireValue(int value)
    {
        if (value is < 1 or > 20)
            throw Refusals.RollValueOutOfRange.Exception("a roll must be between 1 and 20");
    }

    /// <summary>The caller (not the puppet) must be an admin, as <c>CurrentPlayerId()</c> with no round says.</summary>
    internal static async Task RequireAdmin(StoreSession s, CancellationToken ct)
    {
        var caller = await s.CurrentPlayerId(ct: ct);
        await using var cmd = new NpgsqlCommand("select is_admin from public.players where id = @id", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("id", caller);
        if (await cmd.ExecuteScalarAsync(ct) is not true)
            throw Refusals.AdminRequired.Exception("caller is not an admin");
    }
}
