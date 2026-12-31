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
        var room = snapshot.Rooms.Single(rm => rm.Id == snapshot.RoomId);

        // Only a room member, or an Admin in the Test Room, may read the room view.
        if (!(extras.ViewerIsAdmin && room.IsTest) && !snapshot.RoomPlayers.Any(rp => rp.RoomId == snapshot.RoomId && rp.PlayerId == viewerId))
            throw Refusals.NotRoomMember.Exception("get_room_active_effects: caller is not a member of this room");

        var ctx = new ProjectContext(snapshot, room, viewerId, extras);
        var roster = BuildRoster(ctx);
        var namesByPlayerId = roster
            .Select(e => (e.PlayerId, Name: e.DisplayName ?? e.Email))
            .Where(t => t.Name is not null)
            .ToDictionary(t => t.PlayerId, t => t.Name!);

        var round = BuildRoundState(ctx);
        var compelled = BuildCompelledState(ctx, round);
        var rollState = BuildRollState(ctx, round, compelled);
        var menu = BuildMenuState(ctx, round.Participants);
        var hand = BuildHandAndPickers(ctx, compelled);

        var reaction = ctx.IsClosed && ReactionWindows.NewestOpen(ctx.S, ctx.Active!.Id) is { } openWindow
            ? BuildReactionView(ctx, ctx.Active.Id, openWindow, compelled.MyCompelled?.CastingTime == "R")
            : null;

        var pendingReplay = ctx.S.PendingReplays.Where(pr => pr.RoomId == ctx.S.RoomId).OrderBy(pr => pr.CreatedAt).FirstOrDefault();
        var replay = pendingReplay is { } pr
            ? new PendingReplayView(pr.RoundId, pr.CasterId, ctx.Player(pr.CasterId)?.DisplayName, pr.CasterId == ctx.Me, pr.CreatedAt)
            : null;

        var rateable = ctx.Extras.Rateable is { } rt
            ? new RateableRoundView(rt.RoundId, rt.BrewerDisplayName, rt.BrewerEmail, rt.ResolvedAt, rt.MyScore)
            : null;

        var history = BuildHistory(ctx);
        var deadline = BuildDeadline(ctx, compelled, reaction, pendingReplay?.CreatedAt);

        var panels = new Panels(
            BrewRating: rateable is not null,
            Menu: menu.OrderRoundId is not null,
            SpellDrawChoice: hand.PendingDraw is not null,
            RoundReplayPrompt: replay is not null,
            PendingSpellDie: ctx.Active is not null && hand.SpellDieMode is not null,
            CompelledCast: compelled.CompelledRound is not null,
            TeaPartyRevolt: ctx.Active is not null && compelled.RevoltPicker is not null,
            SpellCards: true,
            TieBanner: ctx.IsTiePhase && round.Tied.Count > 0 && compelled.RevoltPicker is null,
            RoundReveal: ctx.IsClosed,
            LateDeclare: round.CanDeclareLate,
            WhosIn: ctx.IsOpen,
            RollInput: rollState.NeedsRollInput && rollState.RollInputMode is not null,
            ReactionBanner: ctx.Active is not null && reaction is not null,
            IdleRoom: ctx.Active is null);

        var activeView = ctx.Active is null
            ? null
            : new ActiveRoundView(
                ctx.Active.Id, ctx.Active.StartedBy, ctx.Active.Status, ctx.Active.StartedAt,
                ctx.Active.ClosedAt, ctx.Layer, ctx.IsTiePhase, round.Participants, round.Tied,
                round.RolledThisLayer.OrderBy(i => i, StringComparer.Ordinal).ToList(), compelled.ExpectedRollerIds,
                BuildSwapRolloff(ctx), BuildTeaMakerRolloff(ctx));

        return new RoomViewResponse(
            version,
            new RoomPart(ctx.S.RoomId, ctx.Room.IsTest, roster, activeView, history, deadline, ctx.S.DbNow, namesByPlayerId),
            new ViewerPart(
                ctx.Me, round.HasDeclared, round.IsStarter,
                CanDeclare: ctx.IsOpen && !round.HasDeclared,
                CanWithdraw: ctx.IsOpen && round.HasDeclared && !round.IsStarter,
                CanClose: round.CanClose,
                NeedMoreToClose: ctx.IsOpen && round.IsStarter ? Math.Max(0, 2 - round.Participants.Count) : 0,
                CanDeclareLate: round.CanDeclareLate,
                CanStartRound: ctx.Active is null,
                IsTied: round.IsTied,
                OwnRoll: rollState.OwnRoll,
                LayerZeroOwnRoll: rollState.LayerZeroOwnRoll,
                LayerZeroOwnDiscardedRoll: rollState.LayerZeroOwnDiscardedRoll,
                IsExpectedToRoll: rollState.IsExpectedToRoll,
                IsPlayersTurnToRoll: rollState.IsPlayersTurn,
                NeedsRollInput: rollState.NeedsRollInput,
                RollInputMode: rollState.RollInputMode,
                OrderRoundId: menu.OrderRoundId,
                MyOrderForRound: menu.MyOrderForRound,
                MyMostRecentOrder: menu.MyMostRecent,
                DefaultDrinkType: menu.DefaultDrink,
                OrderCue: menu.OrderRoundId is not null && menu.MyOrderForRound is null,
                Menu: menu.Entries,
                MenuParticipants: menu.Participants,
                RateableRound: rateable,
                HeldCards: hand.Held,
                HeldCard: hand.HeldCard,
                HeldReactionCard: hand.HeldReaction,
                PendingSpellDraw: hand.PendingDraw,
                PendingCasts: hand.PendingCasts,
                PendingSpellDice: hand.PendingDice,
                SpellDieRollInputMode: hand.SpellDieMode,
                CompelledCast: compelled.View,
                TeaPartyRevoltPickerId: compelled.RevoltPicker,
                DispellableEffects: hand.Dispellable,
                HeistTargetIds: hand.HeistTargets,
                CastBlockedReason: hand.CastBlockedReason,
                Reaction: reaction,
                PendingRoundReplay: replay,
                Panels: panels));
    }

    private sealed class ProjectContext
    {
        public RoundSnapshot S { get; }
        public RoomRow Room { get; }
        public string Me { get; }
        public ViewExtras Extras { get; }
        public Dictionary<string, PlayerInfo> Players { get; }
        public Dictionary<string, int> Modifiers { get; }
        public Dictionary<Guid, SpellCardRow> CardsById { get; }
        public Dictionary<Guid, DeckInstanceRow> InstancesById { get; }
        public RoundRow? Active { get; }
        public bool IsOpen { get; }
        public bool IsClosed { get; }
        public int Layer { get; }
        public bool IsTiePhase { get; }
        public HashSet<string> JoinedIds { get; }
        public RoundRow? LatestRound { get; }
        public IReadOnlyList<ActiveEffectRow> LatestLive { get; }

        private IReadOnlyList<ActiveEffectRow>? _activeLiveCache;

        public ProjectContext(RoundSnapshot s, RoomRow room, string me, ViewExtras extras)
        {
            S = s;
            Room = room;
            Me = me;
            Extras = extras;
            Players = extras.Players.ToDictionary(p => p.Id);
            Modifiers = s.RoomPlayers.Where(rp => rp.RoomId == s.RoomId).ToDictionary(rp => rp.PlayerId, rp => rp.Modifier);
            CardsById = s.SpellCards.ToDictionary(c => c.Id);
            InstancesById = s.DeckInstances.ToDictionary(i => i.Id);

            Active = s.Rounds.SingleOrDefault(rd => rd.RoomId == s.RoomId && rd.Status is "open" or "closed");
            IsOpen = Active?.Status == "open";
            IsClosed = Active?.Status == "closed";
            Layer = Active?.CurrentLayer ?? 0;
            IsTiePhase = IsClosed && Layer > 0;
            JoinedIds = Active is null
                ? []
                : s.RoundParticipants.Where(p => p.RoundId == Active.Id).Select(p => p.PlayerId).ToHashSet();

            LatestRound = s.Rounds.Where(rd => rd.RoomId == s.RoomId)
                .OrderByDescending(rd => rd.StartedAt).ThenBy(rd => rd.Id, DomainJson.UuidOrder).FirstOrDefault();
            LatestLive = LatestRound is null ? [] : ActiveEffects.AsOf(s, s.RoomId, LatestRound.Id);
            if (Active is not null && LatestRound?.Id == Active.Id)
                _activeLiveCache = LatestLive;
        }

        public PlayerInfo? Player(string id) => Players.GetValueOrDefault(id);
        public string NameOf(string id) => Player(id) is { } p ? p.DisplayName ?? p.Email ?? "" : "";
        public int Mod(string id) => Modifiers.GetValueOrDefault(id);

        public SpellCardRow? CardOfInstance(Guid instanceId) =>
            InstancesById.TryGetValue(instanceId, out var inst) && CardsById.TryGetValue(inst.CardId, out var card) ? card : null;

        public IReadOnlyList<ActiveEffectRow> ActiveLive() =>
            Active is null ? [] : _activeLiveCache ??= ActiveEffects.AsOf(S, S.RoomId, Active.Id);

        public IReadOnlyList<ParticipantView> ParticipantsOf(Guid roundId, HashSet<string>? rolledThisLayer = null) =>
            S.RoundParticipants.Where(p => p.RoundId == roundId)
                .OrderBy(p => p.DeclaredAt).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => new ParticipantView(
                    p.PlayerId, Player(p.PlayerId)?.DisplayName, Player(p.PlayerId)?.Email,
                    Player(p.PlayerId)?.AvatarUrl, Mod(p.PlayerId), p.DeclaredAt, p.ExcludedAt,
                    rolledThisLayer is not null && Active?.Id == roundId && rolledThisLayer.Contains(p.PlayerId)))
                .ToList();
    }

    private sealed record RoundState(
        List<RollRow> Rolls,
        HashSet<string> RolledThisLayer,
        IReadOnlyList<ParticipantView> Participants,
        IReadOnlyList<TiedParticipantView> Tied,
        bool HasDeclared,
        bool IsStarter,
        bool IsTied,
        bool CanClose,
        bool CanDeclareLate);

    private sealed record CompelledState(
        RoundRow? CompelledRound,
        CompelledCastRow? MyCompelled,
        IReadOnlyList<string> StepWaiting,
        DateTimeOffset? StepEndedAt,
        DateTimeOffset? LayerZeroWindowClosedAt,
        IReadOnlyList<string> ExpectedRollerIds,
        string? RevoltPicker,
        CompelledCastView? View);

    private sealed record RollState(
        int? OwnRoll,
        int? LayerZeroOwnRoll,
        int? LayerZeroOwnDiscardedRoll,
        bool IsExpectedToRoll,
        bool IsPlayersTurn,
        string? RollInputMode,
        bool NeedsRollInput);

    private sealed record MenuState(
        Guid? OrderRoundId,
        IReadOnlyList<MenuEntryView> Entries,
        IReadOnlyList<ParticipantView> Participants,
        string? MyOrderForRound,
        string? MyMostRecent,
        string? DefaultDrink);

    private sealed record HandState(
        IReadOnlyList<HeldCard> Held,
        HeldCard? HeldCard,
        HeldCard? HeldReaction,
        PendingSpellDrawView? PendingDraw,
        IReadOnlyList<PendingCastRow> PendingCasts,
        IReadOnlyList<PendingDieRow> PendingDice,
        string? SpellDieMode,
        IReadOnlyList<DispellableRow> Dispellable,
        IReadOnlyList<string> HeistTargets,
        string? CastBlockedReason);

    private static List<RosterEntry> BuildRoster(ProjectContext ctx)
    {
        var badges = ctx.LatestLive
            .Select(e => (Effect: e, Card: ctx.CardsById.GetValueOrDefault(e.CardId)))
            .Where(t => t.Card?.Polarity is not null)
            .GroupBy(t => t.Effect.TargetPlayerId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<EffectBadge>)g
                    .Select(t => new EffectBadge(t.Effect.Id, t.Card!.Name, t.Card.Tier, t.Card.Polarity!, t.Effect.RoundsRemaining))
                    .ToList());

        return ctx.S.RoomPlayers.Where(rp => rp.RoomId == ctx.S.RoomId)
            .OrderByDescending(rp => rp.Modifier).ThenBy(rp => rp.PlayerId, StringComparer.Ordinal)
            .Select(rp => new RosterEntry(
                rp.PlayerId, ctx.Player(rp.PlayerId)?.DisplayName, ctx.Player(rp.PlayerId)?.Email,
                ctx.Player(rp.PlayerId)?.AvatarUrl, rp.Modifier, ctx.Player(rp.PlayerId)?.IsTest ?? false,
                badges.GetValueOrDefault(rp.PlayerId) ?? [], ctx.JoinedIds.Contains(rp.PlayerId)))
            .ToList();
    }

    private static RoundState BuildRoundState(ProjectContext ctx)
    {
        var rolls = ctx.Active is null
            ? new List<RollRow>()
            : ctx.S.Rolls.Where(ro => ro.RoundId == ctx.Active.Id && ro.Generation == ctx.Active.ReplayGeneration).ToList();
        var rolledThisLayer = rolls.Where(ro => ro.Layer == ctx.Layer).Select(ro => ro.PlayerId).ToHashSet();
        IReadOnlyList<ParticipantView> participants = ctx.Active is null ? [] : ctx.ParticipantsOf(ctx.Active.Id, rolledThisLayer);
        var hasDeclared = participants.Any(p => p.PlayerId == ctx.Me);
        var isStarter = ctx.Active?.StartedBy == ctx.Me;
        IReadOnlyList<TiedParticipantView> tied = ctx.Active is not null && ctx.IsTiePhase
            ? ctx.S.RoundLayerParticipants.Where(p => p.RoundId == ctx.Active.Id && p.Layer == ctx.Layer)
                .OrderBy(p => p.EnteredAt).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => new TiedParticipantView(
                    p.PlayerId, ctx.Player(p.PlayerId)?.DisplayName, ctx.Player(p.PlayerId)?.Email,
                    ctx.Player(p.PlayerId)?.AvatarUrl, ctx.Mod(p.PlayerId), p.ExcludedAt, rolledThisLayer.Contains(p.PlayerId)))
                .ToList()
            : [];
        var isTied = tied.Any(t => t.PlayerId == ctx.Me);
        var canClose = ctx.IsOpen && isStarter && participants.Count >= 2;
        var canDeclareLate = ctx.IsClosed && !hasDeclared && rolls.Count == 0;
        return new RoundState(rolls, rolledThisLayer, participants, tied, hasDeclared, isStarter, isTied, canClose, canDeclareLate);
    }

    private static SwapRolloffView? BuildSwapRolloff(ProjectContext ctx) =>
        ctx.Active is { } active
        && SwapRolloffs.At(ctx.S, active.Id, ctx.Layer) is { } rolloff
        && SwapRolloffs.Cast(ctx.S, active.Id) is { } cast
            ? new SwapRolloffView(rolloff.End, ctx.CardOfInstance(cast.CardInstanceId)?.Name ?? "")
            : null;

    private static TeaMakerRolloffView? BuildTeaMakerRolloff(ProjectContext ctx) =>
        ctx.Active is { } active
        && TeaMakerRolloffs.At(ctx.S, active.Id, ctx.Layer) is { } rolloff
        && TeaMakerRolloffs.CastAt(ctx.S, active.Id, ctx.Layer) is { } cast
            ? new TeaMakerRolloffView(rolloff.Pick, ctx.CardOfInstance(cast.CardInstanceId)?.Name ?? "")
            : null;

    private static CompelledState BuildCompelledState(ProjectContext ctx, RoundState round)
    {
        var compelledRound = ctx.IsClosed && ctx.Layer == 0 ? ctx.Active : null;
        CompelledCastRow? myCompelled = null;
        IReadOnlyList<string> stepWaiting = [];
        DateTimeOffset? stepEndedAt = null;
        DateTimeOffset? layerZeroWindowClosedAt = null;
        if (compelledRound is not null)
        {
            var outstanding = Compelled.OutstandingCompulsions(ctx.S, compelledRound.Id);
            stepWaiting = [.. outstanding.Where(o => o.CastingTime == "A").Select(o => o.Player).Order(StringComparer.Ordinal)];
            stepEndedAt = StallCheck.CompelledStepEndedAt(ctx.S, compelledRound.Id);
            foreach (var o in outstanding.Where(o => o.Player == ctx.Me))
            {
                if (o.Instance is not { } instance || ctx.CardOfInstance(instance) is not { } card) continue;
                if (ctx.S.SpellCasts.FirstOrDefault(c => c.Id == o.CompelledBy) is not { } bm) continue;
                myCompelled = new CompelledCastRow(o.CastingTime!, card.Name, bm.CasterId);
                break;
            }
            layerZeroWindowClosedAt = StallCheck.LayerZeroWindowClosedAt(ctx.S, compelledRound.Id);
        }

        IReadOnlyList<string> expectedRollerIds = ctx.IsClosed && !(ctx.Layer == 0 && stepWaiting.Count > 0)
            ? [.. LayerReadiness.Of(ctx.S, ctx.Active!.Id, ctx.Layer).ExpectedRollerIds.OrderBy(i => i, StringComparer.Ordinal)]
            : [];
        var revoltPicker = ctx.IsClosed ? RoundQueries.RevoltPick(ctx.S, ctx.Active!.Id)?.RevoltPicker : null;

        var view = compelledRound is null
            ? null
            : new CompelledCastView(myCompelled, compelledRound.Id, stepWaiting.Where(id => id != ctx.Me).ToList(), stepEndedAt);

        return new CompelledState(
            compelledRound, myCompelled, stepWaiting, stepEndedAt, layerZeroWindowClosedAt,
            expectedRollerIds, revoltPicker, view);
    }

    private static RollState BuildRollState(ProjectContext ctx, RoundState round, CompelledState compelled)
    {
        int? OwnRollAt(int l) => round.Rolls.Where(ro => ro.PlayerId == ctx.Me && ro.Layer == l).Select(ro => (int?)ro.Value).FirstOrDefault();
        int? OwnDiscardedAt(int l) => round.Rolls.Where(ro => ro.PlayerId == ctx.Me && ro.Layer == l).Select(ro => ro.DiscardedValue).FirstOrDefault();

        int? ownRoll = ctx.Active is null ? null
            : ctx.IsTiePhase ? (round.IsTied ? OwnRollAt(ctx.Layer) : null)
            : ctx.IsClosed && round.HasDeclared ? OwnRollAt(0) : null;
        int? layerZeroOwnRoll = !ctx.IsTiePhase ? ownRoll : ctx.IsClosed && round.HasDeclared ? OwnRollAt(0) : null;
        int? layerZeroOwnDiscardedRoll = ctx.Active is not null && ctx.IsClosed && round.HasDeclared ? OwnDiscardedAt(0) : null;

        var isExpectedToRoll = compelled.ExpectedRollerIds.Contains(ctx.Me);
        var isPlayersTurn = isExpectedToRoll && ownRoll is null;
        var rollInputMode = isPlayersTurn ? ctx.Extras.RollInputMode ?? "in_app_only" : null;
        var needsRollInput = isPlayersTurn && !ctx.IsTiePhase;

        return new RollState(ownRoll, layerZeroOwnRoll, layerZeroOwnDiscardedRoll, isExpectedToRoll, isPlayersTurn, rollInputMode, needsRollInput);
    }

    private static MenuState BuildMenuState(ProjectContext ctx, IReadOnlyList<ParticipantView> activeParticipants)
    {
        var orderRound = ctx.Active ?? ctx.S.Rounds.Where(rd => rd.RoomId == ctx.S.RoomId && rd.Status == "resolved")
            .OrderByDescending(rd => rd.ResolvedAt).FirstOrDefault();
        var orderRoundId = orderRound?.Id;
        IReadOnlyList<MenuEntryView> menu = orderRoundId is null
            ? []
            : ctx.Extras.Menu.Select(m => new MenuEntryView(m.PlayerId, m.DrinkType, m.Milk, m.Sugar, m.Decaf, m.NoPreferenceSet)).ToList();
        IReadOnlyList<ParticipantView> menuParticipants = ctx.Active is not null ? activeParticipants
            : orderRoundId is { } oid ? ctx.ParticipantsOf(oid) : [];
        var myOrderForRound = orderRoundId is null ? null : ctx.Extras.MyOrderForRound;
        var myMostRecent = orderRoundId is not null && myOrderForRound is null ? ctx.Extras.MyMostRecentOrder : null;
        return new MenuState(orderRoundId, menu, menuParticipants, myOrderForRound, myMostRecent, myOrderForRound ?? myMostRecent);
    }

    private static HandState BuildHandAndPickers(ProjectContext ctx, CompelledState compelled)
    {
        var held = BuildHeldCards(ctx);
        bool Holds(string name) => held.Any(c => c.Location == "held" && c.CardName == name);
        var heldCard = held.FirstOrDefault(c => c.Location == "held");
        var heldReaction = held.FirstOrDefault(c => c.Location == "held" && c.CastingTime == "R");
        var heldInstance = ctx.S.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == ctx.Me && i.Location == "held");
        var castWindowOpenForAction = ctx.Active is not null && (ctx.IsOpen || compelled.MyCompelled?.CastingTime == "A");

        var pendingDraw = ctx.Extras.MyPendingSpellDraw is { } d
            ? new PendingSpellDrawView(d.RoundId, d.Trigger, d.OtherCount, ctx.S.SpellCards
                .OrderBy(c => c.Tier, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => c.Name).ToList())
            : null;

        IReadOnlyList<PendingCastRow> pendingCasts = ctx.IsClosed ? BuildPendingCasts(ctx, ctx.Active!.Id) : [];
        IReadOnlyList<PendingDieRow> pendingDice = ctx.Active is null ? [] : BuildPendingDice(ctx, ctx.Active.Id);
        var spellDieMode = pendingDice.Count > 0 ? ctx.Extras.RollInputMode ?? "in_app_only" : null;

        IReadOnlyList<DispellableRow> dispellable = castWindowOpenForAction ? BuildDispellable(ctx) : [];
        IReadOnlyList<string> heist = castWindowOpenForAction && Holds("Tea Heist")
            ? BuildHeistTargets(ctx.S, ctx.Active!.Id, ctx.Me)
            : [];
        // A compelled card with nobody to act on was forfeited, so one still owed has to be playable.
        var castBlocked = ctx.Active is not null && compelled.MyCompelled is null && heldInstance is not null && ctx.CardsById.TryGetValue(heldInstance.CardId, out var inHand)
            && (inHand.CastingTime == "R" ? ReactionWindows.NewestOpen(ctx.S, ctx.Active.Id) is not null : ctx.IsOpen)
            ? CardPlayability.BlockedBy(ctx.S, ctx.Active.Id, inHand, ctx.Me)?.Code
            : null;

        return new HandState(held, heldCard, heldReaction, pendingDraw, pendingCasts, pendingDice, spellDieMode, dispellable, heist, castBlocked);
    }

    private static IReadOnlyList<HistoryEntry> BuildHistory(ProjectContext ctx) =>
        ctx.Room.IsTest
            ? []
            : ctx.S.Rounds.Where(rd => rd.RoomId == ctx.S.RoomId && rd.Status == "resolved" && rd.BrewerId is not null)
                .OrderByDescending(rd => rd.ResolvedAt)
                .Select(rd => new HistoryEntry(
                    rd.Id, rd.ResolvedAt, rd.CupsMade, rd.BrewerId,
                    ctx.Player(rd.BrewerId!)?.DisplayName ?? ctx.Player(rd.BrewerId!)?.Email))
                .ToList();

    private static DateTimeOffset? BuildDeadline(
        ProjectContext ctx, CompelledState compelled, ReactionView? reaction, DateTimeOffset? pendingReplayCreatedAt)
    {
        var layerEntered = ctx.Active is not null && ctx.Layer > 0
            ? ctx.S.RoundLayerParticipants.Where(p => p.RoundId == ctx.Active.Id && p.Layer == ctx.Layer).Select(p => (DateTimeOffset?)p.EnteredAt).Min()
            : null;
        return StallDeadline.Next(new StallClockInput(
            ctx.S.DbNow, ctx.Active?.Status, ctx.Active?.StartedAt, ctx.Active?.ClosedAt, ctx.Layer, layerEntered,
            ctx.Layer == 0 && compelled.StepWaiting.Count > 0, compelled.StepEndedAt, compelled.LayerZeroWindowClosedAt,
            reaction?.SkipVote?.PollRoundStartedAt, pendingReplayCreatedAt,
            ctx.Active is { } active && CardRolloffs.IsAt(ctx.S, active.Id, ctx.Layer),
            ctx.IsClosed ? RoundQueries.RevoltPick(ctx.S, ctx.Active!.Id)?.RevoltPickSince : null));
    }

    private static IReadOnlyList<HeldCard> BuildHeldCards(ProjectContext ctx) =>
        [.. ctx.S.DeckInstances
            .Where(i => i.HeldByPlayer == ctx.Me && i.Location is "held" or "pending_swap")
            .OrderBy(i => i.Location == "held" ? 0 : 1)
            .ThenBy(i => i.Id)
            .Select(i => (Instance: i, Card: ctx.CardsById.GetValueOrDefault(i.CardId)))
            .Where(t => t.Card is not null)
            .Select(t => new HeldCard(
                t.Instance.Id, t.Instance.Location, t.Card!.Name, t.Card.CastingTime, t.Card.Target,
                t.Card.Tier, t.Card.EffectText, CastEffectHelpers.SoleEffect(ctx.S, t.Card.Id)?.EffectKind, t.Card.Edition!))];

    private static IReadOnlyList<PendingCastRow> BuildPendingCasts(ProjectContext ctx, Guid roundId) =>
        [.. ctx.S.SpellCasts
            .Where(c => c.RoundId == roundId && c.CasterId == ctx.Me && CastEffectHelpers.IsAwaitingExplicitTarget(c))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: ctx.CardOfInstance(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new PendingCastRow(t.Cast.Id, t.Card!.Name, t.Card.Target))];

    private static IReadOnlyList<PendingDieRow> BuildPendingDice(ProjectContext ctx, Guid roundId) =>
        [.. ctx.S.SpellCasts
            .Where(c => c.RoundId == roundId && c.TargetPlayerId == ctx.Me && c.EffectKind == "dice_modifier"
                && !c.CastInputs.Has("dice_roll"))
            .OrderBy(c => c.CastAt).ThenBy(c => c.Seq)
            .Select(c => (Cast: c, Card: ctx.CardOfInstance(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new PendingDieRow(t.Cast.Id, t.Card!.Name, t.Cast.EffectParams.Text("dice")!))];

    private static IReadOnlyList<DispellableRow> BuildDispellable(ProjectContext ctx)
    {
        var held = ctx.S.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == ctx.Me && i.Location == "held");
        if (held is null || CastEffectHelpers.SoleEffect(ctx.S, held.CardId) is not { EffectKind: "dispel" } effect) return [];
        var tiers = CastEffectHelpers.DispelTiers(effect.EffectParams);
        return [.. CastEffectHelpers.DispellableEffects(ctx.ActiveLive(), ctx.CardsById, tiers)
            .Select(t => new DispellableRow(t.Effect.Id, t.Effect.TargetPlayerId, ctx.NameOf(t.Effect.TargetPlayerId), t.Card.Name, t.Card.Tier))];
    }

    private static IReadOnlyList<string> BuildHeistTargets(RoundSnapshot s, Guid roundId, string viewer)
    {
        var holders = s.DeckInstances
            .Where(i => i.Location == "held" && i.HeldByPlayer is not null)
            .Select(i => i.HeldByPlayer!)
            .ToHashSet(StringComparer.Ordinal);
        return [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.PlayerId != viewer && holders.Contains(p.PlayerId))
            .Select(p => p.PlayerId)
            .Order(StringComparer.Ordinal)];
    }

    private static ReactionView BuildReactionView(ProjectContext ctx, Guid roundId, ReactionWindowRow w, bool compelled)
    {
        var waiting = ReactionWindows.WaitingOn(ctx.S, roundId, w);
        var pending = waiting
            .Select(id => new PendingPlayerRow(id, ctx.Players.TryGetValue(id, out var p) ? p.DisplayName ?? p.Email ?? id : id))
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
            .ToList();

        var votes = ctx.S.SkipVotes.Where(v => v.WindowId == w.Id && v.PollRound == w.PollRound).ToList();
        var waitedOn = waiting.Contains(ctx.Me);
        var isActive = ctx.S.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == ctx.Me && p.ExcludedAt is null);
        var skip = new SkipVoteRow(w.PollRoundStartedAt, votes.Count, ReactionWindows.SkipThreshold(ctx.S, roundId),
            votes.Any(v => v.PlayerId == ctx.Me), isActive && !waitedOn, waitedOn);

        var openWindows = ctx.S.Windows.Where(win => win.RoundId == roundId && win.Status == "open").Select(win => win.Id).ToHashSet();
        IReadOnlyList<ReactionStackRow> stack = [.. ctx.S.SpellCasts
            .Where(c => (c.ReactionWindowId is { } wid && openWindows.Contains(wid) && CastEffectHelpers.IsTargetableCast(c))
                || (c.RoundId == roundId && c.EffectKind == "compel_cast" && openWindows.Count > 0))
            .OrderBy(c => c.Seq)
            .Select(c => (Cast: c, Card: ctx.CardOfInstance(c.CardInstanceId)))
            .Where(t => t.Card is not null)
            .Select(t => new ReactionStackRow(t.Cast.Id, t.Card!.Name, t.Cast.CasterId, ctx.NameOf(t.Cast.CasterId),
                t.Card.Target, t.Cast.Negated, t.Cast.ParentCastId, t.Cast.Seq))];

        IReadOnlyList<CourageTokenRow> tokens = w.Layer == 0
            ? [.. ctx.ActiveLive().Where(e => e.EffectKind == "courage_token" && e.TargetPlayerId == ctx.Me)
                .Select(e => new CourageTokenRow(e.Id, e.CasterId, ctx.NameOf(e.CasterId),
                    ((JsonElement?)e.EffectParams).Text("dice") ?? "1d6"))]
            : [];

        return new ReactionView(
            w.Id, w.Layer, w.PollRound,
            ReactionWindows.IsReactionSource(ctx.S, roundId, ctx.Me),
            ReactionWindows.HasPassed(ctx.S, w.Id, w.PollRound, ctx.Me),
            stack, pending, skip, tokens, compelled,
            [.. stack.Reverse()]);
    }
}
