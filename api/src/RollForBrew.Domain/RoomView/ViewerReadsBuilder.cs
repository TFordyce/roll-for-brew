using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.RoomView;

/// <summary>
/// The viewer's reads for the room view, from the snapshot (#665). Each one ports the SQL read of
/// the same name that <c>RoomViewLoader</c> called until then, row for row. Where SQL left the
/// order to the plan, the order here is the one the rules use (cast <c>seq</c>, effect
/// <c>created_at</c>). The snapshot must be the viewer's (<c>LoadForViewer</c>), so the viewer's
/// hand and the effects carried onto the room's players are in it.
/// </summary>
public static class ViewerReadsBuilder
{
    /// <param name="viewer">The actor in this room: the Acting As player in the Test Room.</param>
    /// <param name="viewerIsAdmin"><c>players.is_admin</c> of <paramref name="viewer"/>.</param>
    /// <param name="pendingSpellDraw">get_my_pending_spell_draw: the real caller's, read by the loader.</param>
    public static ViewerReads Build(
        RoundSnapshot s, string viewer, bool viewerIsAdmin, IReadOnlyList<PlayerInfo> players, PendingSpellDrawRow? pendingSpellDraw)
    {
        var names = players.ToDictionary(p => p.Id, p => p.DisplayName ?? p.Email ?? "");
        string NameOf(string id) => names.GetValueOrDefault(id) ?? "";

        var badges = RoomActiveEffects(s, viewer, viewerIsAdmin);
        var active = s.Rounds.SingleOrDefault(r => r.RoomId == s.RoomId && r.Status is "open" or "closed");
        if (active is null)
            return ViewerReads.Empty with { HeldCards = HeldCards(s, viewer), PendingSpellDraw = pendingSpellDraw, EffectBadges = badges };

        var closed = active.Status == "closed";
        var live = new Lazy<IReadOnlyList<ActiveEffectRow>>(() => ActiveEffects.AsOf(s, s.RoomId, active.Id));
        var outstanding = new Lazy<IReadOnlyList<LayerReadiness.OutstandingCompulsion>>(
            () => LayerReadiness.OutstandingCompulsions(s, active.Id));

        return ViewerReads.Empty with
        {
            HeldCards = HeldCards(s, viewer),
            PendingSpellDraw = pendingSpellDraw,
            EffectBadges = badges,
            PendingDice = PendingDice(s, active.Id, viewer),
            Dispellable = Dispellable(s, live.Value, viewer, NameOf),
            HeistTargetIds = HeistTargets(s, active.Id, viewer),
            LastDripPreview = Holds(s, viewer, "Last Drip") ? LastDripTarget(s, active) : null,
            PendingCasts = closed ? PendingCasts(s, active.Id, viewer) : [],
            CompelledCast = closed ? CompelledCast(s, outstanding.Value, viewer) : null,
            CompelledStep = closed ? CompelledStep(s, active.Id, outstanding.Value) : null,
            RevoltPickerId = closed ? TeaPartyRevoltPicker(s, active) : null,
            ReactionStack = closed ? ReactionStack(s, active.Id, NameOf) : [],
            CourageTokens = closed ? CourageTokens(live.Value, viewer, NameOf) : [],
            ExpectedRollerIds = closed ? LayerReadiness.Of(s, active.Id, active.CurrentLayer).ExpectedRollerIds : [],
            LayerZeroWindowClosedAt = closed && active.CurrentLayer == 0 ? StallCheck.LayerZeroWindowClosedAt(s, active.Id) : null,
        };
    }

    private static SpellCardRow? CardOf(RoundSnapshot s, Guid instanceId) =>
        s.DeckInstances.FirstOrDefault(i => i.Id == instanceId) is { } i ? s.SpellCards.FirstOrDefault(c => c.Id == i.CardId) : null;

    /// <summary>A card with exactly one effect row reports its kind; any other has none.</summary>
    private static SpellCardEffectRow? SoleEffect(RoundSnapshot s, Guid cardId)
    {
        var effects = s.SpellCardEffects.Where(e => e.CardId == cardId).Take(2).ToList();
        return effects.Count == 1 ? effects[0] : null;
    }

    private static bool Holds(RoundSnapshot s, string player, string cardName) =>
        s.DeckInstances.Any(i => i.HeldByPlayer == player && i.Location == "held"
            && s.SpellCards.Any(c => c.Id == i.CardId && c.Name == cardName));

    /// <summary>get_my_spell_cards: the viewer's held and pending-swap cards, held first.</summary>
    private static IReadOnlyList<HeldCard> HeldCards(RoundSnapshot s, string viewer) =>
        [.. from i in s.DeckInstances
            where i.HeldByPlayer == viewer && i.Location is "held" or "pending_swap"
            join c in s.SpellCards on i.CardId equals c.Id
            orderby i.Location == "held" ? 0 : 1, i.Id
            select new HeldCard(i.Id, i.Location, c.Name, c.CastingTime, c.Target, c.Tier, c.EffectText,
                SoleEffect(s, c.Id)?.EffectKind, c.Edition!)];

    /// <summary>get_room_active_effects: the badges, live as of the room's latest round, with the
    /// rounds each has left. Only a room's player, or an admin in the Test Room, may read them.</summary>
    private static IReadOnlyList<EffectBadgeRow> RoomActiveEffects(RoundSnapshot s, string viewer, bool viewerIsAdmin)
    {
        var room = s.Rooms.Single(r => r.Id == s.RoomId);
        if (!(viewerIsAdmin && room.IsTest) && !s.RoomPlayers.Any(rp => rp.RoomId == s.RoomId && rp.PlayerId == viewer))
            throw new CommandRefusal("not_room_member", "get_room_active_effects: caller is not a member of this room");

        // No round yet means nothing can have been cast here, and nothing carries in without an as-of round.
        var latest = s.Rounds.Where(r => r.RoomId == s.RoomId)
            .OrderByDescending(r => r.StartedAt).ThenBy(r => r.Id, Jb.UuidOrder).FirstOrDefault();
        if (latest is null) return [];

        var rooms = s.Rooms.ToDictionary(r => r.Id);
        var rounds = s.Rounds.ToDictionary(r => r.Id);
        var casts = s.SpellCasts.ToDictionary(c => c.Id);

        // _rr_participated_rounds_elapsed, counted in rooms of this room's kind.
        int Elapsed(string player, DateTimeOffset? from, DateTimeOffset to)
        {
            if (from is null) return 0;
            var mine = s.RoundParticipants.Where(p => p.PlayerId == player).Select(p => p.RoundId).ToHashSet();
            return s.Rounds.Count(r => mine.Contains(r.Id) && rooms[r.RoomId].IsTest == room.IsTest
                && r.Status == "resolved" && r.StartedAt >= from && r.StartedAt < to);
        }

        int? RoundsLeft(ActiveEffectRow e, DateTimeOffset castRoundStarted)
        {
            if (ActiveEffects.Param(e.EffectParams, "participated_rounds_from_cast") is { } from)
                return Math.Max(int.Parse(from) - Elapsed(e.TargetPlayerId, castRoundStarted, latest.StartedAt), 0);
            if (ActiveEffects.Param(e.EffectParams, "participated_rounds_after_cast") is { } after)
            {
                DateTimeOffset? firstAfter = s.Rounds
                    .Where(r => rooms[r.RoomId].IsTest == room.IsTest && r.StartedAt > castRoundStarted)
                    .Select(r => (DateTimeOffset?)r.StartedAt).Min();
                return Math.Max(int.Parse(after) - Elapsed(e.TargetPlayerId, firstAfter, latest.StartedAt), 0);
            }
            if (e.RoundsRemaining is not { } remaining) return null;
            return Math.Max(remaining - Elapsed(e.TargetPlayerId, castRoundStarted, latest.StartedAt), 0);
        }

        return [.. from e in ActiveEffects.AsOf(s, s.RoomId, latest.Id)
            join c in s.SpellCards on e.CardId equals c.Id
            let src = casts[e.SourceCastId]
            select new EffectBadgeRow(e.Id, e.TargetPlayerId, c.Name, c.Tier, c.Polarity, RoundsLeft(e, rounds[src.RoundId].StartedAt))];
    }

    /// <summary>get_my_pending_spell_dice: dice cast on the viewer this round, not yet rolled, oldest first.</summary>
    private static IReadOnlyList<PendingDieRow> PendingDice(RoundSnapshot s, Guid roundId, string viewer) =>
        [.. s.SpellCasts
            .Where(c => c.RoundId == roundId && c.TargetPlayerId == viewer && c.EffectKind == "dice_modifier"
                && !c.CastInputs.Has("dice_roll"))
            .OrderBy(c => c.CastAt).ThenBy(c => c.Seq)
            .Select(c => (Cast: c, Card: CardOf(s, c.CardInstanceId)))
            .Where(x => x.Card is not null)
            .Select(x => new PendingDieRow(x.Cast.Id, x.Card!.Name, x.Cast.EffectParams.Text("dice")!))];

    /// <summary>get_dispellable_active_effects: with a Dispel held, the live effects of the tiers it
    /// names that are not undispellable.</summary>
    private static IReadOnlyList<DispellableRow> Dispellable(
        RoundSnapshot s, IReadOnlyList<ActiveEffectRow> live, string viewer, Func<string, string> nameOf)
    {
        // get_held_card_effect
        var held = s.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == viewer && i.Location == "held");
        if (held is null || SoleEffect(s, held.CardId) is not { EffectKind: "dispel" } effect) return [];
        var tiers = ((JsonElement?)effect.EffectParams).Get("tiers").Items().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : t.GetRawText()).ToHashSet();

        return [.. from e in live
            where !e.IsUndispellable
            join c in s.SpellCards on e.CardId equals c.Id
            where tiers.Contains(c.Tier)
            select new DispellableRow(e.Id, e.TargetPlayerId, nameOf(e.TargetPlayerId), c.Name, c.Tier)];
    }

    /// <summary>get_heist_targets: with Tea Heist held, the round's other players who hold a card.</summary>
    private static IReadOnlyList<string> HeistTargets(RoundSnapshot s, Guid roundId, string viewer)
    {
        if (!Holds(s, viewer, "Tea Heist")) return [];
        return [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.PlayerId != viewer
                && s.DeckInstances.Any(i => i.HeldByPlayer == p.PlayerId && i.Location == "held"))
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];
    }

    /// <summary>_last_drip_target: who Last Drip would make brew. The previous resolved round's
    /// highest Layer-0 roller, passing over anyone absent from this round or exempt from rolling in it.</summary>
    private static LastDripPreviewRow LastDripTarget(RoundSnapshot s, RoundRow round)
    {
        var prev = s.Rounds
            .Where(r => r.RoomId == round.RoomId && r.Status == "resolved" && r.Id != round.Id && r.StartedAt < round.StartedAt)
            .OrderByDescending(r => r.StartedAt).ThenBy(r => r.Id, Jb.UuidOrder)
            .FirstOrDefault();
        var passed = new List<PassedOverRow>();
        if (prev is null) return new LastDripPreviewRow(null, "no_previous_round", passed);

        var exempt = RollExemptions(s, round);
        foreach (var r in s.Rolls.Where(r => r.RoundId == prev.Id && r.Layer == 0)
                     .OrderByDescending(r => r.Value).ThenBy(r => r.ModifierSnapshot).ThenBy(r => r.PlayerId, StringComparer.Ordinal))
        {
            var absent = !s.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == r.PlayerId);
            if (!absent && !exempt.Contains(r.PlayerId)) return new LastDripPreviewRow(r.PlayerId, null, passed);
            passed.Add(new PassedOverRow(r.PlayerId, absent ? "absent" : "roll_exempt"));
        }
        return new LastDripPreviewRow(null, "no_eligible_roller", passed);
    }

    /// <summary>_rr_roll_exemptions: a counter only un-exempts once the Layer-0 window has closed.</summary>
    private static HashSet<string> RollExemptions(RoundSnapshot s, RoundRow round)
    {
        var ctx = new EvalContext(s, round, new NoDiceRoller());
        return [.. Rules.RollExemptions(ctx, ctx.Layer0WindowClosed ? Rules.CastLogResolution(ctx) : []).Select(e => e.Player)];
    }

    /// <summary>get_my_pending_casts: the viewer's casts this round still waiting on a target.</summary>
    private static IReadOnlyList<PendingCastRow> PendingCasts(RoundSnapshot s, Guid roundId, string viewer) =>
        [.. s.SpellCasts
            .Where(c => c.RoundId == roundId && c.CasterId == viewer && c.TargetPending
                && c.TargetRole is not ("TABLE" or "ALL_OTHER_PLAYERS"))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: CardOf(s, c.CardInstanceId)))
            .Where(x => x.Card is not null)
            .Select(x => new PendingCastRow(x.Cast.Id, x.Card!.Name, x.Card.Target))];

    /// <summary>get_my_compelled_cast: the first compulsion the viewer still owes Brewmageddon.</summary>
    private static CompelledCastRow? CompelledCast(
        RoundSnapshot s, IReadOnlyList<LayerReadiness.OutstandingCompulsion> outstanding, string viewer)
    {
        foreach (var o in outstanding.Where(o => o.Player == viewer))
        {
            if (o.Instance is not { } instance || CardOf(s, instance) is not { } card) continue;
            if (s.SpellCasts.FirstOrDefault(c => c.Id == o.CompelledBy) is not { } bm) continue;
            return new CompelledCastRow(o.CastingTime!, card.Name, bm.CasterId);
        }
        return null;
    }

    /// <summary>get_compelled_cast_step: who still owes a compelled Action cast, and when the last
    /// compelled Action cast or Forfeit landed.</summary>
    private static CompelledStepRow CompelledStep(
        RoundSnapshot s, Guid roundId, IReadOnlyList<LayerReadiness.OutstandingCompulsion> outstanding) =>
        new([.. outstanding.Where(o => o.CastingTime == "A").Select(o => o.Player).Order(StringComparer.Ordinal)],
            StallCheck.CompelledStepEndedAt(s, roundId));

    /// <summary>get_tea_party_revolt_picker: the lowest Layer-0 roller, once everyone has rolled,
    /// while a Revolt pick is outstanding.</summary>
    private static string? TeaPartyRevoltPicker(RoundSnapshot s, RoundRow round)
    {
        if (round is not { Status: "closed", CurrentLayer: 0 }) return null;
        var outstanding = s.SpellCasts.Any(c => c.RoundId == round.Id && c.EffectKind == "tea_maker_override"
            && c.EffectParams.Text("picker") == "lowest_roller" && !c.Negated && c.TargetPlayerId is null
            && !c.CastInputs.Has("revolt_pick_abandoned"));
        return outstanding ? SpellDice.RevoltPicker(s, round.Id) : null;
    }

    /// <summary>get_reaction_stack: the casts in the round's open window, and its Brewmageddon while
    /// one is open. A Courage Token spend is not a card on the stack.</summary>
    private static IReadOnlyList<ReactionStackRow> ReactionStack(RoundSnapshot s, Guid roundId, Func<string, string> nameOf)
    {
        var openWindows = s.Windows.Where(w => w.RoundId == roundId && w.Status == "open").Select(w => w.Id).ToHashSet();
        return [.. s.SpellCasts
            .Where(c => (c.ReactionWindowId is { } w && openWindows.Contains(w) && !c.CastInputs.Has("courage_token_cast_id"))
                || (c.RoundId == roundId && c.EffectKind == "compel_cast" && openWindows.Count > 0))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: CardOf(s, c.CardInstanceId)))
            .Where(x => x.Card is not null)
            .Select(x => new ReactionStackRow(x.Cast.Id, x.Card!.Name, x.Cast.CasterId, nameOf(x.Cast.CasterId),
                x.Card.Target, x.Cast.Negated, x.Cast.ParentCastId, x.Cast.Seq))];
    }

    /// <summary>get_my_courage_tokens: the viewer's live, unspent Courage Tokens, oldest first.</summary>
    private static IReadOnlyList<CourageTokenRow> CourageTokens(
        IReadOnlyList<ActiveEffectRow> live, string viewer, Func<string, string> nameOf) =>
        [.. live.Where(e => e.EffectKind == "courage_token" && e.TargetPlayerId == viewer)
            .Select(e => new CourageTokenRow(e.Id, e.CasterId, nameOf(e.CasterId),
                ((JsonElement?)e.EffectParams).Text("dice") ?? "1d6"))];
}
