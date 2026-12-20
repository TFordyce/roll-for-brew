using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.RoomView;

/// <summary>
/// Projects a <see cref="RoundSnapshot"/> plus loader <see cref="ViewExtras"/> directly into
/// <see cref="RoomViewResponse"/> for one viewer, computing each viewer section once with its gating in place.
/// </summary>
public static class RoomViewProjector
{
    public static RoomViewResponse Project(RoundSnapshot snapshot, long version, string viewerId, ViewExtras extras)
    {
        var s = snapshot;
        var me = viewerId;
        var x = extras;
        var room = s.Rooms.Single(rm => rm.Id == s.RoomId);

        // Only a room member, or an Admin in the Test Room, may read the room view.
        if (!(x.ViewerIsAdmin && room.IsTest) && !s.RoomPlayers.Any(rp => rp.RoomId == s.RoomId && rp.PlayerId == me))
            throw Refusals.NotRoomMember.Exception("get_room_active_effects: caller is not a member of this room");

        var players = x.Players.ToDictionary(p => p.Id);
        PlayerInfo? P(string id) => players.GetValueOrDefault(id);
        string NameOf(string id) => P(id) is { } p ? p.DisplayName ?? p.Email ?? "" : "";
        var modifiers = s.RoomPlayers.Where(rp => rp.RoomId == s.RoomId).ToDictionary(rp => rp.PlayerId, rp => rp.Modifier);
        int Mod(string id) => modifiers.GetValueOrDefault(id);

        var cardsById = s.SpellCards.ToDictionary(c => c.Id);
        var instancesById = s.DeckInstances.ToDictionary(i => i.Id);
        SpellCardRow? CardOfInstance(Guid instanceId) =>
            instancesById.TryGetValue(instanceId, out var inst) && cardsById.TryGetValue(inst.CardId, out var card) ? card : null;

        var active = s.Rounds.SingleOrDefault(rd => rd.RoomId == s.RoomId && rd.Status is "open" or "closed");
        var isOpen = active?.Status == "open";
        var isClosed = active?.Status == "closed";
        var layer = active?.CurrentLayer ?? 0;
        var isTiePhase = isClosed && layer > 0;
        var joinedIds = active is null
            ? []
            : s.RoundParticipants.Where(p => p.RoundId == active.Id).Select(p => p.PlayerId).ToHashSet();

        // Active effect badges as of the room's latest round.
        var latestRound = s.Rounds.Where(rd => rd.RoomId == s.RoomId)
            .OrderByDescending(rd => rd.StartedAt).ThenBy(rd => rd.Id, DomainJson.UuidOrder).FirstOrDefault();
        IReadOnlyList<ActiveEffectRow> latestLive = latestRound is null ? [] : ActiveEffects.AsOf(s, s.RoomId, latestRound.Id);
        var badges = latestLive
            .Select(e => (Effect: e, Card: cardsById.GetValueOrDefault(e.CardId)))
            .Where(t => t.Card?.Polarity is not null)
            .GroupBy(t => t.Effect.TargetPlayerId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<EffectBadge>)g
                .Select(t => new EffectBadge(t.Effect.Id, t.Card!.Name, t.Card.Tier, t.Card.Polarity!, t.Effect.RoundsRemaining)).ToList());

        // Live effects as of the active round (reuses latestLive whenever active IS the latest round).
        IReadOnlyList<ActiveEffectRow>? activeLiveCache = active is not null && latestRound?.Id == active.Id ? latestLive : null;
        IReadOnlyList<ActiveEffectRow> ActiveLive() =>
            active is null ? [] : activeLiveCache ??= ActiveEffects.AsOf(s, s.RoomId, active.Id);

        var roster = s.RoomPlayers.Where(rp => rp.RoomId == s.RoomId)
            .OrderByDescending(rp => rp.Modifier).ThenBy(rp => rp.PlayerId, StringComparer.Ordinal)
            .Select(rp => new RosterEntry(rp.PlayerId, P(rp.PlayerId)?.DisplayName, P(rp.PlayerId)?.Email,
                P(rp.PlayerId)?.AvatarUrl, rp.Modifier, P(rp.PlayerId)?.IsTest ?? false,
                badges.GetValueOrDefault(rp.PlayerId) ?? [], joinedIds.Contains(rp.PlayerId)))
            .ToList();

        var rolls = active is null
            ? new List<RollRow>()
            : s.Rolls.Where(ro => ro.RoundId == active.Id && ro.Generation == active.ReplayGeneration).ToList();
        var namesByPlayerId = roster.Select(e => (e.PlayerId, Name: e.DisplayName ?? e.Email))
            .Where(t => t.Name is not null)
            .ToDictionary(t => t.PlayerId, t => t.Name!);
        var rolledThisLayer = rolls.Where(ro => ro.Layer == layer).Select(ro => ro.PlayerId).ToHashSet();
        IReadOnlyList<ParticipantView> ParticipantsOf(Guid roundId) =>
            s.RoundParticipants.Where(p => p.RoundId == roundId).OrderBy(p => p.DeclaredAt).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => new ParticipantView(p.PlayerId, P(p.PlayerId)?.DisplayName, P(p.PlayerId)?.Email,
                    P(p.PlayerId)?.AvatarUrl, Mod(p.PlayerId), p.DeclaredAt, p.ExcludedAt,
                    active?.Id == roundId && rolledThisLayer.Contains(p.PlayerId)))
                .ToList();
        IReadOnlyList<ParticipantView> participants = active is null ? [] : ParticipantsOf(active.Id);
        var hasDeclared = participants.Any(p => p.PlayerId == me);
        var isStarter = active?.StartedBy == me;
        IReadOnlyList<TiedParticipantView> tied = active is not null && isTiePhase
            ? s.RoundLayerParticipants.Where(p => p.RoundId == active.Id && p.Layer == layer)
                .OrderBy(p => p.EnteredAt).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => new TiedParticipantView(p.PlayerId, P(p.PlayerId)?.DisplayName, P(p.PlayerId)?.Email,
                    P(p.PlayerId)?.AvatarUrl, Mod(p.PlayerId), p.ExcludedAt, rolledThisLayer.Contains(p.PlayerId)))
                .ToList()
            : [];
        var isTied = tied.Any(t => t.PlayerId == me);

        var canClose = isOpen && isStarter && participants.Count >= 2;
        var canDeclareLate = isClosed && !hasDeclared && rolls.Count == 0;

        int? OwnRollAt(int l) => rolls.Where(ro => ro.PlayerId == me && ro.Layer == l).Select(ro => (int?)ro.Value).FirstOrDefault();
        int? OwnDiscardedAt(int l) => rolls.Where(ro => ro.PlayerId == me && ro.Layer == l).Select(ro => ro.DiscardedValue).FirstOrDefault();
        int? ownRoll = active is null ? null
            : isTiePhase ? (isTied ? OwnRollAt(layer) : null)
            : isClosed && hasDeclared ? OwnRollAt(0) : null;
        int? layerZeroOwnRoll = !isTiePhase ? ownRoll : isClosed && hasDeclared ? OwnRollAt(0) : null;
        int? layerZeroOwnDiscardedRoll = active is not null && isClosed && hasDeclared ? OwnDiscardedAt(0) : null;

        // Closed Layer-0 state: Brewmageddon Compelled Cast step, expected rollers, Revolt Pick, closed window timestamp.
        var compelledRound = isClosed && layer == 0 ? active : null;
        CompelledCastRow? myCompelled = null;
        IReadOnlyList<string> stepWaiting = [];
        DateTimeOffset? stepEndedAt = null;
        DateTimeOffset? layerZeroWindowClosedAt = null;
        if (compelledRound is not null)
        {
            var outstanding = Compelled.OutstandingCompulsions(s, compelledRound.Id);
            stepWaiting = [.. outstanding.Where(o => o.CastingTime == "A").Select(o => o.Player).Order(StringComparer.Ordinal)];
            stepEndedAt = StallCheck.CompelledStepEndedAt(s, compelledRound.Id);
            foreach (var o in outstanding.Where(o => o.Player == me))
            {
                if (o.Instance is not { } instance || CardOfInstance(instance) is not { } card) continue;
                if (s.SpellCasts.FirstOrDefault(c => c.Id == o.CompelledBy) is not { } bm) continue;
                myCompelled = new CompelledCastRow(o.CastingTime!, card.Name, bm.CasterId);
                break;
            }
            layerZeroWindowClosedAt = StallCheck.LayerZeroWindowClosedAt(s, compelledRound.Id);
        }

        IReadOnlyList<string> expectedRollerIds = isClosed && !(layer == 0 && stepWaiting.Count > 0)
            ? [.. LayerReadiness.Of(s, active!.Id, layer).ExpectedRollerIds.OrderBy(i => i, StringComparer.Ordinal)]
            : [];
        var revoltPicker = compelledRound is not null && RoundQueries.OutstandingRevoltCasts(s, compelledRound.Id).Count > 0
            ? RoundQueries.RevoltPicker(s, compelledRound.Id, stepWaiting.Count == 0 ? expectedRollerIds.Count : null)
            : null;

        var isExpectedToRoll = expectedRollerIds.Contains(me);
        var isPlayersTurn = isExpectedToRoll && ownRoll is null;
        var rollInputMode = isPlayersTurn ? x.RollInputMode ?? "in_app_only" : null;
        var needsRollInput = isPlayersTurn && !isTiePhase;

        var orderRound = active ?? s.Rounds.Where(rd => rd.RoomId == s.RoomId && rd.Status == "resolved")
            .OrderByDescending(rd => rd.ResolvedAt).FirstOrDefault();
        var orderRoundId = orderRound?.Id;
        IReadOnlyList<MenuEntryView> menu = orderRoundId is null
            ? []
            : x.Menu.Select(m => new MenuEntryView(m.PlayerId, m.DrinkType, m.Milk, m.Sugar, m.Decaf, m.NoPreferenceSet)).ToList();
        IReadOnlyList<ParticipantView> menuParticipants = active is not null ? participants
            : orderRoundId is { } oid ? ParticipantsOf(oid) : [];
        var myOrderForRound = orderRoundId is null ? null : x.MyOrderForRound;
        var myMostRecent = orderRoundId is not null && myOrderForRound is null ? x.MyMostRecentOrder : null;
        var defaultDrink = myOrderForRound ?? myMostRecent;

        // Viewer's hand (held first, then pending_swap).
        var held = BuildHeldCards(s, me);
        bool Holds(string name) => held.Any(c => c.Location == "held" && c.CardName == name);
        var heldCard = held.FirstOrDefault(c => c.Location == "held");
        var heldReaction = held.FirstOrDefault(c => c.Location == "held" && c.CastingTime == "R");
        var castWindowOpenForAction = active is not null && (isOpen || myCompelled?.CastingTime == "A");

        var pendingDraw = x.MyPendingSpellDraw is { } d
            ? new PendingSpellDrawView(d.RoundId, d.Trigger, d.OtherCount, s.SpellCards
                .OrderBy(c => c.Tier, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => c.Name).ToList())
            : null;

        IReadOnlyList<PendingCastRow> pendingCasts = isClosed ? BuildPendingCasts(s, active!.Id, me, CardOfInstance) : [];
        IReadOnlyList<PendingDieRow> pendingDice = active is null ? [] : BuildPendingDice(s, active.Id, me, CardOfInstance);
        var spellDieMode = pendingDice.Count > 0 ? x.RollInputMode ?? "in_app_only" : null;

        // Action-card pickers: only computed when the Action cast window is open and the viewer holds the relevant card.
        IReadOnlyList<DispellableRow> dispellable = castWindowOpenForAction
            ? BuildDispellable(s, ActiveLive(), cardsById, me, NameOf)
            : [];
        IReadOnlyList<string> heist = castWindowOpenForAction && Holds("Tea Heist")
            ? BuildHeistTargets(s, active!.Id, me)
            : [];
        LastDripPreviewRow? lastDrip = castWindowOpenForAction && Holds("Last Drip")
            ? BuildLastDripPreview(s, active!.Id)
            : null;

        // Open Reaction Window: only computed when the round is closed and a window is open.
        ReactionView? reaction = null;
        if (isClosed && ReactionWindows.NewestOpen(s, active!.Id) is { } openWindow)
        {
            reaction = BuildReactionView(
                s, active.Id, openWindow, me, players, NameOf, CardOfInstance, ActiveLive, myCompelled?.CastingTime == "R");
        }

        var compelledView = compelledRound is null ? null : new CompelledCastView(myCompelled, compelledRound.Id,
            stepWaiting.Where(id => id != me).ToList(), stepEndedAt);

        // Pending Round Replay comes directly from RoundSnapshot.PendingReplays (no duplicate loader query).
        var pendingReplay = s.PendingReplays.Where(pr => pr.RoomId == s.RoomId).OrderBy(pr => pr.CreatedAt).FirstOrDefault();
        var replay = pendingReplay is { } pr
            ? new PendingReplayView(pr.RoundId, pr.CasterId, P(pr.CasterId)?.DisplayName, pr.CasterId == me, pr.CreatedAt)
            : null;

        var rateable = x.Rateable is { } rt
            ? new RateableRoundView(rt.RoundId, rt.BrewerDisplayName, rt.BrewerEmail, rt.ResolvedAt, rt.MyScore)
            : null;

        IReadOnlyList<HistoryEntry> history = room.IsTest
            ? []
            : s.Rounds.Where(rd => rd.RoomId == s.RoomId && rd.Status == "resolved" && rd.BrewerId is not null)
                .OrderByDescending(rd => rd.ResolvedAt)
                .Select(rd => new HistoryEntry(rd.Id, rd.ResolvedAt, rd.CupsMade, rd.BrewerId,
                    P(rd.BrewerId!)?.DisplayName ?? P(rd.BrewerId!)?.Email))
                .ToList();

        var layerEntered = active is not null && layer > 0
            ? s.RoundLayerParticipants.Where(p => p.RoundId == active.Id && p.Layer == layer).Select(p => (DateTimeOffset?)p.EnteredAt).Min()
            : null;
        var deadline = StallDeadline.Next(new StallClockInput(
            s.DbNow, active?.Status, active?.StartedAt, active?.ClosedAt, layer, layerEntered,
            layer == 0 && stepWaiting.Count > 0, stepEndedAt, layerZeroWindowClosedAt,
            reaction?.SkipVote?.PollRoundStartedAt, pendingReplay?.CreatedAt));

        var panels = new Panels(
            BrewRating: rateable is not null,
            Menu: orderRoundId is not null,
            SpellDrawChoice: pendingDraw is not null,
            RoundReplayPrompt: replay is not null,
            PendingSpellDie: active is not null && spellDieMode is not null,
            CompelledCast: compelledRound is not null,
            TeaPartyRevolt: active is not null && revoltPicker is not null,
            SpellCards: true,
            TieBanner: isTiePhase && tied.Count > 0,
            RoundReveal: isClosed,
            LateDeclare: canDeclareLate,
            WhosIn: isOpen,
            RollInput: needsRollInput && rollInputMode is not null,
            ReactionBanner: active is not null && reaction is not null,
            IdleRoom: active is null);

        var activeView = active is null ? null : new ActiveRoundView(active.Id, active.StartedBy, active.Status, active.StartedAt,
            active.ClosedAt, layer, isTiePhase, participants, tied,
            rolledThisLayer.OrderBy(i => i, StringComparer.Ordinal).ToList(), expectedRollerIds);

        return new RoomViewResponse(
            version,
            new RoomPart(s.RoomId, room.IsTest, roster, activeView, history, deadline, s.DbNow, namesByPlayerId),
            new ViewerPart(
                me, hasDeclared, isStarter,
                CanDeclare: isOpen && !hasDeclared,
                CanWithdraw: isOpen && hasDeclared && !isStarter,
                CanClose: canClose,
                NeedMoreToClose: isOpen && isStarter ? Math.Max(0, 2 - participants.Count) : 0,
                CanDeclareLate: canDeclareLate,
                CanStartRound: active is null,
                IsTied: isTied, OwnRoll: ownRoll, LayerZeroOwnRoll: layerZeroOwnRoll, LayerZeroOwnDiscardedRoll: layerZeroOwnDiscardedRoll,
                IsExpectedToRoll: isExpectedToRoll, IsPlayersTurnToRoll: isPlayersTurn, NeedsRollInput: needsRollInput,
                RollInputMode: rollInputMode,
                OrderRoundId: orderRoundId, MyOrderForRound: myOrderForRound, MyMostRecentOrder: myMostRecent,
                DefaultDrinkType: defaultDrink, OrderCue: orderRoundId is not null && myOrderForRound is null,
                Menu: menu, MenuParticipants: menuParticipants, RateableRound: rateable,
                HeldCards: held, HeldCard: heldCard, HeldReactionCard: heldReaction, PendingSpellDraw: pendingDraw,
                PendingCasts: pendingCasts, PendingSpellDice: pendingDice, SpellDieRollInputMode: spellDieMode,
                CompelledCast: compelledView, TeaPartyRevoltPickerId: revoltPicker,
                DispellableEffects: dispellable, HeistTargetIds: heist, LastDripPreview: lastDrip,
                Reaction: reaction, PendingRoundReplay: replay, Panels: panels));
    }

    /// <summary>A card with exactly one effect row reports its kind; any other has none.</summary>
    private static SpellCardEffectRow? SoleEffect(RoundSnapshot s, Guid cardId)
    {
        var effects = s.SpellCardEffects.Where(e => e.CardId == cardId).Take(2).ToList();
        return effects.Count == 1 ? effects[0] : null;
    }

    private static IReadOnlyList<HeldCard> BuildHeldCards(RoundSnapshot s, string viewer) =>
        [.. from i in s.DeckInstances
            where i.HeldByPlayer == viewer && i.Location is "held" or "pending_swap"
            join c in s.SpellCards on i.CardId equals c.Id
            orderby i.Location == "held" ? 0 : 1, i.Id
            select new HeldCard(i.Id, i.Location, c.Name, c.CastingTime, c.Target, c.Tier, c.EffectText,
                SoleEffect(s, c.Id)?.EffectKind, c.Edition!)];

    private static IReadOnlyList<PendingCastRow> BuildPendingCasts(
        RoundSnapshot s, Guid roundId, string viewer, Func<Guid, SpellCardRow?> cardOf) =>
        [.. s.SpellCasts
            .Where(c => c.RoundId == roundId && c.CasterId == viewer && c.TargetPending
                && c.TargetRole is not ("TABLE" or "ALL_OTHER_PLAYERS"))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: cardOf(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new PendingCastRow(t.Cast.Id, t.Card!.Name, t.Card.Target))];

    private static IReadOnlyList<PendingDieRow> BuildPendingDice(
        RoundSnapshot s, Guid roundId, string viewer, Func<Guid, SpellCardRow?> cardOf) =>
        [.. s.SpellCasts
            .Where(c => c.RoundId == roundId && c.TargetPlayerId == viewer && c.EffectKind == "dice_modifier"
                && !c.CastInputs.Has("dice_roll"))
            .OrderBy(c => c.CastAt).ThenBy(c => c.Seq)
            .Select(c => (Cast: c, Card: cardOf(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new PendingDieRow(t.Cast.Id, t.Card!.Name, t.Cast.EffectParams.Text("dice")!))];

    private static IReadOnlyList<DispellableRow> BuildDispellable(
        RoundSnapshot s, IReadOnlyList<ActiveEffectRow> live, Dictionary<Guid, SpellCardRow> cardsById,
        string viewer, Func<string, string> nameOf)
    {
        var held = s.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == viewer && i.Location == "held");
        if (held is null || SoleEffect(s, held.CardId) is not { EffectKind: "dispel" } effect) return [];
        var tiers = ((JsonElement?)effect.EffectParams).Get("tiers").Items()
            .Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : t.GetRawText()).ToHashSet();

        return [.. live
            .Where(e => !e.IsUndispellable)
            .Select(e => (Effect: e, Card: cardsById.GetValueOrDefault(e.CardId)))
            .Where(t => t.Card is not null && tiers.Contains(t.Card.Tier))
            .Select(t => new DispellableRow(t.Effect.Id, t.Effect.TargetPlayerId, nameOf(t.Effect.TargetPlayerId), t.Card!.Name, t.Card.Tier))];
    }

    private static IReadOnlyList<string> BuildHeistTargets(RoundSnapshot s, Guid roundId, string viewer) =>
        [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.PlayerId != viewer
                && s.DeckInstances.Any(i => i.HeldByPlayer == p.PlayerId && i.Location == "held"))
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];

    private static LastDripPreviewRow BuildLastDripPreview(RoundSnapshot s, Guid roundId)
    {
        var drip = RoundQueries.LastDripTarget(s, roundId);
        return new LastDripPreviewRow(drip.TargetPlayerId, drip.Reason,
            [.. drip.PassedOver.Select(p => new PassedOverRow(p.PlayerId, p.Reason))]);
    }

    private static ReactionView BuildReactionView(
        RoundSnapshot s, Guid roundId, ReactionWindowRow w, string viewer,
        Dictionary<string, PlayerInfo> playersById, Func<string, string> nameOf,
        Func<Guid, SpellCardRow?> cardOf, Func<IReadOnlyList<ActiveEffectRow>> activeLive, bool compelled)
    {
        var waiting = ReactionWindows.WaitingOn(s, roundId, w);
        var pending = waiting
            .Select(id => new PendingPlayerRow(id, playersById.TryGetValue(id, out var p) ? p.DisplayName ?? p.Email ?? id : id))
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
            .ToList();

        var votes = s.SkipVotes.Where(v => v.WindowId == w.Id && v.PollRound == w.PollRound).ToList();
        var waitedOn = waiting.Contains(viewer);
        var isActive = s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == viewer && p.ExcludedAt is null);
        var skip = new SkipVoteRow(w.PollRoundStartedAt, votes.Count, ReactionWindows.SkipThreshold(s, roundId),
            votes.Any(v => v.PlayerId == viewer), isActive && !waitedOn, waitedOn);

        var openWindows = s.Windows.Where(win => win.RoundId == roundId && win.Status == "open").Select(win => win.Id).ToHashSet();
        IReadOnlyList<ReactionStackRow> stack = [.. s.SpellCasts
            .Where(c => (c.ReactionWindowId is { } wid && openWindows.Contains(wid) && !c.CastInputs.Has("courage_token_cast_id"))
                || (c.RoundId == roundId && c.EffectKind == "compel_cast" && openWindows.Count > 0))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: cardOf(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new ReactionStackRow(t.Cast.Id, t.Card!.Name, t.Cast.CasterId, nameOf(t.Cast.CasterId),
                t.Card.Target, t.Cast.Negated, t.Cast.ParentCastId, t.Cast.Seq))];

        IReadOnlyList<CourageTokenRow> tokens = w.Layer == 0
            ? [.. activeLive().Where(e => e.EffectKind == "courage_token" && e.TargetPlayerId == viewer)
                .Select(e => new CourageTokenRow(e.Id, e.CasterId, nameOf(e.CasterId),
                    ((JsonElement?)e.EffectParams).Text("dice") ?? "1d6"))]
            : [];

        return new ReactionView(
            w.Id, w.Layer, w.PollRound,
            ReactionWindows.IsReactionSource(s, roundId, viewer),
            ReactionWindows.HasPassed(s, w.Id, w.PollRound, viewer),
            stack, pending, skip, tokens, compelled,
            [.. stack.OrderByDescending(e => e.Seq)]);
    }
}
