using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;

namespace RollForBrew.Api.Casting;

/// <summary>Casting (spec #533, slice 5a). Each runs under the round-row lock: cast the held
/// Action card, name a deferred target, or dispel an active effect. The actor is the JWT's
/// player resolved with the round (Acting As included). C# decides (<see cref="SpellCasting"/>);
/// since #672 no SQL write helper is left. Every successful call bumps <c>rooms.version</c> and
/// sends <c>room-changed</c>.</summary>
public static class CastingEndpoints
{
    public sealed record CastRequest(string? TargetPlayerId, string[]? ChosenPlayerIds, int? DeclaredNumber, string? InvokedCardName);
    public sealed record SetTargetRequest(string TargetPlayerId);

    /// <summary><paramref name="CastId"/> is the cast's first row, or null for a card that wrote none.</summary>
    public sealed record CastResponse(Guid? CastId, long? Version);

    public static IEndpointRouteBuilder MapCasting(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/casts", (Guid roundId, CastRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var held = await Held(s, player, ct);
                var inDeck = await InDeckCards(s, ct);
                var request = new Domain.Commands.CastRequest(body.TargetPlayerId, body.ChosenPlayerIds, body.DeclaredNumber, body.InvokedCardName);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellCasting.Cast(snap, roundId, player, held, request, inDeck, new RandomDieRoller()), ct);
                return new CastResponse(outcome.Result, outcome.Version);
            }, ct))
            .Produces<CastResponse>().WithName("castSpellCard");

        app.MapPut("/rounds/{roundId:guid}/casts/{castId:guid}/target", (Guid roundId, Guid castId, SetTargetRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellCasting.SetTarget(snap, roundId, castId, player, body.TargetPlayerId), ct);
                return new RoundCommandEndpoints.CommandResponse(outcome.Version);
            }, ct, missing: "cast_not_found"))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("setSpellCastTarget");

        app.MapPost("/rounds/{roundId:guid}/active-effects/{effectId:guid}/end", (Guid roundId, Guid effectId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Run(http, store, roundId, async (s, round) =>
            {
                var player = await s.CurrentPlayerId(roundId, ct: ct);
                var held = await Held(s, player, ct);
                var effect = await Effect(s, effectId, ct);
                var outcome = await RoomStore.CommandUnderLock(s, round,
                    snap => SpellCasting.EndEffect(snap, roundId, player, held, effectId, effect, new RandomDieRoller()), ct);
                return new RoundCommandEndpoints.CommandResponse(outcome.Version);
            }, ct))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("endActiveEffect");
        return app;
    }

    private static async Task<IResult> Run<T>(
        HttpContext http, RoomStore store, Guid roundId, Func<StoreSession, RoundLock, Task<T>> work, CancellationToken ct,
        string missing = "round_not_found") =>
        Results.Ok(await store.Advance(http.GetCaller(), roundId, (round, s) =>
            round is null ? throw new CommandRefusal(missing, missing == "round_not_found" ? "round not found" : "cast not found") : work(s, round), ct));

    /// <summary>The player's <c>held</c> card. SQL's <c>select into</c> took whichever row came first.</summary>
    internal static async Task<HeldCard?> Held(StoreSession s, string player, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select id, card_id from public.spell_deck_instances where held_by_player = @player and location = 'held' limit 1",
            s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("player", player);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new HeldCard(r.GetGuid(0), r.GetGuid(1)) : null;
    }

    /// <summary>The cards with an instance in the deck, which Genie in the Teapot may name.</summary>
    private static async Task<IReadOnlySet<Guid>> InDeckCards(StoreSession s, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select distinct card_id from public.spell_deck_instances where location = 'in_deck'", s.Connection, s.Transaction);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var ids = new HashSet<Guid>();
        while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        return ids;
    }

    private static async Task<DispelTarget?> Effect(StoreSession s, Guid effectId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select sae.target_player_id, sc.tier, sae.room_id, sae.is_undispellable
              from public.spell_active_effects sae
              join public.spell_cards sc on sc.id = sae.card_id
             where sae.id = @id
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("id", effectId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new DispelTarget(effectId, r.GetString(0), r.GetString(1), r.GetGuid(2), r.GetBoolean(3)) : null;
    }
}
