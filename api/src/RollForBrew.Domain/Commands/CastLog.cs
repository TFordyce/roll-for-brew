using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>Settles what a round's cards apply to once the Reaction Window has closed, before any of them moves the dice:
/// which were cancelled (#724), and which were turned back or copied (#722). Until then a reaction can be overturned.</summary>
internal static class CastLog
{
    /// <summary>What is stored: the cancelled rows, the copies, and who the lasting effects are on. Settling twice changes nothing.</summary>
    public static IReadOnlyList<Write> Settle(RoundSnapshot s, Guid roundId)
    {
        var cards = Evaluator.Cards(s, roundId);
        if (!cards.HasCounters && !cards.HasInvocations) return [];

        var writes = new List<Write>();
        writes.AddRange(s.SpellCasts
            .Where(c => c.RoundId == roundId && !c.CastInputs.Has("courage_token_cast_id"))
            .Select(c => (Cast: c, Negated: RoundQueries.IsNegated(c.Id, c.CardInstanceId, c.Negated, cards.NegatedGroups, cards.ClrRows)))
            .Where(x => x.Negated != x.Cast.Negated)
            .Select(x => new UpdateCastFlags(WorkingCast.From(x.Cast).Flags() with { Negated = x.Negated })));

        foreach (var c in cards.Casts.Where(c => !c.Synthesized && !c.Negated && TargetOf(cards, c) is not null && TargetOf(cards, c) != s.SpellCasts.First(r => r.Id == c.Id).TargetPlayerId))
            writes.AddRange(s.ActiveEffects.Where(e => e.SourceCastId == c.Id && e.TargetPlayerId != TargetOf(cards, c))
                .Select(e => new RetargetActiveEffect(e.Id, TargetOf(cards, c)!)));

        foreach (var copy in cards.Casts.Where(c => c.Synthesized))
        {
            writes.Add(new InsertSpellCast(copy.ToRow()));
            if (copy.TargetPlayerId is null || cards.AllCasts[copy.CastInputs.GuidOf("copy_of_cast_id")!.Value] is not { } source || cards.CardOfCast(source) is not { } card) continue;
            if (ActiveEffectPersistence.Record(s, writes, cards.RoomId, copy.CasterId, copy.TargetPlayerId, card.Id, copy.EffectKind, copy.EffectParams, copy.Id) is { } effect)
                writes.Add(effect);
        }
        return writes;
    }

    /// <summary>The round as its dice cards see it: every card on the player it ends up on. Only for working out the dice.
    /// The stored casts keep who they were played on.</summary>
    public static RoundSnapshot ForTheDice(RoundSnapshot s, Guid roundId)
    {
        var cards = Evaluator.Cards(s, roundId);
        if (!cards.HasCounters && !cards.HasInvocations) return s;

        SpellCastRow? Seen(SpellCastRow row)
        {
            if (row.RoundId != roundId) return row;
            var c = cards.AllCasts[row.Id];
            // A copy of a dice card has its own dice already, unless it's between two players.
            if (c.CastInputs.Flag("is_copy") && c.EffectKind != EffectKind.RollPairTransform.ToWire()) return null;
            var turnedBackBy = cards.ClrRows.Where(r => r.RedirectTo is not null && r.VictimGroup == c.CardInstanceId).Select(r => r.CounterCaster).ToHashSet();
            var inputs = row.CastInputs;
            if (turnedBackBy.Count > 0 && inputs.Read<PairTransformInputs>()?.Pair is { } pair)
                inputs = SnapshotPatchState.MergeObject(inputs, DomainJson.ToJsonObject(new PairTransformInputs([.. pair.Select(p => turnedBackBy.Contains(p) ? c.CasterId : p)])));
            if (turnedBackBy.Count > 0 && c.EffectKind is "roll_flip" or "roll_swap")
                inputs = SnapshotPatchState.MergeObject(inputs, DomainJson.ToJsonObject(new SparedInputs([.. turnedBackBy.Order(StringComparer.Ordinal)])));
            return row with { TargetPlayerId = TargetOf(cards, c), Negated = c.Negated, CastInputs = inputs };
        }

        return s with { SpellCasts = [.. s.SpellCasts.Select(Seen).OfType<SpellCastRow>()] };
    }

    /// <summary>Makes a roll again for each player whose Sleeping Camomile, Slipped Spoon or the like was cancelled, or moved
    /// to or from them, after they rolled. Dice they already rolled are used first.</summary>
    public static IReadOnlyList<Write> RollAgain(RoundSnapshot s, RoundSnapshot forTheDice, Guid roundId, IDieRoller dice)
    {
        var seen = forTheDice.SpellCasts.ToDictionary(c => c.Id);
        var played = s.SpellCasts.Where(c => c.RoundId == roundId && c.EffectKind is "fixed_roll" or "advantage" or "disadvantage" && !c.CastInputs.Flag("is_copy")).ToList();
        var changed = played.Where(c => seen[c.Id].Negated || seen[c.Id].TargetPlayerId != c.TargetPlayerId).ToList();
        if (changed.Count == 0) return [];

        // Each step is recorded again below, on whoever it now applies to.
        var writes = new List<Write>(changed.Select(c => new SetCastRollTransform(c.Id,
            DomainJson.ToJson(new RollTransformPayload(c.EffectKind!, EffectKinds.RollTransformOrder(c.EffectKind!), [])))));
        var players = changed.SelectMany(c => new[] { c.TargetPlayerId, seen[c.Id].TargetPlayerId }).OfType<string>().Distinct().Order(StringComparer.Ordinal);
        foreach (var player in players)
        {
            if (s.Rolls.FirstOrDefault(r => r.RoundId == roundId && r.Layer == 0 && r.PlayerId == player) is not { } roll) continue;

            var steps = played.Select(c => c.CastInputs.Read<RollTransformPayload>("roll_transform")).OfType<RollTransformPayload>()
                .Where(t => t.Players?.Any(p => p.PlayerId == player) == true).ToList();
            var both = steps.Select(t => t.Dice).FirstOrDefault(d => d is not null);
            var first = steps.FirstOrDefault(t => t.Kind == "fixed_roll")?.Players!.First(p => p.PlayerId == player).Before is { } rolled ? (int)rolled
                : both?[0] ?? roll.Value;
            var second = both is { Count: > 1 } ? both[1] : roll.DiscardedValue;

            var before = SnapshotPatcher.Apply(forTheDice, writes);
            before = before with { Rolls = [.. before.Rolls.Where(r => r != roll)] };
            if (roll.InputMode == "manual")
                // They read out the die they kept, so advantage and disadvantage they already had are in it.
                before = before with
                {
                    SpellCasts = [.. before.SpellCasts.Where(c => c.EffectKind is not ("advantage" or "disadvantage") || changed.Any(x => x.Id == c.Id) || c.TargetPlayerId != player)],
                    ActiveEffects = [.. before.ActiveEffects.Where(e => e.EffectKind is not ("advantage" or "disadvantage") || e.TargetPlayerId != player)],
                };

            foreach (var write in RollSubmission.Auto(before, roundId, player, new KnownDice([first, .. second is { } two ? new[] { two } : []], dice)).Writes)
                writes.Add(write is InsertRoll again ? new ReplaceRoll(roundId, player, again.Value, again.DiscardedValue) : write);
        }
        return writes;
    }

    private static string? TargetOf(EvalContext cards, WorkingCast c) => cards.RedirectMap.TryGetValue(c.Id, out var turnedBack) ? turnedBack : c.TargetPlayerId;

    /// <summary>Dice already on the table, then fresh ones.</summary>
    private sealed class KnownDice(IEnumerable<int> known, IDieRoller fresh) : IDieRoller
    {
        private readonly Queue<int> _known = new(known);
        public int Roll(int sides) => _known.TryDequeue(out var die) ? die : fresh.Roll(sides);
    }
}
