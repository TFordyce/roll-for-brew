using RollForBrew.Domain.Queries;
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
        var rolled = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == layer)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var clr = layer == 0 ? RoundQueries.CastLogResolution(s, roundId) : [];
        var expected = ExpectedRollers(s, roundId, layer, clr);

        var holds = new List<LayerHold>();
        if (layer == 0)
        {
            var roundCasts = s.SpellCasts.Where(c => c.RoundId == roundId).OrderBy(c => c.Seq).ToList();

            var pendingDie = roundCasts
                .Where(c => c.EffectKind == "dice_modifier" && !c.CastInputs.Has("dice_roll") && !IsFanOutPlaceholder(c))
                .ToList();
            if (pendingDie.Count > 0) holds.Add(new LayerHold(LayerHoldKind.PendingDie, Casters(pendingDie), Ids(pendingDie)));

            var deferred = roundCasts
                .Where(c => c.EffectKind == "forced_reroll" && c.TargetPending && !c.Negated && c.ReactionWindowId is null && !IsFanOutPlaceholder(c))
                .ToList();
            if (deferred.Count > 0) holds.Add(new LayerHold(LayerHoldKind.DeferredTarget, Casters(deferred), Ids(deferred)));

            var owed = Compelled.OwedCompelledPlayers(s, roundId, "A", clr);
            if (owed.Count > 0) holds.Add(new LayerHold(LayerHoldKind.CompelledCast, owed));

            var revolt = RoundQueries.OutstandingRevoltCasts(s, roundId);
            if (revolt.Count > 0)
            {
                var picker = RoundQueries.RevoltPicker(s, roundId, expected.Count);
                holds.Add(new LayerHold(LayerHoldKind.RevoltPick, picker is null ? [] : [picker], [.. revolt.Select(c => c.Id)]));
            }
        }

        return new LayerState(layer, expected, [.. rolled.Select(r => r.PlayerId)], holds);
    }

    /// <summary>A pre-roll TABLE or ALL_OTHER_PLAYERS cast stays in spell_casts with
    /// <c>target_pending = true</c> after <see cref="ActiveEffectPersistence.FanOut"/> inserts
    /// the per-participant rows (#683); it is not an unresolved target or pending die.</summary>
    private static bool IsFanOutPlaceholder(SpellCastRow c) =>
        c.TargetPending && c.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS";

    private static List<Guid> Ids(IEnumerable<SpellCastRow> casts) => [.. casts.Select(c => c.Id)];

    private static List<string> Casters(IEnumerable<SpellCastRow> casts) =>
        [.. casts.Select(c => c.CasterId).Distinct().Order(StringComparer.Ordinal)];

    private static IReadOnlyList<string> ExpectedRollers(RoundSnapshot s, Guid roundId, int layer, IReadOnlyList<ClrRow> clr)
    {
        if (layer > 0)
            return [.. s.RoundLayerParticipants
                .Where(p => p.RoundId == roundId && p.Layer == layer && p.ExcludedAt is null)
                .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];

        if (RoundQueries.BrewDebtDue(s, roundId) is not null) return [];

        // A counter can itself be countered until the window closes, so a countered exemption
        // only ends once it has: the caster rolls late from then on.
        var exempt = RoundQueries.RollExemptions(s, roundId, requireClosedWindowForCounters: true, clr)
            .Select(e => e.PlayerId).ToHashSet();
        return [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.ExcludedAt is null && !exempt.Contains(p.PlayerId))
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];
    }
}
