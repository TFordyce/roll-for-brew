using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Rolls;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Api.Draws;

/// <summary>Spell draws (spec #533, slice 4). Each runs through <see cref="RoomStore.Command{T}"/>.
/// Deck claims keep <c>for update skip locked</c> (ADR 0010); Draw Redirect and card-landing
/// decisions live in pure <see cref="DrawLanding"/> and persist through <see cref="WritePersister"/>.</summary>
public static class DrawEndpoints
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    public sealed record RecordDrawRequest(string Trigger);
    public sealed record ManualDrawRequest(Guid CardId);
    public sealed record DrawAsRequest(string Trigger, string PlayerId, Guid? CardId);

    /// <summary><paramref name="InstanceId"/> is null when nothing was drawn (an empty deck).</summary>
    public sealed record DrawResponse(Guid? InstanceId, bool NeedsSwapDecision, long Version);

    public static IEndpointRouteBuilder MapDraws(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds/{roundId:guid}/pending-draw", async (Guid roundId, RecordDrawRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var outcome = await store.Command(roundId, http.GetCaller(),
                (snap, player) => DrawLanding.RecordCritDraw(snap!, roundId, player, body.Trigger),
                new CommandOptions(MissingRefusal: Refusals.RoundNotFound, LoadViewer: true), ct);
            return Results.Ok(new RoundCommandEndpoints.CommandResponse(outcome.Version));
        })
        .Produces<RoundCommandEndpoints.CommandResponse>().WithName("recordPendingSpellDraw");

        app.MapPost("/rounds/{roundId:guid}/draws", (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            DrawPending(http, store, roundId, cardId: null, ct))
            .Produces<DrawResponse>().WithName("drawPendingSpellCard");

        app.MapPost("/rounds/{roundId:guid}/draws/manual", (Guid roundId, ManualDrawRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            DrawPending(http, store, roundId, body.CardId, ct))
            .Produces<DrawResponse>().WithName("drawPendingSpellCardManual");

        app.MapPost("/rounds/{roundId:guid}/draws/as", (Guid roundId, DrawAsRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            DrawAs(http, store, roundId, body, ct))
            .Produces<DrawResponse>().WithName("drawSpellCardAs");
        return app;
    }

    /// <summary>The caller's Pending Spell Draw for the round: a random card, or the named one
    /// ("I drew this IRL"). The pending row goes once a card is claimed, or when the deck is empty;
    /// a named card that is not in the deck keeps it, so the player can retry.</summary>
    private static async Task<IResult> DrawPending(
        HttpContext http, RoomStore store, Guid roundId, Guid? cardId, CancellationToken ct)
    {
        var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
        {
            var snap = ctx.Snapshot!;
            var player = ctx.Actor;
            var trigger = snap.PendingDraws.FirstOrDefault(d => d.RoundId == roundId && d.PlayerId == player)?.Trigger
                ?? throw Refusals.NoPendingSpellDraw.Exception("caller has no pending spell draw for this round");
            if (snap.DeckInstances.Any(d => d.HeldByPlayer == player && d.Location == "pending_swap"))
                throw Refusals.PendingSwapDecisionOpen.Exception("player already has a pending keep-or-swap decision");

            var instance = await Claim(ctx.Session, cardId, ct);
            LiveDrawMark? mark = null;
            string? beneficiaryFreeSlot = null;
            if (instance is not null)
            {
                mark = await DrawRedirects.LockNextDrawMark(ctx.Session, player, ct);
                if (mark is not null)
                    beneficiaryFreeSlot = await DrawRedirects.FreeHandSlot(ctx.Session, mark.BeneficiaryId, ct);
            }
            var drawerHeld = snap.DeckInstances.FirstOrDefault(d => d.HeldByPlayer == player && d.Location == "held")?.Id;
            var land = DrawLanding.LandDrawnCard(player, instance, trigger, mark, beneficiaryFreeSlot, drawerHeld);
            IReadOnlyList<Write> writes = [new DeletePendingSpellDraw(roundId, player), .. land.Writes];
            return new Decision<(Guid? InstanceId, bool NeedsSwap)>(writes, Changed, (instance, land.NeedsSwapDecision));
        }, new CommandOptions(MissingRefusal: Refusals.RoundNotFound, LoadViewer: true), ct);
        return Results.Ok(new DrawResponse(outcome.Result.InstanceId, outcome.Result.NeedsSwap, outcome.Version!.Value));
    }

    /// <summary>The Test Room puppet path's crit: an admin draws now for another player, with no
    /// pending row. The crit's recipient comes from <see cref="DrawLanding.ResolveCritRedirect"/>.</summary>
    private static async Task<IResult> DrawAs(
        HttpContext http, RoomStore store, Guid roundId, DrawAsRequest body, CancellationToken ct)
    {
        var outcome = await store.Command(roundId, http.GetCaller(), async ctx =>
        {
            await RollEndpoints.RequireAdmin(ctx.Session, ct);
            if (!ctx.Round!.IsTest)
                throw Refusals.RoundNotInTestRoom.Exception("round is not in the Test Room");
            DrawLanding.RequireTrigger(body.Trigger);
            if (await Scalar(ctx.Session, ct, "select exists (select 1 from public.players where id = @id)", ("id", body.PlayerId)) is not true)
                throw Refusals.TargetPlayerNotFound.Exception("target player not found");

            var snap = ctx.Snapshot!;
            var crit = DrawLanding.ResolveCritRedirect(snap, roundId, body.PlayerId);
            var recipient = crit.Recipient;
            var recipientHand = recipient == body.PlayerId
                ? new PlayerHandState(
                    snap.DeckInstances.FirstOrDefault(d => d.HeldByPlayer == recipient && d.Location == "held")?.Id,
                    snap.DeckInstances.Any(d => d.HeldByPlayer == recipient && d.Location == "pending_swap"))
                : await DrawRedirects.PlayerHand(ctx.Session, recipient, ct);
            if (recipientHand.HasPendingSwap)
                throw Refusals.PendingSwapDecisionOpen.Exception("player already has a pending keep-or-swap decision");

            var instance = await Claim(ctx.Session, body.CardId, ct);
            LiveDrawMark? mark = null;
            string? beneficiaryFreeSlot = null;
            if (instance is not null)
            {
                mark = await DrawRedirects.LockNextDrawMark(ctx.Session, recipient, ct);
                if (mark is not null)
                    beneficiaryFreeSlot = await DrawRedirects.FreeHandSlot(ctx.Session, mark.BeneficiaryId, ct);
            }
            var land = DrawLanding.LandDrawnCard(recipient, instance, body.Trigger, mark, beneficiaryFreeSlot, recipientHand.HeldInstanceId);
            IReadOnlyList<Write> writes = [.. crit.Writes, .. land.Writes];
            return new Decision<(Guid? InstanceId, bool NeedsSwap)>(writes, Changed, (instance, land.NeedsSwapDecision));
        }, new CommandOptions(MissingRefusal: Refusals.RoundNotFound, ViewerOverride: body.PlayerId, ResolveActor: false, AlwaysAnnounce: true), ct);
        return Results.Ok(new DrawResponse(outcome.Result.InstanceId, outcome.Result.NeedsSwap, outcome.Version!.Value));
    }

    /// <summary>Claims one in-deck instance (the named card's, or any at random). Skip-locked, so
    /// two concurrent draws never claim one instance and neither waits on the other.</summary>
    private static async Task<Guid?> Claim(StoreSession s, Guid? cardId, CancellationToken ct)
    {
        if (cardId is null)
            return await Scalar(s, ct, """
                select id from public.spell_deck_instances
                 where location = 'in_deck'
                 order by random()
                 limit 1
                   for update skip locked
                """) as Guid?;
        return await Scalar(s, ct, """
            select id from public.spell_deck_instances
             where card_id = @card and location = 'in_deck'
             limit 1
               for update skip locked
            """, ("card", cardId.Value)) as Guid?
            ?? throw Refusals.CardNotInDeck.Exception("that card is not currently in the deck");
    }

    private static async Task<object?> Scalar(StoreSession s, CancellationToken ct, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync(ct) is { } v and not DBNull ? v : null;
    }
}
