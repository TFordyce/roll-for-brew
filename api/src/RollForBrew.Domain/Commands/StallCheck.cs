using RollForBrew.Domain.Dice;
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
        bool Stalled(DateTimeOffset? since) => since is { } t && dbNow - t >= StallDeadline.Timeout;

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
            SkipVotePollStartedAt: null, PendingReplayCreatedAt: null));
        if (!Stalled(layerStart)) return null;

        var stalled = readiness.ExpectedRollerIds.Where(p => !readiness.RolledIds.Contains(p)).ToList();
        if (stalled.Count > 0)
        {
            var left = layer == 0
                ? s.RoundParticipants.Count(p => p.RoundId == round.Id && p.ExcludedAt is null && !stalled.Contains(p.PlayerId))
                : int.MaxValue;
            return new ExcludeStalledRollers(round.Id, layer, stalled, CancelsRound: left < 2);
        }
        if (layer != 0) return null;

        IReadOnlyList<Guid> Held(LayerHoldKind kind) => readiness.Holds.FirstOrDefault(h => h.Kind == kind)?.Casts ?? [];
        var dice = Held(LayerHoldKind.PendingDie);
        var deferred = Held(LayerHoldKind.DeferredTarget);
        // resolve_stalled_revolt_picks also waits for 5 minutes after close; the Layer-0 clock
        // never starts before close, so that already holds here.
        var revolt = Held(LayerHoldKind.RevoltPick);
        if (dice.Count + deferred.Count + revolt.Count > 0)
            return new ReleaseStalledHolds(round.Id, dice, deferred, revolt);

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
    private static DateTimeOffset? CompelledStepEndedAt(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Where(c => c.RoundId == roundId && c.ReactionWindowId is null && c.CastInputs.Has("compelled_by")
                && (c.EffectKind != "forfeit" || c.CastInputs.Text("casting_time") == "A"))
            .Select(c => (DateTimeOffset?)c.CastAt).Max();

    /// <summary>get_layer_zero_window_closed_at.</summary>
    private static DateTimeOffset? LayerZeroWindowClosedAt(RoundSnapshot s, Guid roundId) =>
        s.Windows.Where(w => w.RoundId == roundId && w.Layer == 0 && w.Status == "closed")
            .Select(w => w.ClosedAt).Max();
}

/// <summary>
/// Applies the stall clock's action under the round lock (#561). The lock was taken after the
/// view's read, so it decides again on the fresh snapshot: a concurrent fire that already moved
/// the round on leaves nothing to do, and nothing is written. An action that advances hands the
/// reloaded snapshot to <see cref="AdvanceRound"/>, in the same transaction. One instance per call.
/// </summary>
public sealed class StallEnforcement(Guid roundId, OpenWindow? lockedWindow, IDieRoller dice)
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    private AdvanceRound? _advance;

    /// <summary>The action this call applied, or null when the clock no longer fires for the round.</summary>
    public StallAction? Applied { get; private set; }

    public Decision<StallAction?> Decide(RoundSnapshot? s)
    {
        if (_advance is not null) return Then(_advance.Decide(s, roundId, AdvanceRound.Entry.Advance));
        if (s is null || StallCheck.Check(s, s.DbNow) is not { } action || action.RoundId != roundId)
            return new Decision<StallAction?>([], [], null);

        var writes = Writes(s, action);
        if (writes.Count == 0) return new Decision<StallAction?>([], [], null);
        Applied = action;
        if (action.Advances) _advance = new AdvanceRound(dice);
        return new Decision<StallAction?>(writes, Changed, action, ReloadAfterWrite: action.Advances);
    }

    private Decision<StallAction?> Then(Decision<System.Text.Json.Nodes.JsonObject> advanced) =>
        new(advanced.Writes, advanced.Events, Applied, advanced.ReloadAfterWrite);

    private IReadOnlyList<Write> Writes(RoundSnapshot s, StallAction action) => action switch
    {
        AutoDeclineStalledReplay => [new MarkReplayKept(roundId), new ClearPendingReplay(roundId)],
        CancelStalledRound => RoundLifecycle.Cancel(s, roundId).Writes,
        ForfeitStalledCompelledCasts f => [.. f.PlayerIds.Select(p => (Write)new Bridge("_forfeit_compelled_card", roundId, p, "stall"))],
        ExcludeStalledRollers x =>
        [
            .. x.PlayerIds.SelectMany(p => RoundLifecycle.Exclude(s, roundId, p, x.Layer).Writes),
            .. x.CancelsRound ? [new CancelRound(roundId)] : Array.Empty<Write>(),
        ],
        ReleaseStalledHolds h =>
        [
            .. h.PendingDieCastIds.Select(id => (Write)new SetCastDiceRoll(id, Roll(s, id))),
            .. h.DeferredTargetCastIds.Count > 0
                ? [new AbandonHeldCasts(h.DeferredTargetCastIds, "deferred_target_abandoned", ClearTargetPending: true)]
                : Array.Empty<Write>(),
            .. h.RevoltCastIds.Count > 0
                ? [new AbandonHeldCasts(h.RevoltCastIds, "revolt_pick_abandoned", ClearTargetPending: false)]
                : Array.Empty<Write>(),
        ],
        RecoverReactionWindow w => ReactionWindows.CloseIfNoSources(s, roundId, w.WindowId).Writes,
        TimeOutStalledReactionWindow => ReactionWindows.TimeOut(s, roundId, lockedWindow).Writes,
        _ => throw new NotSupportedException($"no writes for stall action {action.GetType().Name}"),
    };

    /// <summary>The raw, unsigned total of the cast's dice, as resolve_stalled_pending_spell_dice rolled it.</summary>
    private int Roll(RoundSnapshot s, Guid castId)
    {
        var spec = ((System.Text.Json.JsonElement?)s.SpellCasts.First(c => c.Id == castId).EffectParams).Text("dice") ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(spec, @"^(\d+)d(\d+)$");
        if (!m.Success) throw new InvalidOperationException($"stall: bad dice spec on cast {castId}");
        var (count, sides) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        var total = 0;
        for (var i = 0; i < count; i++) total += dice.Roll(sides);
        return total;
    }
}
