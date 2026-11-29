using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.Reactions;

/// <summary>Slice 6a (spec #533, #558): passing, Skip-voting, timing out and (stall recovery)
/// closing the round's Reaction Window. Each runs under the round-row lock and then the window's
/// own row lock, which the SQL Reaction casts (slice 6b) still serialise on. The actor is the
/// JWT's player resolved with the round (Acting As included). C# decides (<see cref="ReactionWindows"/>);
/// the one bridge is <c>_forfeit_compelled_card</c> on an auto-pass. A call that writes bumps
/// <c>rooms.version</c> and sends <c>room-changed</c>.</summary>
public static class ReactionWindowEndpoints
{
    public sealed record WindowResponse(bool Closed, long? Version);
    public sealed record TimeOutResponse(IReadOnlyList<string> PlayerIds, long? Version);

    public static IEndpointRouteBuilder MapReactionWindows(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/reaction-window/pass", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var window = await LockOpenWindow(s, roundId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round, snap => ReactionWindows.Pass(snap, roundId, player, window), ct);
                return new WindowResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<WindowResponse>().WithName("passReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-window/skip-vote", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var window = await LockOpenWindow(s, roundId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round, snap => ReactionWindows.VoteSkip(snap, roundId, player, window), ct);
                return new WindowResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<WindowResponse>().WithName("voteSkipReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-window/time-out", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var window = await LockOpenWindow(s, roundId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round, snap => ReactionWindows.TimeOut(snap, roundId, window), ct);
                return new TimeOutResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<TimeOutResponse>().WithName("timeOutReactionWindow");

        app.MapPost("/rounds/{roundId:guid}/reaction-windows/{windowId:guid}/close", (Guid roundId, Guid windowId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                await LockWindow(s, windowId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round, snap => ReactionWindows.CloseIfNoSources(snap, roundId, windowId), ct);
                return new WindowResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<WindowResponse>().WithName("closeReactionWindow");
        return app;
    }

    private static async Task<IResult> Run<T>(
        HttpContext http, RoomStore store, Guid roundId, Func<StoreSession, RoundLock, Task<T>> work, CancellationToken ct) =>
        Results.Ok(await store.Advance(http.GetCaller(), roundId, (round, s) =>
            round is null ? throw new CommandRefusal("round_not_found", "round not found") : work(s, round), ct));

    /// <summary>The round's newest open window, row-locked as the SQL window commands locked it, so
    /// a command serialises with the SQL Reaction casts, which take only this lock.</summary>
    internal static async Task<OpenWindow?> LockOpenWindow(StoreSession s, Guid roundId, CancellationToken ct)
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

    private static async Task LockWindow(StoreSession s, Guid windowId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select 1 from public.spell_reaction_windows where id = @window for update", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("window", windowId);
        await cmd.ExecuteScalarAsync(ct);
    }
}
