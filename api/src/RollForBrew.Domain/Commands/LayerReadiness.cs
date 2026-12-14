using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

public enum LayerHoldKind { PendingDie, DeferredTarget, CompelledCast, RevoltPick }

/// <summary>One thing keeping a rolled Layer from finalizing, and who it waits on. A Revolt
/// Pick waits on nobody until everyone has rolled, because the picker is the lowest roller.
/// <paramref name="CastIds"/> are the casts that hold it, which stall recovery releases (#561);
/// a Compelled Cast hold has none, because it waits on a cast not yet made.</summary>
public sealed record LayerHold(LayerHoldKind Kind, IReadOnlyList<string> WaitingOn, IReadOnlyList<Guid>? CastIds = null)
{
    public IReadOnlyList<Guid> Casts => CastIds ?? [];
}

/// <summary>Where a Layer is: the one place that knows what holds a Layer (#465). A new hold
/// kind is one entry in <see cref="LayerReadiness.Of"/>.</summary>
public sealed record LayerState(
    int Layer,
    IReadOnlyList<string> ExpectedRollerIds,
    IReadOnlyList<string> RolledIds,
    IReadOnlyList<LayerHold> Holds)
{
    /// <summary>Zero expected rollers at Layer 0 (a debt round, or all exempt) is complete
    /// as it stands: no hold there can wait on a roll.</summary>
    public bool IsComplete =>
        (Layer == 0 && ExpectedRollerIds.Count == 0)
        || (RolledIds.Count >= ExpectedRollerIds.Count && Holds.Count == 0);

    /// <summary>The noop reason for a Layer that is not complete.</summary>
    public string HoldReason =>
        Holds.Any(h => h.Kind == LayerHoldKind.RevoltPick && h.WaitingOn.Count > 0) ? "revolt_pick_pending" : "layer_incomplete";

    /// <summary>Who may roll right now. Deliberately narrower than
    /// <see cref="ExpectedRollerIds"/>: an owed compelled Action cast stops all rolling, yet
    /// those players are still who the Layer waits for, so they stay in the expected set and
    /// the count that decides completeness.</summary>
    public bool MayRoll(string playerId) =>
        ExpectedRollerIds.Contains(playerId) && Holds.All(h => h.Kind != LayerHoldKind.CompelledCast);
}

public static class LayerReadiness
{
    public static LayerState Of(RoundSnapshot s, Guid roundId, int layer)
    {
        var round = s.Rounds.First(r => r.Id == roundId);
        var ctx = new EvalContext(s, round, new NoDiceRoller());
        var rolled = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == layer)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var clr = Rules.CastLogResolution(ctx);
        var expected = ExpectedRollers(ctx, layer, clr);

        var holds = new List<LayerHold>();
        if (layer == 0)
        {
            var pendingDie = ctx.Casts
                .Where(c => c.EffectKind == "dice_modifier" && !c.CastInputs.Has("dice_roll") && !IsFanOutPlaceholder(c))
                .ToList();
            if (pendingDie.Count > 0) holds.Add(new LayerHold(LayerHoldKind.PendingDie, Casters(pendingDie), Ids(pendingDie)));

            var deferred = ctx.Casts
                .Where(c => c.EffectKind == "forced_reroll" && c.TargetPending && !c.Negated && c.ReactionWindowId is null && !IsFanOutPlaceholder(c))
                .ToList();
            if (deferred.Count > 0) holds.Add(new LayerHold(LayerHoldKind.DeferredTarget, Casters(deferred), Ids(deferred)));

            var owed = OwedCompelledActions(ctx, clr);
            if (owed.Count > 0) holds.Add(new LayerHold(LayerHoldKind.CompelledCast, owed));

            var revolt = ctx.Casts.Where(c => c.EffectKind == "tea_maker_override"
                && c.EffectParams.Text("picker") == "lowest_roller" && !c.Negated
                && c.TargetPlayerId is null && !c.CastInputs.Has("revolt_pick_abandoned")).ToList();
            if (revolt.Count > 0)
            {
                var picker = rolled.Count < expected.Count ? null
                    : rolled.OrderBy(r => r.Value).ThenBy(r => r.PlayerId, StringComparer.Ordinal).FirstOrDefault()?.PlayerId;
                holds.Add(new LayerHold(LayerHoldKind.RevoltPick, picker is null ? [] : [picker], Ids(revolt)));
            }
        }

        return new LayerState(layer, expected, [.. rolled.Select(r => r.PlayerId)], holds);
    }

    /// <summary>A pre-roll TABLE or ALL_OTHER_PLAYERS cast stays in spell_casts with
    /// <c>target_pending = true</c> after <see cref="ActiveEffectPersistence.FanOut"/> inserts
    /// the per-participant rows (#683); it is not an unresolved target or pending die.</summary>
    private static bool IsFanOutPlaceholder(WorkingCast c) =>
        c.TargetPending && c.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS";

    private static List<Guid> Ids(IEnumerable<WorkingCast> casts) => [.. casts.Select(c => c.Id)];

    private static List<string> Casters(IEnumerable<WorkingCast> casts) =>
        [.. casts.Select(c => c.CasterId).Distinct().Order(StringComparer.Ordinal)];

    private static IReadOnlyList<string> ExpectedRollers(EvalContext ctx, int layer, List<ClrRow> clr)
    {
        if (layer > 0)
            return [.. ctx.S.RoundLayerParticipants
                .Where(p => p.RoundId == ctx.RoundId && p.Layer == layer && p.ExcludedAt is null)
                .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];

        if (Rules.BrewDebtDue(ctx) is not null) return [];

        // A counter can itself be countered until the window closes, so a countered exemption
        // only ends once it has: the caster rolls late from then on.
        var exempt = Rules.RollExemptions(ctx, ctx.Layer0WindowClosed ? clr : []).Select(e => e.Player).ToHashSet();
        return [.. ctx.S.RoundParticipants
            .Where(p => p.RoundId == ctx.RoundId && p.ExcludedAt is null && !exempt.Contains(p.PlayerId))
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];
    }

    /// <summary>Whether <paramref name="player"/> owes Brewmageddon a compelled Action cast now
    /// (_owes_compelled_action_cast): casting and dispelling accept it while the round is closed.</summary>
    public static bool OwesCompelledAction(RoundSnapshot s, Guid roundId, string player)
    {
        var ctx = new EvalContext(s, s.Rounds.First(r => r.Id == roundId), new NoDiceRoller());
        return OwedCompelledActions(ctx, Rules.CastLogResolution(ctx)).Contains(player);
    }

    /// <summary>Whether <paramref name="player"/> owes Brewmageddon a compelled Reaction cast
    /// (_compelled_outstanding, casting time R): they cannot pass the Layer-0 window (#558).</summary>
    public static bool OwesCompelledReaction(RoundSnapshot s, Guid roundId, string player)
    {
        var ctx = new EvalContext(s, s.Rounds.First(r => r.Id == roundId), new NoDiceRoller());
        return OwedCompelled(ctx, Rules.CastLogResolution(ctx), "R").Contains(player);
    }

    private static List<string> OwedCompelledActions(EvalContext ctx, List<ClrRow> clr) => OwedCompelled(ctx, clr, "A");

    private static List<string> OwedCompelled(EvalContext ctx, List<ClrRow> clr, string castingTime) =>
        [.. Outstanding(ctx, clr).Where(o => o.CastingTime == castingTime).Select(o => o.Player).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>_rr_finish_compelled_cast (ported at #664): when <paramref name="player"/>'s cast of
    /// <paramref name="instance"/> answers an outstanding Brewmageddon compulsion, the card's TABLE and
    /// ALL_OTHER_PLAYERS placeholders fan out (<see cref="ActiveEffectPersistence.FanOut"/>), then every row of
    /// the cast is stamped <c>compelled_by</c>. <paramref name="writes"/> are the cast's writes so far: the
    /// outstanding set is judged with its new rows in place, as SQL judged it after the insert.</summary>
    public static IReadOnlyList<Write> FinishCompelledCast(
        RoundSnapshot s, IEnumerable<Write> writes, Guid roundId, string player, Guid instance, IDieRoller dice)
    {
        writes = writes.ToList();
        var seq = s.SpellCasts.Select(c => c.Seq).DefaultIfEmpty(0).Max();
        var after = s with { SpellCasts = [.. s.SpellCasts, .. writes.OfType<InsertSpellCast>().Select(w => w.Row with { Seq = ++seq })] };
        var ctx = new EvalContext(after, after.Rounds.First(r => r.Id == roundId), new NoDiceRoller());
        if (Outstanding(ctx, Rules.CastLogResolution(ctx)).FirstOrDefault(o => o.Player == player && o.Instance == instance) is not { } owed)
            return [];
        return
        [
            .. ActiveEffectPersistence.FanOut(s, writes, roundId, instance, dice),
            new MergeCastInputs(roundId, instance, player,
                new System.Text.Json.Nodes.JsonObject { ["compelled_by"] = owed.CompelledBy.ToString() }.ToJsonString()),
        ];
    }

    public sealed record OutstandingCompulsion(string Player, Guid? Instance, string? CastingTime, Guid CompelledBy);

    /// <summary>_compelled_outstanding for <paramref name="roundId"/>: the room view's compelled reads (#665).</summary>
    public static IReadOnlyList<OutstandingCompulsion> OutstandingCompulsions(RoundSnapshot s, Guid roundId)
    {
        var ctx = new EvalContext(s, s.Rounds.First(r => r.Id == roundId), new NoDiceRoller());
        return [.. Outstanding(ctx, Rules.CastLogResolution(ctx))];
    }

    /// <summary>_compelled_outstanding: each compulsion of an unnegated Brewmageddon not yet answered by a cast
    /// stamped <c>compelled_by</c> it, in cast order.</summary>
    private static IEnumerable<OutstandingCompulsion> Outstanding(EvalContext ctx, List<ClrRow> clr)
    {
        foreach (var bm in ctx.Casts.Where(c => c.EffectKind == "compel_cast"))
        {
            var negated = bm.Negated || clr.Any(r => r.VictimGroup == bm.CardInstanceId
                && r.CounterKind == "contested_negate" && r.CounterSucceeded && !r.CounterNegated && !r.CounterBackfired);
            if (negated) continue;

            foreach (var entry in bm.CastInputs.Get("compelled").Items())
            {
                System.Text.Json.JsonElement? h = entry;
                var player = h.Text("player_id");
                var instance = h.GuidOf("card_instance_id");
                var answered = ctx.Casts.Any(c => c.CasterId == player && c.CardInstanceId == instance
                    && c.CastInputs.Text("compelled_by") == bm.Id.ToString());
                if (!answered && player is not null) yield return new OutstandingCompulsion(player, instance, h.Text("casting_time"), bm.Id);
            }
        }
    }
}
