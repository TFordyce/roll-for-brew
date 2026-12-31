using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>What the stall clock says to do to a room now (#561). Every action is on one round,
/// whose row lock serialises it with every other write to that round.</summary>
public abstract record StallAction(Guid RoundId)
{
    /// <summary>After its writes, the action asks the round to advance (<c>stallCleared</c>).</summary>
    public virtual bool Advances => true;
}

/// <summary>An open round nobody closed within the timeout is cancelled.</summary>
public sealed record CancelStalledRound(Guid RoundId) : StallAction(RoundId)
{
    public override bool Advances => false;
}

/// <summary>forfeit_stalled_compelled_casts: every compelled Action cast still owed is forfeited.</summary>
public sealed record ForfeitStalledCompelledCasts(Guid RoundId, IReadOnlyList<string> PlayerIds) : StallAction(RoundId);

/// <summary>Everyone rolled but Layer 0 is still held: resolve_stalled_pending_spell_dice rolls
/// each Pending Spell Die, resolve_stalled_pending_forced_reroll_casts abandons each deferred
/// target, resolve_stalled_revolt_picks abandons each Revolt pick. All three run together, as
/// they did in enforceStallTimeout.</summary>
public sealed record ReleaseStalledHolds(
    Guid RoundId, IReadOnlyList<Guid> PendingDieCastIds, IReadOnlyList<Guid> DeferredTargetCastIds,
    IReadOnlyList<Guid> RevoltCastIds) : StallAction(RoundId);

/// <summary>The Layer-0 window is open with nobody left holding a Reaction Source: it closes.</summary>
public sealed record RecoverReactionWindow(Guid RoundId, Guid WindowId) : StallAction(RoundId);

/// <summary>The Layer-0 window's poll round outran the timeout: time_out_reaction_window.</summary>
public sealed record TimeOutStalledReactionWindow(Guid RoundId, Guid WindowId) : StallAction(RoundId);

/// <summary>Expected rollers who never rolled are excluded from the Layer. At Layer 0, fewer than
/// two left means the round is cancelled instead of advanced.</summary>
public sealed record ExcludeStalledRollers(Guid RoundId, int Layer, IReadOnlyList<string> PlayerIds, bool CancelsRound)
    : StallAction(RoundId)
{
    public override bool Advances => !CancelsRound;
}

/// <summary>A Swap or Tea-Maker Roll-off rolls for whoever is missing. Excluding them, as a Tie-Break
/// Reroll does, would let a player escape the card by not rolling.</summary>
public sealed record RollStalledCardRolloff(Guid RoundId, int Layer, IReadOnlyList<string> PlayerIds) : StallAction(RoundId);

/// <summary>The room's Round Replay decision outran the timeout: it is auto-declined, so the round
/// stands (auto_decline_stalled_round_replays, scoped to this room).</summary>
public sealed record AutoDeclineStalledReplay(Guid RoundId) : StallAction(RoundId)
{
    public override bool Advances => false;
}

/// <summary>
/// Slice 7 (spec #533, #561): the stall clock as one pure read. It ports enforceStallTimeout
/// (the TS server action, deleted at #562) and the room's share of
/// auto_decline_stalled_round_replays, and answers at most one action, in the order the TS
/// ran them: the replay first, then the active round. The Layer-0 holds come from
/// <see cref="LayerReadiness"/>, the one place that knows what holds a Layer (#467), and the
/// Compelled Cast hold is still checked first.
/// </summary>
public static class StallCheck
{
    public static StallAction? Check(RoundSnapshot s, DateTimeOffset dbNow)
    {
        bool Stalled(DateTimeOffset? since, TimeSpan? timeout = null) => since is { } t && dbNow - t >= (timeout ?? StallDeadline.Timeout);

        var replay = s.PendingReplays.Where(r => r.RoomId == s.RoomId).OrderBy(r => r.CreatedAt).FirstOrDefault();
        if (replay is not null && Stalled(replay.CreatedAt)) return new AutoDeclineStalledReplay(replay.RoundId);

        var round = s.Rounds.FirstOrDefault(r => r.RoomId == s.RoomId && r.Status is "open" or "closed");
        if (round is null) return null;
        if (round.Status == "open") return Stalled(round.StartedAt) ? new CancelStalledRound(round.Id) : null;

        var layer = round.CurrentLayer;
        var readiness = LayerReadiness.Of(s, round.Id, layer);
        var compelled = readiness.Holds.FirstOrDefault(h => h.Kind == LayerHoldKind.CompelledCast);
        if (compelled is not null)
            return Stalled(round.ClosedAt) ? new ForfeitStalledCompelledCasts(round.Id, compelled.WaitingOn) : null;

        var layerStart = StallDeadline.LayerStart(new StallClockInput(
            dbNow, round.Status, round.StartedAt, round.ClosedAt, layer, LayerEnteredAt(s, round.Id, layer),
            CompelledStepWaiting: false, CompelledStepEndedAt(s, round.Id), LayerZeroWindowClosedAt(s, round.Id),
            SkipVotePollStartedAt: null, PendingReplayCreatedAt: null, RevoltPickSince: RoundQueries.RevoltPick(s, round.Id)?.RevoltPickSince));
        var revolt = readiness.Holds.FirstOrDefault(h => h.Kind == LayerHoldKind.RevoltPick);
        if (revolt is not null)
            return Stalled(layerStart) ? new ReleaseStalledHolds(round.Id, [], [], revolt.Casts) : null;

        var cardRolloff = CardRolloffs.IsAt(s, round.Id, layer);
        if (!Stalled(layerStart, cardRolloff ? StallDeadline.CardRolloffTimeout : null)) return null;

        var stalled = readiness.ExpectedRollerIds.Where(p => !readiness.RolledIds.Contains(p)).ToList();
        if (stalled.Count > 0)
        {
            if (cardRolloff) return new RollStalledCardRolloff(round.Id, layer, stalled);
            var left = layer == 0
                ? s.RoundParticipants.Count(p => p.RoundId == round.Id && p.ExcludedAt is null && !stalled.Contains(p.PlayerId))
                : int.MaxValue;
            return new ExcludeStalledRollers(round.Id, layer, stalled, CancelsRound: left < 2);
        }
        if (layer != 0) return null;

        IReadOnlyList<Guid> Held(LayerHoldKind kind) => readiness.Holds.FirstOrDefault(h => h.Kind == kind)?.Casts ?? [];
        var dice = Held(LayerHoldKind.PendingDie);
        var deferred = Held(LayerHoldKind.DeferredTarget);
        if (dice.Count + deferred.Count > 0)
            return new ReleaseStalledHolds(round.Id, dice, deferred, []);

        if (ReactionWindows.NewestOpen(s, round.Id) is { } window)
        {
            if (ReactionWindows.EligibleCount(s, round.Id) == 0) return new RecoverReactionWindow(round.Id, window.Id);
            if (Stalled(window.PollRoundStartedAt)) return new TimeOutStalledReactionWindow(round.Id, window.Id);
        }
        return null;
    }

    /// <summary>When the Layer's first participant entered it (getLayerEnteredAt).</summary>
    private static DateTimeOffset? LayerEnteredAt(RoundSnapshot s, Guid roundId, int layer) =>
        s.RoundLayerParticipants.Where(p => p.RoundId == roundId && p.Layer == layer)
            .Select(p => (DateTimeOffset?)p.EnteredAt).Min();

    /// <summary>get_compelled_cast_step's ended_at: the last compelled Action cast or Forfeit.</summary>
    public static DateTimeOffset? CompelledStepEndedAt(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Where(c => c.RoundId == roundId && c.ReactionWindowId is null && c.CastInputs.Has("compelled_by")
                && (c.EffectKind != "forfeit" || c.CastInputs.Text("casting_time") == "A"))
            .Select(c => (DateTimeOffset?)c.CastAt).Max();

    /// <summary>get_layer_zero_window_closed_at.</summary>
    public static DateTimeOffset? LayerZeroWindowClosedAt(RoundSnapshot s, Guid roundId) =>
        s.Windows.Where(w => w.RoundId == roundId && w.Layer == 0 && w.Status == "closed")
            .Select(w => w.ClosedAt).Max();
}

/// <summary>
/// Pure single-pass stall enforcement under the round lock (#561). Re-evaluates <see cref="StallCheck"/>
/// on the locked snapshot; if an action applies and asks to advance, patches the snapshot in memory via
/// <see cref="SnapshotPatcher"/> and runs <see cref="AdvanceRound.Decide"/> in the same pass.
/// </summary>
public static class StallEnforcement
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    public static Decision<StallAction?> Decide(
        RoundSnapshot? s, Guid roundId, IDieRoller dice, Func<Guid>? newId = null)
    {
        if (s is null || StallCheck.Check(s, s.DbNow) is not { } action || action.RoundId != roundId)
            return new Decision<StallAction?>([], [], null);

        var writes = new List<Write>(Writes(s, roundId, action, dice, newId));
        if (writes.Count == 0) return new Decision<StallAction?>([], [], null);

        var events = new List<RoomEvent>(Changed);
        if (action.Advances)
        {
            var after = SnapshotPatcher.Apply(s, writes);
            var advanced = AdvanceRound.Decide(after, roundId, AdvanceRound.Entry.Advance, dice, newId);
            writes.AddRange(advanced.Writes);
            events.AddRange(advanced.Events);
        }
        return new Decision<StallAction?>(writes, events, action);
    }

    private static IReadOnlyList<Write> Writes(RoundSnapshot s, Guid roundId, StallAction action, IDieRoller dice, Func<Guid>? newId) => action switch
    {
        AutoDeclineStalledReplay => [new MarkReplayKept(roundId), new ClearPendingReplay(roundId)],
        CancelStalledRound => RoundLifecycle.Cancel(s, roundId).Writes,
        ForfeitStalledCompelledCasts f => [.. f.PlayerIds.SelectMany(p => Compelled.Forfeit(s, roundId, p, "stall", newId))],
        ExcludeStalledRollers x =>
        [
            .. x.PlayerIds.SelectMany(p => RoundLifecycle.Exclude(s, roundId, p, x.Layer).Writes),
            .. x.CancelsRound ? [new CancelRound(roundId)] : Array.Empty<Write>(),
        ],
        RollStalledCardRolloff r => RollFor(s, roundId, r.PlayerIds, dice),
        ReleaseStalledHolds h =>
        [
            .. h.PendingDieCastIds.Select(id => (Write)new SetCastDiceRoll(id, Roll(s, id, dice))),
            .. h.DeferredTargetCastIds.Count > 0
                ? [new AbandonHeldCasts(h.DeferredTargetCastIds, "deferred_target_abandoned", ClearTargetPending: true)]
                : Array.Empty<Write>(),
            .. h.RevoltCastIds.Count > 0
                ? [new AbandonHeldCasts(h.RevoltCastIds, "revolt_pick_abandoned", ClearTargetPending: false)]
                : Array.Empty<Write>(),
        ],
        RecoverReactionWindow w => ReactionWindows.CloseIfNoSources(s, roundId, w.WindowId).Writes,
        TimeOutStalledReactionWindow => ReactionWindows.TimeOut(s, roundId).Writes,
        _ => throw new NotSupportedException($"no writes for stall action {action.GetType().Name}"),
    };

    /// <summary>Rolls each player's d20, with the crit draw a nat 1 or nat 20 earns.</summary>
    private static List<Write> RollFor(RoundSnapshot s, Guid roundId, IReadOnlyList<string> players, IDieRoller dice)
    {
        var writes = new List<Write>();
        foreach (var player in players)
        {
            // One crit can change who the next one's draw goes to.
            var current = SnapshotPatcher.Apply(s, writes);
            var roll = RollSubmission.Auto(current, roundId, player, dice);
            writes.AddRange(roll.Writes);
            if (roll.Result is 1 or 20)
                writes.AddRange(DrawLanding.RecordCritDraw(current, roundId, player, roll.Result == 1 ? "nat1" : "nat20").Writes);
        }
        return writes;
    }

    /// <summary>The raw, unsigned total of the cast's dice, as resolve_stalled_pending_spell_dice rolled it.</summary>
    private static int Roll(RoundSnapshot s, Guid castId, IDieRoller dice)
    {
        var spec = ((System.Text.Json.JsonElement?)s.SpellCasts.First(c => c.Id == castId).EffectParams).Text("dice");
        return DiceSpec.Parse(spec, $"stall: cast {castId}").Roll(dice);
    }
}
