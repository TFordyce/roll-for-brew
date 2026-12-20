using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Api.Casting;

/// <summary>Casting (spec #533, slice 5a). Each runs under <see cref="RoomStore.Command{T}"/>:
/// cast the held Action card, name a deferred target, or dispel an active effect. The actor is
/// resolved in the Test Room only; held cards and in-deck cards come from the viewer-loaded
/// <see cref="RoundSnapshot"/>.</summary>
public static class CastingEndpoints
{
    public sealed record CastRequest(string? TargetPlayerId, string[]? ChosenPlayerIds, int? DeclaredNumber, string? InvokedCardName);
    public sealed record SetTargetRequest(string TargetPlayerId);

    /// <summary><paramref name="CastId"/> is the cast's first row, or null for a card that wrote none.</summary>
    public sealed record CastResponse(Guid? CastId, long? Version);

    public static IEndpointRouteBuilder MapCasting(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/casts", async (Guid roundId, CastRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var request = new Domain.Commands.CastRequest(body.TargetPlayerId, body.ChosenPlayerIds, body.DeclaredNumber, body.InvokedCardName);
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellCasting.Cast(snap, roundId, player, HeldFrom(snap, player), request, new RandomDieRoller()),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound, LoadViewer: true), ct);
            return Results.Ok(new CastResponse(outcome.Result, outcome.Version));
        })
        .Produces<CastResponse>().WithName("castSpellCard");

        app.MapPut("/rounds/{roundId:guid}/casts/{castId:guid}/target", async (Guid roundId, Guid castId, SetTargetRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => SpellCasting.SetTarget(snap, roundId, castId, player, body.TargetPlayerId)
                    .AndThenAdvance(snap, roundId, AdvanceRound.Entry.Advance, new RandomDieRoller()),
                new CommandOptions(MissingRefusal: Refusals.CastNotFound), ct);
            return Results.Ok(new RoundCommandEndpoints.CommandResponse(outcome.Version));
        })
        .Produces<RoundCommandEndpoints.CommandResponse>().WithName("setSpellCastTarget");

        app.MapPost("/rounds/{roundId:guid}/active-effects/{effectId:guid}/end", async (Guid roundId, Guid effectId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
            {
                var effect = await Effect(ctx.Session, effectId, ct);
                return SpellCasting.EndEffect(ctx.Snapshot, roundId, ctx.Actor, HeldFrom(ctx.Snapshot, ctx.Actor), effectId, effect, new RandomDieRoller());
            }, new CommandOptions(MissingRefusal: Refusals.RoundNotFound, LoadViewer: true), ct);
            return Results.Ok(new RoundCommandEndpoints.CommandResponse(outcome.Version));
        })
        .Produces<RoundCommandEndpoints.CommandResponse>().WithName("endActiveEffect");
        return app;
    }

    internal static HeldCard? HeldFrom(RoundSnapshot? s, string player) =>
        s?.DeckInstances.FirstOrDefault(d => d.HeldByPlayer == player && d.Location == "held") is { } h
            ? new HeldCard(h.Id, h.CardId) : null;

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
