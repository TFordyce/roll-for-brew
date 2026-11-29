using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Casting;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Reactions;

/// <summary>Slice 6b (spec #533, #559): casting a Reaction card into the round's open window, and
/// settling a keep-or-swap decision (which can leave nobody with a Reaction Source, and so close
/// the window). Each takes the round-row lock, then the window's row lock, as slice 6a does. C#
/// decides (<see cref="ReactionCasting"/>); the one bridge is <c>_rr_finish_compelled_cast</c> on a
/// cast. A call that writes bumps <c>rooms.version</c> and sends <c>room-changed</c>.</summary>
public static class ReactionCastEndpoints
{
    public sealed record ReactionCastRequest(string? TargetPlayerId, Guid? TargetCastId, int? SpendAmount);

    /// <summary><paramref name="CastId"/> is the cast's first row, or null for a card that wrote none.</summary>
    public sealed record ReactionCastResponse(Guid? CastId, long? Version);

    public sealed record CardSwapRequest(bool KeepNew);

    /// <summary><paramref name="ClosedRoundId"/> is the round whose window this swap closed, or null.</summary>
    public sealed record CardSwapResponse(Guid? ClosedRoundId, long Version);

    public static IEndpointRouteBuilder MapReactionCasts(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/reaction-casts", (Guid roundId, ReactionCastRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            RunOk(store.Advance(http.GetCaller(), roundId, async (round, s) =>
            {
                if (round is null) throw new CommandRefusal("round_not_found", "round not found");
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var window = await ReactionWindowEndpoints.LockOpenWindow(s, roundId, ct);
                var held = await CastingEndpoints.Held(s, player, ct);
                var request = new Domain.Commands.ReactionCastRequest(body.TargetPlayerId, body.TargetCastId, body.SpendAmount);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => ReactionCasting.Cast(snap, roundId, player, held, window, request, new RandomDieRoller()), ct);
                return new ReactionCastResponse(outcome.Result, outcome.Version);
            }, ct)))
            .Produces<ReactionCastResponse>().WithName("castReactionSpellCard");

        app.MapPost("/rooms/{roomId:guid}/card-swap", (Guid roomId, CardSwapRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            RunOk(store.Filler(http.GetCaller(), s => ResolveCardSwap(s, roomId, body.KeepNew, ct), ct)))
            .Produces<CardSwapResponse>().WithName("resolveCardSwap");
        return app;
    }

    private static async Task<IResult> RunOk<T>(Task<T> work) => Results.Ok(await work);

    /// <summary>resolve_card_swap with a room. The room's live round (open or closed) is locked
    /// first, then its open window, so the close check serialises with the window commands.</summary>
    private static async Task<CardSwapResponse> ResolveCardSwap(StoreSession s, Guid roomId, bool keepNew, CancellationToken ct)
    {
        if (await Scalar(s, ct, "select 1 from public.rooms where id = @room", ("room", roomId)) is null)
            throw new CommandRefusal("room_not_found", "resolve_card_swap: room not found");
        var player = await s.CurrentPlayerId(roomId: roomId, ct: ct);
        var roundId = await Scalar(s, ct,
            "select id from public.rounds where room_id = @room and status in ('open', 'closed') limit 1", ("room", roomId)) as Guid?;
        var round = roundId is { } id ? await RoomStore.LockRound(s, id) : null;
        var window = round is null ? null : await ReactionWindowEndpoints.LockOpenWindow(s, round.RoundId, ct);

        var held = await Scalar(s, ct,
            "select id from public.spell_deck_instances where held_by_player = @player and location = 'held' limit 1", ("player", player)) as Guid?;
        var pending = await Scalar(s, ct,
            "select id from public.spell_deck_instances where held_by_player = @player and location = 'pending_swap' limit 1", ("player", player)) as Guid?;

        if (round is not null)
        {
            var outcome = await RoomStore.CommandUnderLock(s, round,
                snap => ReactionCasting.ResolveCardSwap(snap, round.RoundId, keepNew, held, pending, window), ct);
            return new CardSwapResponse(outcome.Result, outcome.Version!.Value);
        }

        // No live round: only the hand changes.
        var decision = ReactionCasting.ResolveCardSwap(null, null, keepNew, held, pending, null);
        foreach (var write in decision.Writes) await WritePersister.Apply(s, write, ct);
        return new CardSwapResponse(null, await s.BumpAndAnnounce(roomId, Announce.Required, ct));
    }

    private static async Task<object?> Scalar(StoreSession s, CancellationToken ct, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync(ct) is { } v and not DBNull ? v : null;
    }
}
