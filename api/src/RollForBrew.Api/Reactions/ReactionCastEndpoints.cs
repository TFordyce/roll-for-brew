using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Casting;
using RollForBrew.Api.Data;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Reactions;

/// <summary>Slice 6b (spec #533, #559): casting a Reaction card into the round's open window, and
/// settling a keep-or-swap decision (which can leave nobody with a Reaction Source, and so close
/// the window). Both run through <see cref="RoomStore.Command{T}"/> whenever a live round exists.</summary>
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
        app.MapPost("/rounds/{roundId:guid}/reaction-casts", async (Guid roundId, ReactionCastRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var request = new Domain.Commands.ReactionCastRequest(body.TargetPlayerId, body.TargetCastId, body.SpendAmount);
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => ReactionCasting.Cast(snap, roundId, player, CastingEndpoints.HeldFrom(snap, player), request, new RandomDieRoller()),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound, LoadViewer: true), ct);
            return Results.Ok(new ReactionCastResponse(outcome.Result, outcome.Version));
        })
        .Produces<ReactionCastResponse>().WithName("castReactionSpellCard");

        app.MapPost("/rooms/{roomId:guid}/card-swap", async (Guid roomId, CardSwapRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await ResolveCardSwap(store, http.GetCaller(), roomId, body.KeepNew, ct)))
        .Produces<CardSwapResponse>().WithName("resolveCardSwap");
        return app;
    }

    private static async Task<CardSwapResponse> ResolveCardSwap(RoomStore store, Caller caller, Guid roomId, bool keepNew, CancellationToken ct)
    {
        // Look up room existence and any live round first. If a live round exists, delegate directly to
        // RoomStore.Command so the round-row lock serialises any reaction-window close check. If that
        // round is admin-deleted between transactions, snap is null; re-check the room cleanly.
        while (true)
        {
            var (liveRoundId, resolvedNoRound) = await store.Filler(caller, async s =>
            {
                await using var cmd = new NpgsqlCommand("""
                    select rm.is_test,
                           (select r.id from public.rounds r
                             where r.room_id = rm.id and r.status in ('open', 'closed')
                             limit 1)
                      from public.rooms rm
                     where rm.id = @room
                    """, s.Connection, s.Transaction);
                cmd.Parameters.AddWithValue("room", roomId);
                bool isTest;
                Guid? liveRound;
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct))
                        throw Refusals.RoomNotFound.Exception("resolve_card_swap: room not found");
                    isTest = r.GetBoolean(0);
                    liveRound = r.IsDBNull(1) ? null : r.GetGuid(1);
                }

                if (liveRound is not null) return (liveRound, (CardSwapResponse?)null);

                // No live round: only the hand changes.
                var player = await s.CurrentPlayerId(roomId: roomId, isTest: isTest, ct: ct);
                var (held, pending) = await HandSlots(s, player, ct);
                var decision = ReactionCasting.ResolveCardSwap(null, null, keepNew, held, pending);
                foreach (var write in decision.Writes) await WritePersister.Apply(s, write, ct);
                return ((Guid?)null, new CardSwapResponse(null, await s.BumpAndAnnounce(roomId, Announce.Required, ct)));
            }, ct);

            if (resolvedNoRound is not null) return resolvedNoRound;

            var outcome = await store.Command(liveRoundId!.Value, caller, (snap, player) =>
            {
                if (snap is null) return new Decision<Guid?>([], [], null);
                var held = snap.DeckInstances.FirstOrDefault(d => d.HeldByPlayer == player && d.Location == "held")?.Id;
                var pending = snap.DeckInstances.FirstOrDefault(d => d.HeldByPlayer == player && d.Location == "pending_swap")?.Id;
                return ReactionCasting.ResolveCardSwap(snap, liveRoundId.Value, keepNew, held, pending);
            }, new CommandOptions(LoadViewer: true), ct);

            if (outcome.Version is { } version)
                return new CardSwapResponse(outcome.Result, version);
        }
    }

    private static async Task<(Guid? Held, Guid? Pending)> HandSlots(StoreSession s, string player, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, location
              from public.spell_deck_instances
             where held_by_player = @player and location in ('held', 'pending_swap')
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("player", player);
        Guid? held = null, pending = null;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var loc = r.GetString(1);
            if (loc == "held" && held is null) held = r.GetGuid(0);
            else if (loc == "pending_swap" && pending is null) pending = r.GetGuid(0);
        }
        return (held, pending);
    }
}
