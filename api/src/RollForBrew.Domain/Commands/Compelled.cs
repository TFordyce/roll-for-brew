using System.Text.Json;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Brewmageddon's Compelled Cast rules (single owner, no reverse dependency on <see cref="LayerReadiness"/>):
/// outstanding compulsions, <see cref="OwesCompelledAction"/>, <see cref="OwesCompelledReaction"/>,
/// <see cref="FinishCompelledCast"/>, <see cref="FixSet"/>, <see cref="ForfeitUntargetableReactions"/>,
/// <see cref="Forfeit"/>, and <see cref="HasLegalTarget"/>.
/// </summary>
public static class Compelled
{
    public sealed record OutstandingCompulsion(string Player, Guid? Instance, string? CastingTime, Guid CompelledBy);

    /// <summary>Whether the round has a Brewmageddon whose compelled set <see cref="FixSet"/> would fix.</summary>
    public static bool HasCompulsion(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Any(c => c.RoundId == roundId && c.EffectKind == EffectKind.CompelCast.ToWire() && !c.Negated);

    /// <summary>Each compulsion of an unnegated Brewmageddon in <paramref name="roundId"/> not yet answered
    /// by a cast stamped <c>compelled_by</c> it, in cast order.</summary>
    public static IReadOnlyList<OutstandingCompulsion> OutstandingCompulsions(
        RoundSnapshot s, Guid roundId, IReadOnlyList<ClrRow>? clr = null)
    {
        var resolvedClr = clr ?? RoundQueries.CastLogResolution(s, roundId);
        var roundCasts = s.SpellCasts.Where(c => c.RoundId == roundId).OrderBy(c => c.Seq).ToList();
        var result = new List<OutstandingCompulsion>();
        foreach (var bm in roundCasts.Where(c => c.EffectKind == EffectKind.CompelCast.ToWire()))
        {
            var negated = bm.Negated || resolvedClr.Any(r => r.VictimGroup == bm.CardInstanceId
                && r.CounterKind == EffectKind.ContestedNegate.ToWire() && r.CounterSucceeded && !r.CounterNegated && !r.CounterBackfired);
            if (negated) continue;

            foreach (var entry in bm.CastInputs.Read<CompelledSetPayload>()?.Compelled ?? [])
            {
                var answered = roundCasts.Any(c => c.CasterId == entry.PlayerId && c.CardInstanceId == entry.CardInstanceId
                    && c.CastInputs.Text("compelled_by") == bm.Id.ToString());
                if (!answered && entry.PlayerId is not null)
                    result.Add(new OutstandingCompulsion(entry.PlayerId, entry.CardInstanceId, entry.CastingTime, bm.Id));
            }
        }
        return result;
    }

    /// <summary>Distinct players who owe a Compelled Cast of <paramref name="castingTime"/> (<c>A</c> or <c>R</c>).</summary>
    public static List<string> OwedCompelledPlayers(
        RoundSnapshot s, Guid roundId, string castingTime, IReadOnlyList<ClrRow>? clr = null) =>
        [.. OutstandingCompulsions(s, roundId, clr)
            .Where(o => o.CastingTime == castingTime)
            .Select(o => o.Player)
            .Distinct()
            .Order(StringComparer.Ordinal)];

    /// <summary>Whether <paramref name="player"/> owes Brewmageddon a compelled Action cast now:
    /// casting and dispelling accept it while the round is closed.</summary>
    public static bool OwesCompelledAction(RoundSnapshot s, Guid roundId, string player) =>
        OwedCompelledPlayers(s, roundId, "A").Contains(player);

    /// <summary>Whether <paramref name="player"/> owes Brewmageddon a compelled Reaction cast:
    /// they cannot pass the Layer-0 Reaction Window (#558).</summary>
    public static bool OwesCompelledReaction(RoundSnapshot s, Guid roundId, string player) =>
        OwedCompelledPlayers(s, roundId, "R").Contains(player);

    /// <summary>When <paramref name="player"/>'s cast of <paramref name="instance"/> answers an outstanding
    /// Brewmageddon compulsion, the card's TABLE and ALL_OTHER_PLAYERS placeholders fan out
    /// (<see cref="ActiveEffectPersistence.FanOut"/>), then every row of the cast is stamped <c>compelled_by</c>.
    /// <paramref name="writes"/> are the cast's writes so far: the outstanding set is judged with its new rows in place.</summary>
    public static IReadOnlyList<Write> FinishCompelledCast(
        RoundSnapshot s, IEnumerable<Write> writes, Guid roundId, string player, Guid instance, IDieRoller dice) =>
        FinishCompelledCast(SnapshotPatcher.Begin(s).Apply(writes), roundId, player, instance, dice);

    /// <summary>Incremental overload operating on an already-patched <see cref="SnapshotPatchState"/>
    /// (avoids re-applying prior writes when the caller already maintains patch state).</summary>
    public static IReadOnlyList<Write> FinishCompelledCast(
        SnapshotPatchState state, Guid roundId, string player, Guid instance, IDieRoller dice)
    {
        if (OutstandingCompulsions(state.Current, roundId).FirstOrDefault(o => o.Player == player && o.Instance == instance) is not { } owed)
            return [];
        var fannedOut = ActiveEffectPersistence.FanOut(state, roundId, instance, dice);
        var stamp = new MergeCastInputs(roundId, instance, player,
            DomainJson.ToJson(new CompelledByInputs(owed.CompelledBy)));
        state.Apply(stamp);
        return [.. fannedOut, stamp];
    }

    /// <summary>Run once the round closes: every unnegated Brewmageddon records each non-excluded
    /// participant's held card, then an owed Action card with no legal target is forfeited.</summary>
    public static IReadOnlyList<Write> FixSet(RoundSnapshot s, Guid roundId, Func<Guid>? newId = null)
    {
        if (!HasCompulsion(s, roundId)) return [];

        var cards = s.SpellCards.ToDictionary(c => c.Id);
        var held = s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.ExcludedAt is null)
            .SelectMany(p => s.DeckInstances.Where(i => i.HeldByPlayer == p.PlayerId && i.Location == "held")
                .Where(i => cards.ContainsKey(i.CardId))
                .Select(i => new CompelledEntry(p.PlayerId, i.Id, cards[i.CardId].CastingTime)))
            .OrderBy(h => h.PlayerId, StringComparer.Ordinal).ThenBy(h => h.CardInstanceId, DomainJson.UuidOrder)
            .ToList();
        var patch = DomainJson.ToJson(new CompelledSetPayload(held));

        var setWrite = new SetCompelledSet(roundId, patch);
        var writes = new List<Write> { setWrite };
        var sim = SnapshotPatcher.Begin(s).Apply(setWrite);
        var mint = newId ?? Guid.NewGuid;
        foreach (var owed in OutstandingCompulsions(sim.Current, roundId).Where(o => o.CastingTime == "A").ToList())
            if (!HasLegalTarget(sim.Current, roundId, owed.Player, owed.Instance, sim.Current.InDeck.ToHashSet()))
                ApplyForfeit(sim, writes, roundId, owed.Player, "no_legal_target", mint);
        return writes;
    }

    /// <summary>As the Layer-0 Reaction Window opens: an owed Reaction card with nothing to answer is forfeited.</summary>
    public static IReadOnlyList<Write> ForfeitUntargetableReactions(RoundSnapshot s, Guid roundId, Func<Guid>? newId = null)
    {
        var writes = new List<Write>();
        var sim = SnapshotPatcher.Begin(s);
        var inDeck = new HashSet<Guid>();
        var mint = newId ?? Guid.NewGuid;
        foreach (var owed in OutstandingCompulsions(s, roundId).Where(o => o.CastingTime == "R").ToList())
            if (!HasLegalTarget(sim.Current, roundId, owed.Player, owed.Instance, inDeck))
                ApplyForfeit(sim, writes, roundId, owed.Player, "no_legal_target", mint);
        return writes;
    }

    /// <summary>The player's first outstanding compulsion is forfeited, or nothing when they owe none.</summary>
    public static IReadOnlyList<Write> Forfeit(RoundSnapshot s, Guid roundId, string player, string reason, Func<Guid>? newId = null)
    {
        var writes = new List<Write>();
        ApplyForfeit(SnapshotPatcher.Begin(s), writes, roundId, player, reason, newId ?? Guid.NewGuid);
        return writes;
    }

    private static void ApplyForfeit(SnapshotPatchState state, List<Write> writes, Guid roundId, string player, string reason, Func<Guid> newId)
    {
        if (OutstandingCompulsions(state.Current, roundId).FirstOrDefault(o => o.Player == player) is not { } owed) return;
        var instance = owed.Instance ?? throw new InvalidOperationException($"_forfeit_compelled_card: {player} owes no card instance");
        var write = new ForfeitCompelledCard(newId(), roundId, player, instance, owed.CastingTime, owed.CompelledBy, reason);
        writes.Add(write);
        state.Apply(write);
    }

    /// <summary>Whether <paramref name="player"/>'s owed card could be legally cast now.</summary>
    public static bool HasLegalTarget(RoundSnapshot s, Guid roundId, string player, Guid? instanceId, IReadOnlySet<Guid> inDeckCardIds)
    {
        var round = s.Rounds.First(r => r.Id == roundId);
        var cardId = s.DeckInstances.FirstOrDefault(i => i.Id == instanceId)?.CardId;
        // SQL found no card and so returned null, which forfeits nothing.
        if (s.SpellCards.FirstOrDefault(c => c.Id == cardId) is not { } card) return true;

        var others = s.RoundParticipants.Count(p => p.RoundId == roundId && p.PlayerId != player && p.ExcludedAt is null);

        if (card.CastingTime == "R")
        {
            if (card.Target == "CARD")
                // Another player's cast to answer. A Courage Token spend (issue #439) isn't a card, so it isn't one.
                return s.SpellCasts.Any(c => c.RoundId == roundId && c.CasterId != player && c.EffectKind != "forfeit"
                    && !((JsonElement?)c.CastInputs).Has("courage_token_cast_id"));
            if (card.Target == "OPPONENT") return others >= 1;
            return card.Target is "SELF" or "PLAYER" or "TABLE";
        }

        // A Detox (dispel) needs a live effect of a tier it can end, and one that can be dispelled at all.
        var dispel = s.SpellCardEffects.Where(e => e.CardId == card.Id && e.EffectKind == "dispel").OrderBy(e => e.Ordinal).FirstOrDefault();
        if (dispel is not null)
        {
            var tiers = ((JsonElement?)dispel.EffectParams).Get("tiers").Items()
                .Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()).ToHashSet();
            var cards = s.SpellCards.ToDictionary(c => c.Id);
            return ActiveEffects.AsOf(s, round.RoomId, roundId)
                .Any(e => !e.IsUndispellable && cards.TryGetValue(e.CardId, out var c) && tiers.Contains(c.Tier));
        }

        if (CardCapabilities.RequiresTwoOtherParticipants(card.Name)) return others >= 2;

        if (CardCapabilities.RequiresTargetHoldingCard(card.Name))
            // Only a player holding a card can be robbed.
            return s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId != player && p.ExcludedAt is null
                && s.DeckInstances.Any(i => i.HeldByPlayer == p.PlayerId && i.Location == "held"));

        if (CardCapabilities.IsGenie(card.Name))
            return s.SpellCards.Any(c => RoundQueries.IsGenieInvokable(s, c, inDeckCardIds));

        if (card.Target == "OPPONENT") return others >= 1;
        return card.Target is "SELF" or "PLAYER" or "CHOSEN_PLAYERS" or "TABLE" or "WILD";
    }
}
