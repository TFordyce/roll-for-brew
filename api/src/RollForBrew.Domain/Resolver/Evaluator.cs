using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver.Phases;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static class Evaluator
{
    private static readonly IReadOnlyList<EvalPhase> Pipeline =
    [
        new LoadRollersPhase(),
        new RollFrozenPhase(),
        new RollExemptionPhase(),
        new Phase0aMaterialiseCopies(),
        new Phase1CastLogResolution(),
        new WardBlockedPrepass(),
        new BrewmageddonPrepass(),
        new Phase0bInvocationOutcomes(),
        new Phase2WardProjection(),
        new Phase3PreDiceTick(),
        new Phase3RollInputs(),
        new Phase4bPreBitterLeech(),
        new Phase4aModifiers(),
        new Phase4bPersistentModifiers(),
        new SummaryPhase(),
        new Phase5TeaMaker(),
        new Phase6HeistsAndMarks(),
    ];

    public static IReadOnlyList<string> PhaseIds { get; } = Pipeline.Select(p => p.Id).ToList();

    public static Resolution Evaluate(RoundSnapshot snapshot, IDieRoller dice)
    {
        var closed = snapshot.Rounds.Where(r => r.RoomId == snapshot.RoomId && r.Status == "closed").ToList();
        if (closed.Count != 1)
            throw new ArgumentException($"expected exactly one closed round in the room, found {closed.Count}; use Evaluate(snapshot, roundId, dice)");
        return Evaluate(snapshot, closed[0].Id, dice);
    }

    public static Resolution Evaluate(RoundSnapshot snapshot, Guid roundId, IDieRoller dice)
    {
        var round = snapshot.Rounds.FirstOrDefault(r => r.Id == roundId) ?? throw Refusals.ResolveRoundNotFound.Exception("resolve_round: round not found");
        return Run(new EvalContext(snapshot, round, dice));
    }

    /// <summary>The Provisional Recap (ADR 0010): the resolver with no persister and no dice.</summary>
    public static Resolution Preview(RoundSnapshot snapshot, Guid roundId)
    {
        var round = snapshot.Rounds.FirstOrDefault(r => r.Id == roundId) ?? throw Refusals.ResolveRoundNotFound.Exception("resolve_round: round not found");
        return Run(new EvalContext(snapshot, round, new NoDiceRoller()) { IsPreview = true });
    }

    /// <summary>The phases that need no dice of their own, up to the modifiers.</summary>
    private static readonly IReadOnlyList<EvalPhase> ModifierPipeline =
    [
        new LoadRollersPhase(),
        new Phase0aMaterialiseCopies(),
        new Phase1CastLogResolution(),
        new WardBlockedPrepass(),
        new Phase0bInvocationOutcomes(),
        new Phase2WardProjection(),
        new Phase4bPreBitterLeech(),
        new Phase4aModifiers(),
    ];

    /// <summary>The round so far, up to its modifiers. Works before anyone has rolled.</summary>
    internal static EvalContext Modifiers(RoundSnapshot snapshot, Guid roundId)
    {
        var ctx = new EvalContext(snapshot, snapshot.Rounds.First(r => r.Id == roundId), new NoDiceRoller()) { IsPreview = true };
        foreach (var phase in ModifierPipeline) phase.Run(ctx);
        return ctx;
    }

    /// <summary>The round's cards once every cancel, turn-back and copy is settled, before any dice move (#722).</summary>
    internal static EvalContext Cards(RoundSnapshot snapshot, Guid roundId)
    {
        var ctx = new EvalContext(snapshot, snapshot.Rounds.First(r => r.Id == roundId), new NoDiceRoller()) { IsPreview = true };
        foreach (var phase in ModifierPipeline.TakeWhile(p => p is not Phase2WardProjection)) phase.Run(ctx);
        return ctx;
    }

    private static Resolution Run(EvalContext ctx)
    {
        if (ctx.Round.CurrentLayer > 0) return TieLayer(ctx);

        CheckAllRolled(ctx);
        foreach (var phase in Pipeline)
        {
            phase.Run(ctx);
            if (ctx.PendingRolloff is not null || ctx.PendingPick is not null) break; // Nothing after this can be settled yet.
        }
        return Build(ctx);
    }

    private static Resolution TieLayer(EvalContext ctx)
    {
        var layer = ctx.Round.CurrentLayer;
        var expected = ctx.S.RoundLayerParticipants.Count(p => p.RoundId == ctx.RoundId && p.Layer == layer && p.ExcludedAt is null);
        var rolls = ctx.S.Rolls.Where(r => r.RoundId == ctx.RoundId && r.Layer == layer).OrderBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        if (rolls.Count < expected) throw Refusals.ResolveRoundNotAllRolled.Exception("resolve_round: not all participants have rolled yet");

        var tied = RollRanking.Lowest([.. rolls.Select(r => new RollEntry(r.PlayerId, r.Value, Modifier: 0))]);
        var one = tied.Count == 1;
        var outcome = one ? "brewer" : "tie";
        var earlTransfer = one ? LooseLeafEarlTransfer(ctx, tied[0]) : null;
        var supersededEarls = SupersededEarlEffectIds(ctx.S, ctx.Round, outcome, [], earlTransfer);
        return new Resolution(
            outcome, layer, one ? tied[0] : null, one ? "default" : null, one ? null : tied,
            ctx.ParticipantCount, null, false, earlTransfer, null, [], null,
            new DerivedCastState([], [], new Dictionary<string, int>(), ctx.RoomId, ctx.RoundId, ctx.S.DbNow,
                // The Trace stays empty (#219), but a Tie-Break Reroll Layer's Tea Maker commit
                // still moves the Heist cards and records the replay, as finalize_layer does.
                one ? Phase6HeistsAndMarks.Moves(ctx) : [],
                PendingReplayCaster(ctx),
                supersededEarls));
    }

    /// <summary>An Earl who loses a Loose Leaf roll-off makes tea, and passes the title to whoever played it (#727).</summary>
    private static EarlTransfer? LooseLeafEarlTransfer(EvalContext ctx, string loser)
    {
        if (ctx.LiveEffects.FirstOrDefault(e => ActiveEffects.IsEarl(e) && e.TargetPlayerId == loser) is not { } title) return null;
        // A holder who can't make tea is only here because nobody could, which forces nothing on the Earl.
        var rolledOff = ctx.S.RoundLayerParticipants
            .Where(p => p.RoundId == ctx.RoundId && p.Layer > 0)
            .Select(p => p.PlayerId).ToHashSet();
        return ctx.Casts
            .Where(c => c.EffectKind == EffectKind.NamedTeaMakerRolloff.ToWire() && !c.Negated && c.TargetPlayerId is { } holder
                && holder != loser && rolledOff.Contains(holder)
                && !ctx.LiveEffects.Any(e => e.EffectKind == EffectKind.BrewerImmunity.ToWire() && e.TargetPlayerId == holder))
            .OrderBy(c => c.CastAt).ThenBy(c => c.Seq)
            .Select(c => new EarlTransfer(title.Id, loser, c.TargetPlayerId!, c.Id))
            .FirstOrDefault();
    }

    /// <summary>Who a pending Round Replay would be recorded for (record_pending_round_replay).
    /// Reads the cast flags as the resolution leaves them; only generation 0 can replay.</summary>
    private static string? PendingReplayCaster(EvalContext ctx) =>
        ctx.Gen != 0 ? null
        : ctx.Casts.Where(c => c.EffectKind == EffectKind.RoundReplay.ToWire() && !c.Negated && string.IsNullOrEmpty(c.CastInputs.Text("scrapped")))
            .OrderBy(c => c.Seq).FirstOrDefault()?.CasterId;

    private static void CheckAllRolled(EvalContext ctx)
    {
        var rollCount = ctx.S.Rolls.Count(r => r.RoundId == ctx.RoundId && r.Layer == 0);
        var exempt = ctx.GetRollExemptions().Select(e => e.PlayerId).ToHashSet();
        var expected = ctx.S.RoundParticipants.Count(p => p.RoundId == ctx.RoundId && p.ExcludedAt is null && !exempt.Contains(p.PlayerId));
        if (rollCount >= expected) return;
        if (RoundQueries.BrewDebtDue(ctx.S, ctx.RoundId, ctx.LiveEffects) is not null) return;
        throw Refusals.ResolveRoundNotAllRolled.Exception("resolve_round: not all participants have rolled yet");
    }

    private static Resolution Build(EvalContext ctx)
    {
        var flags = ctx.Casts.Where(c => !c.Synthesized).Select(c => (Cast: c, Orig: ctx.S.SpellCasts.First(r => r.Id == c.Id)))
            .Where(x => x.Cast.Negated != x.Orig.Negated || x.Cast.RedirectedToCastId != x.Orig.RedirectedToCastId
                || x.Cast.SeizedByCastId != x.Orig.SeizedByCastId || x.Cast.CopiedCastId != x.Orig.CopiedCastId
                || x.Cast.TargetPlayerId != x.Orig.TargetPlayerId || x.Cast.TargetRole != x.Orig.TargetRole
                || x.Cast.TargetPending != x.Orig.TargetPending
                || x.Cast.SeizedKept != x.Orig.CastInputs.Flag("seized_kept"))
            .Select(x => x.Cast.Flags()).ToList();
        var supersededEarls = SupersededEarlEffectIds(ctx.S, ctx.Round, ctx.Outcome, flags, ctx.EarlTransfer);
        var derived = new DerivedCastState(flags, ctx.Casts.Where(c => c.Synthesized).Select(c => c.ToRow()).ToList(),
            new Dictionary<string, int>(ctx.RoomPlayerModifierWrites), ctx.RoomId, ctx.RoundId, ctx.S.DbNow,
            [.. ctx.HeistMoves], PendingReplayCaster(ctx), supersededEarls);

        return new Resolution(
            ctx.Outcome, 0, ctx.BrewerId, ctx.BrewerSource, ctx.TiedPlayers, ctx.ParticipantCount, ctx.ModifierGain,
            ctx.ModifierGain == 0, ctx.EarlTransfer, ctx.BrewerRecord, ctx.Trace, ctx.Summary, derived, ctx.PendingRolloff, ctx.PendingPick);
    }

    /// <summary>One Earl (_rr_apply_earl_title): the open title rows older than the Earl this
    /// resolution leaves, so a later dispel of the new Earl can't hand the title back. Read
    /// as of the casts' final flags and any transfer, since either can change who that is.</summary>
    private static IReadOnlyList<Guid> SupersededEarlEffectIds(
        RoundSnapshot s, RoundRow round, string outcome, IReadOnlyList<CastFlags> flags, EarlTransfer? transfer)
    {
        // A plain tie commits no title; a roll-off and a Tea Maker do (_rr_apply_earl_title).
        if (outcome == "tie") return [];

        var previewWrites = new List<Write>(flags.Select(f => (Write)new UpdateCastFlags(f)));
        if (transfer is not null)
            previewWrites.Add(new TransferEarlTitle(round.Id, transfer.ActiveEffectId,
                Ids.Deterministic($"rfb-earl-title:{transfer.CastId}:{transfer.ToPlayerId}"),
                transfer.FromPlayerId, transfer.ToPlayerId, transfer.CastId));

        var after = SnapshotPatcher.Apply(s, previewWrites);
        if (ActiveEffects.AsOf(after, round.RoomId, round.Id).FirstOrDefault(ActiveEffects.IsEarl) is not { } earl) return [];

        return [.. after.ActiveEffects
            .Where(e => e.RoomId == round.RoomId && ActiveEffects.IsEarl(e) && e.EndedInRoundId is null && e.Id != earl.Id)
            .Where(e => ActiveEffects.IsNewer(earl, e))
            .Select(e => e.Id)];
    }
}
