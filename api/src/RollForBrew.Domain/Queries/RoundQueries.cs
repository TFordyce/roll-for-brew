using System.Text.Json;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>One counter or redirect row resolved by the Cast-Log negation fixpoint.</summary>
public sealed record ClrRow(
    Guid CounterCastId, string CounterKind, long CounterSeq, bool CounterNegated, bool CounterSucceeded,
    bool CounterBackfired, int? CounterDcD20, int? CounterDc, string CounterCaster, Guid VictimGroup,
    Guid VictimCastId, string? VictimOrigTarget, string VictimCaster, string? RedirectTo);

/// <summary>A Participant with an active Roll Exemption for Layer 0 (e.g. Loaf of Lipton, Tea Cosy).</summary>
public sealed record RollExemption(string PlayerId, Guid CastId, string CardName);

/// <summary>A live, payable Brew Debt due in this round (Brew IOU, ADR 0005).</summary>
public sealed record BrewDebt(string DebtorPlayerId, Guid CastId, string CardName, Guid BrewIouRoundId);

/// <summary>A previous-round roller skipped by Last Drip because they are absent or Roll-Exempt (#470).</summary>
public sealed record PassedOverRoller(string PlayerId, string Reason);

/// <summary>Authoritative result of Last Drip (<c>prev_round_highest</c>) for a round (ADR 0005).</summary>
public sealed record LastDripResult(string? TargetPlayerId, string? Reason, IReadOnlyList<PassedOverRoller> PassedOver);

/// <summary>
/// Deep, read-only domain queries directly over <see cref="RoundSnapshot"/>. Shared by
/// <see cref="Evaluator"/>, commands, Round Backfill, and <see cref="RoomView.RoomViewProjector"/>
/// without allocating mutable resolver state (<see cref="EvalContext"/>).
/// </summary>
public static class RoundQueries
{
    /// <summary>Cards resolved through a by-name or WILD branch that Genie in the Teapot cannot invoke.</summary>
    private static readonly HashSet<string> GenieNotInvokable =
        ["Bes-Tea", "Tea Leaf", "Spillage", "Chai-nge of Heart", "Bitter Leech", "Tea Heist", "Wild Brew Surge", "Kettle Crash"];

    public static int TierDefaultDc(string tier) => tier switch { "common" => 2, "rare" => 5, _ => 10 };

    /// <summary>Whether Layer 0's Reaction Window has closed. A counter can itself be countered until it does.</summary>
    public static bool IsLayer0WindowClosed(RoundSnapshot s, Guid roundId) =>
        s.Windows.Any(w => w.RoundId == roundId && w.Layer == 0 && w.Status == "closed");

    internal interface IFixpointNode
    {
        bool IsCounter { get; }
        Guid OwnGroup { get; }
        Guid TargetGroup { get; }
        long Seq { get; }
        bool Succeeded { get; }
        bool IsNegated { get; set; }
    }

    internal static void ResolveCounterFixpoint<T>(IList<T> entries) where T : IFixpointNode
    {
        for (var pass = 1; pass <= 2 * entries.Count + 2; pass++)
        {
            var changed = false;
            foreach (var c in entries)
            {
                var neg = entries.Any(d => d.IsCounter && d.TargetGroup == c.OwnGroup
                    && d.Seq > c.Seq && d.Succeeded && !d.IsNegated);
                if (neg != c.IsNegated) { c.IsNegated = neg; changed = true; }
            }
            if (!changed) break;
        }
    }

    private sealed class CounterEntry : IFixpointNode
    {
        public required SpellCastRow Cast;
        public required string Kind;
        public required Guid TargetGroup { get; init; }
        public required Guid OwnGroup { get; init; }
        public required string? VictimOrigTarget;
        public required string VictimCaster;
        public int? DcD20;
        public int? Dc;
        public bool HasBackfire;
        public bool Succeeded { get; init; }
        public bool IsNegated { get; set; }
        public bool IsCounter => Kind == EffectKind.ContestedNegate.ToWire();
        public long Seq => Cast.Seq;
    }

    /// <summary>Recursive Cast-Log counter/redirect negation fixpoint for <paramref name="roundId"/>.</summary>
    public static List<ClrRow> CastLogResolution(RoundSnapshot s, Guid roundId)
    {
        var instances = s.DeckInstances.ToDictionary(d => d.Id);
        var cards = s.SpellCards.ToDictionary(c => c.Id);
        SpellCardRow? CardOf(Guid instId) =>
            instances.TryGetValue(instId, out var i) && cards.TryGetValue(i.CardId, out var c) ? c : null;
        var all = s.SpellCasts.ToDictionary(c => c.Id);
        var roundCasts = s.SpellCasts.Where(c => c.RoundId == roundId).OrderBy(c => c.Seq);
        return CastLogResolution(roundCasts, all, CardOf);
    }

    internal static List<ClrRow> CastLogResolution(
        IEnumerable<SpellCastRow> roundCasts, IReadOnlyDictionary<Guid, SpellCastRow> allCasts,
        Func<Guid, SpellCardRow?> cardOfInstance)
    {
        var counters = new List<CounterEntry>();
        foreach (var c in roundCasts.Where(c => EffectKinds.IsCounter(c.EffectKind)).OrderBy(c => c.Seq))
        {
            if (c.ParentCastId is not { } pid || !allCasts.TryGetValue(pid, out var tgt)) continue;
            if (cardOfInstance(tgt.CardInstanceId) is not { } tcard) continue;
            var isRedirect = c.EffectKind == EffectKind.Redirect.ToWire();
            int? dc = isRedirect ? null : c.CastInputs.Int("dc") ?? TierDefaultDc(tcard.Tier);
            var d20 = c.CastInputs.Int("dc_d20");
            counters.Add(new CounterEntry
            {
                Cast = c, Kind = c.EffectKind!, TargetGroup = tgt.CardInstanceId, OwnGroup = c.CardInstanceId,
                VictimOrigTarget = tgt.TargetPlayerId, VictimCaster = tgt.CasterId, DcD20 = d20, Dc = dc,
                HasBackfire = c.CastInputs.Has("backfire"),
                Succeeded = isRedirect || (d20 is { } v && v >= (c.CastInputs.Int("dc") ?? TierDefaultDc(tcard.Tier))),
            });
        }
        if (counters.Count == 0) return [];

        ResolveCounterFixpoint(counters);

        return counters.Select(c => new ClrRow(
            c.Cast.Id, c.Kind, c.Cast.Seq, c.IsNegated, c.Succeeded, c.HasBackfire && !c.IsNegated, c.DcD20, c.Dc,
            c.Cast.CasterId, c.TargetGroup, c.Cast.ParentCastId!.Value, c.VictimOrigTarget, c.VictimCaster,
            c.Kind == EffectKind.Redirect.ToWire() && !c.IsNegated ? c.VictimCaster : null)).ToList();
    }

    /// <summary>Participants with a live Roll Exemption in <paramref name="roundId"/>.
    /// When <paramref name="requireClosedWindowForCounters"/> is true (default for live reads, previews,
    /// and readiness checks), a counter only ends a Roll Exemption once Layer 0's Reaction Window has closed.</summary>
    public static List<RollExemption> RollExemptions(
        RoundSnapshot s, Guid roundId, bool requireClosedWindowForCounters = true, IReadOnlyList<ClrRow>? clr = null)
    {
        var effectiveClr = requireClosedWindowForCounters && !IsLayer0WindowClosed(s, roundId)
            ? (IReadOnlyList<ClrRow>)[]
            : clr ?? CastLogResolution(s, roundId);
        var instances = s.DeckInstances.ToDictionary(d => d.Id);
        var cards = s.SpellCards.ToDictionary(c => c.Id);
        SpellCardRow? CardOf(Guid instId) =>
            instances.TryGetValue(instId, out var i) && cards.TryGetValue(i.CardId, out var c) ? c : null;
        return RollExemptions(s, roundId, s.SpellCasts.Where(c => c.RoundId == roundId), CardOf, effectiveClr);
    }

    internal static List<RollExemption> RollExemptions(
        RoundSnapshot s, Guid roundId, IEnumerable<SpellCastRow> roundCasts,
        Func<Guid, SpellCardRow?> cardOfInstance, IReadOnlyList<ClrRow> clr)
    {
        var participants = s.RoundParticipants.Where(p => p.RoundId == roundId).Select(p => p.PlayerId).ToHashSet();
        var result = new List<RollExemption>();
        var seen = new HashSet<string>();
        foreach (var sc in roundCasts.OrderBy(c => c.CasterId, StringComparer.Ordinal).ThenBy(c => c.CastAt).ThenBy(c => c.Seq))
        {
            if (!participants.Contains(sc.CasterId) || seen.Contains(sc.CasterId)) continue;
            if (!sc.EffectParams.Flag("exempt_from_rolling") || sc.CastInputs.Has("is_copy")) continue;
            if (cardOfInstance(sc.CardInstanceId) is not { } card) continue;
            var countered = clr.Any(r => r.VictimGroup == sc.CardInstanceId && r.CounterKind == "contested_negate"
                && r.CounterSucceeded && !r.CounterNegated && !r.CounterBackfired);
            if (countered) continue;
            seen.Add(sc.CasterId);
            result.Add(new RollExemption(sc.CasterId, sc.Id, card.Name));
        }
        return result;
    }

    /// <summary>The oldest unpaid, payable Brew Debt among non-excluded, non-immune Participants of
    /// <paramref name="roundId"/> (while Layer 0 has no rolls yet). Crosses rooms of the same
    /// <c>is_test</c> kind (ADR 0005).</summary>
    public static BrewDebt? BrewDebtDue(RoundSnapshot s, Guid roundId, IReadOnlyList<ActiveEffectRow>? liveEffects = null)
    {
        if (s.Rolls.Any(r => r.RoundId == roundId && r.Layer == 0)) return null;
        var round = s.Rounds.First(r => r.Id == roundId);
        var asOf = round.ClosedAt ?? s.DbNow;
        var roomIsTest = s.Rooms.FirstOrDefault(rm => rm.Id == round.RoomId)?.IsTest;
        var live = liveEffects ?? ActiveEffects.AsOf(s, round.RoomId, roundId);
        var instances = s.DeckInstances.ToDictionary(d => d.Id);
        var cards = s.SpellCards.ToDictionary(c => c.Id);
        var paid = s.Rounds
            .Where(r => r.BrewerSource == "brew_debt" && r.Id != roundId && r.BrewerSourceCastId is not null)
            .Select(r => r.BrewerSourceCastId!.Value)
            .ToHashSet();

        var due = new List<(DateTimeOffset ResolvedAt, DateTimeOffset CastAt, long Seq, BrewDebt Debt)>();
        foreach (var player in s.RoundParticipants
                     .Where(p => p.RoundId == roundId && p.ExcludedAt is null)
                     .Select(p => p.PlayerId).Distinct())
        {
            if (live.Any(e => e.EffectKind == "brewer_immunity" && e.TargetPlayerId == player)) continue;
            foreach (var c in s.SpellCasts.Where(c => c.CasterId == player))
            {
                if (paid.Contains(c.Id)) continue;
                if (!instances.TryGetValue(c.CardInstanceId, out var inst) || !cards.TryGetValue(inst.CardId, out var card)) continue;
                foreach (var iou in s.Rounds.Where(r => r.BrewerSource == "brew_iou" && r.BrewerSourceCastId == c.Id
                             && r.Id != roundId && r.Status == "resolved"
                             && r.ResolvedAt is not null && r.ResolvedAt < asOf))
                    if (s.Rooms.FirstOrDefault(rm => rm.Id == iou.RoomId)?.IsTest == roomIsTest)
                        due.Add((iou.ResolvedAt!.Value, c.CastAt, c.Seq, new BrewDebt(player, c.Id, card.Name, iou.Id)));
            }
        }
        return due.OrderBy(d => d.ResolvedAt).ThenBy(d => d.CastAt).ThenBy(d => d.Seq).Select(d => d.Debt).FirstOrDefault();
    }

    /// <summary>Authoritative Last Drip (<c>prev_round_highest</c>) target walk (ADR 0005, #470),
    /// shared by Phase 5 and the RoomView cast-time notice.</summary>
    public static LastDripResult LastDripTarget(
        RoundSnapshot s, Guid roundId, bool requireClosedWindowForCounters = true, IReadOnlyList<ClrRow>? clr = null)
    {
        var round = s.Rounds.First(r => r.Id == roundId);
        var prev = s.Rounds
            .Where(r => r.RoomId == round.RoomId && r.Status == "resolved" && r.Id != round.Id && r.StartedAt < round.StartedAt)
            .OrderByDescending(r => r.StartedAt).ThenBy(r => r.Id, DomainJson.UuidOrder)
            .FirstOrDefault();
        if (prev is null) return new LastDripResult(null, "no_previous_round", []);

        var exempt = RollExemptions(s, roundId, requireClosedWindowForCounters, clr).Select(x => x.PlayerId).ToHashSet();
        var passedOver = new List<PassedOverRoller>();
        foreach (var r in s.Rolls.Where(x => x.RoundId == prev.Id && x.Layer == 0)
                     .OrderByDescending(x => x.Value).ThenBy(x => x.ModifierSnapshot).ThenBy(x => x.PlayerId, StringComparer.Ordinal))
        {
            var absent = !s.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == r.PlayerId);
            if (!absent && !exempt.Contains(r.PlayerId)) return new LastDripResult(r.PlayerId, null, passedOver);
            passedOver.Add(new PassedOverRoller(r.PlayerId, absent ? "absent" : "roll_exempt"));
        }
        return new LastDripResult(null, "no_eligible_roller", passedOver);
    }

    /// <summary>Default lowest-roller selection shared by Phase 5, Tie-Break Reroll layers, and Round Backfill.
    /// Natural 1s (not reduced by a dice tick) force selection among natural 1s by lowest modifier;
    /// all natural 20s go to lowest modifier; otherwise natural 20s are excluded and lowest total wins.</summary>
    public static List<string> PickLowest(
        IReadOnlyList<string> players, IReadOnlyList<int> rolls, IReadOnlyList<decimal> modifiers, IReadOnlyList<bool>? diceReduced = null)
    {
        bool Reduced(int i) => diceReduced is not null && i < diceReduced.Count && diceReduced[i];
        var idx = Enumerable.Range(0, players.Count).ToList();
        List<string> Named(IEnumerable<int> ix) => ix.Select(i => players[i]).OrderBy(p => p, StringComparer.Ordinal).ToList();

        var nat1 = idx.Where(i => rolls[i] == 1 && !Reduced(i)).ToList();
        if (nat1.Count > 0)
        {
            var min = nat1.Min(i => modifiers[i]);
            return Named(nat1.Where(i => modifiers[i] == min));
        }
        if (idx.All(i => rolls[i] == 20))
        {
            if (idx.Count == 0) return [];
            var min = idx.Min(i => modifiers[i]);
            return Named(idx.Where(i => modifiers[i] == min));
        }
        var rest = idx.Where(i => rolls[i] != 20).ToList();
        var lowest = rest.Min(i => rolls[i] + modifiers[i]);
        return Named(rest.Where(i => rolls[i] + modifiers[i] == lowest));
    }

    /// <summary>Durable base modifier for <paramref name="playerId"/> in <paramref name="roomId"/>:
    /// earned Modifier Gains from resolved rounds plus logged Modifier Adjustments.</summary>
    public static decimal BaseModifier(RoundSnapshot s, Guid roomId, string playerId) =>
        s.Rounds
            .Where(r => r.RoomId == roomId && r.BrewerId == playerId && r.Status == "resolved")
            .Sum(r => (decimal)r.BrewerModifierGain)
        + s.ModifierAdjustments
            .Where(m => m.RoomId == roomId && m.TargetPlayerId == playerId)
            .Sum(m => (decimal)m.Delta);

    /// <summary>Spell Modifier Delta for <paramref name="playerId"/> in <paramref name="roomId"/>:
    /// sum of non-negated persistent modifier transfers and spends at each round's active generation.</summary>
    public static decimal SpellModifierDelta(RoundSnapshot s, Guid roomId, string playerId, Guid? excludeRoundId = null)
    {
        var rounds = s.Rounds.Where(r => r.RoomId == roomId).ToDictionary(r => r.Id);
        decimal sum = 0;
        foreach (var sc in s.SpellCasts)
        {
            if (!rounds.TryGetValue(sc.RoundId, out var r)) continue;
            if (sc.TargetPlayerId != playerId) continue;
            if (!EffectKinds.IsPersistentTransfer(sc.EffectKind)) continue;
            if (sc.Negated) continue;
            if (sc.Generation != r.ReplayGeneration) continue;
            if (excludeRoundId is { } ex && sc.RoundId == ex) continue;
            sum += sc.EffectParams.Dec("delta") ?? 0;
        }
        return sum;
    }

    /// <summary>Recomputed <c>room_players.modifier</c> cache: BaseModifier + rounded SpellModifierDelta.</summary>
    public static int ModifierCache(RoundSnapshot s, Guid roomId, string playerId)
    {
        var (cups, adjustments, spellEffects) = ModifierBreakdown(s, roomId, playerId);
        return cups + adjustments + spellEffects;
    }

    /// <summary>The three durable sources of a player's live room modifier: cups made as brewer,
    /// logged Modifier Adjustments, and the Spell Modifier Delta.</summary>
    public static (int CupsMade, int Adjustments, int SpellEffects) ModifierBreakdown(RoundSnapshot s, Guid roomId, string playerId)
    {
        var cups = s.Rounds
            .Where(r => r.RoomId == roomId && r.BrewerId == playerId && r.Status == "resolved")
            .Sum(r => r.BrewerModifierGain);
        var adjustments = s.ModifierAdjustments
            .Where(m => m.RoomId == roomId && m.TargetPlayerId == playerId)
            .Sum(m => m.Delta);
        var spellEffects = (int)Math.Round(SpellModifierDelta(s, roomId, playerId, null), MidpointRounding.AwayFromZero);
        return (cups, adjustments, spellEffects);
    }

    /// <summary>First free hand slot for <paramref name="playerId"/>: <c>held</c>, else <c>pending_swap</c>, else null.</summary>
    public static string? FreeHandSlot(IEnumerable<DeckInstanceRow> deck, string playerId)
    {
        var hasHeld = false;
        var hasPending = false;
        foreach (var i in deck)
        {
            if (i.HeldByPlayer != playerId) continue;
            if (i.Location == "held") hasHeld = true;
            else if (i.Location == "pending_swap") hasPending = true;
        }
        return !hasHeld ? "held" : !hasPending ? "pending_swap" : null;
    }

    public static string? FreeHandSlot(RoundSnapshot s, string playerId) => FreeHandSlot(s.DeckInstances, playerId);

    /// <summary>Unresolved, unnegated, non-abandoned Tea Party Revolt casts in <paramref name="roundId"/>.</summary>
    public static IReadOnlyList<SpellCastRow> OutstandingRevoltCasts(RoundSnapshot s, Guid roundId) =>
        [.. s.SpellCasts.Where(c => c.RoundId == roundId && c.EffectKind == "tea_maker_override"
            && ((JsonElement?)c.EffectParams).Text("picker") == "lowest_roller"
            && !c.Negated && c.TargetPlayerId is null && !c.CastInputs.Has("revolt_pick_abandoned"))];

    /// <summary>Participants expected to roll in <paramref name="layer"/> of <paramref name="roundId"/>,
    /// in ordinal order. At Layer 0, a payable Brew Debt leaves nobody rolling, and Roll-Exempt
    /// participants are omitted (a counter only ends a Roll Exemption once Layer 0's window closes).</summary>
    public static IReadOnlyList<string> ExpectedRollers(
        RoundSnapshot s, Guid roundId, int layer, IReadOnlyList<ClrRow>? clr = null)
    {
        if (layer > 0)
            return [.. s.RoundLayerParticipants
                .Where(p => p.RoundId == roundId && p.Layer == layer && p.ExcludedAt is null)
                .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];

        if (BrewDebtDue(s, roundId) is not null) return [];

        var exempt = RollExemptions(s, roundId, requireClosedWindowForCounters: true, clr)
            .Select(e => e.PlayerId).ToHashSet();
        return [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.ExcludedAt is null && !exempt.Contains(p.PlayerId))
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal)];
    }

    /// <summary>The Revolt Picker (lowest raw Layer-0 roller, ties by smallest player id), or null until
    /// every expected Layer-0 roller has rolled.</summary>
    public static string? RevoltPicker(RoundSnapshot s, Guid roundId, int? expectedRollerCount = null)
    {
        var rolls = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == 0).ToList();
        var expected = expectedRollerCount ?? ExpectedRollers(s, roundId, 0).Count;
        if (rolls.Count < expected) return null;
        return rolls.OrderBy(r => r.Value).ThenBy(r => r.PlayerId, StringComparer.Ordinal).FirstOrDefault()?.PlayerId;
    }

    /// <summary>Why Genie in the Teapot cannot invoke <paramref name="named"/>, or null if it can.
    /// Single source of truth shared by <see cref="SpellCasting"/> and <see cref="Compelled"/>.</summary>
    public static string? GenieRefusalReason(RoundSnapshot s, SpellCardRow named, IReadOnlySet<Guid> inDeckCardIds)
    {
        if (named.Name == "Genie in the Teapot" || named.Tier == "epic" || named.CastingTime != "A")
            return "cast_spell_card: Genie can only name a non-Epic Action card";
        if (GenieNotInvokable.Contains(named.Name) || named.Target == "WILD")
            return $"cast_spell_card: {named.Name} cannot be invoked by Genie yet";
        if (!s.SpellCardEffects.Any(e => e.CardId == named.Id && e.TargetRole != "WILD"))
            return $"cast_spell_card: {named.Name} has no invokable effect";
        if (!inDeckCardIds.Contains(named.Id))
            return $"cast_spell_card: {named.Name} is not available in the deck";
        return null;
    }

    /// <summary>Whether Genie in the Teapot can legally invoke <paramref name="card"/>.</summary>
    public static bool IsGenieInvokable(RoundSnapshot s, SpellCardRow card, IReadOnlySet<Guid> inDeckCardIds) =>
        GenieRefusalReason(s, card, inDeckCardIds) is null;
}
