using System.Text.Json;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Shared casting-time effect helpers used across <see cref="SpellCasting"/>,
/// <see cref="ReactionCasting"/>, and <see cref="ActiveEffectPersistence"/>:
/// table/other-player fan-out, eager <c>dice_modifier</c> pre-rolling, and
/// eager-copy / backfire RNG drawing.
/// </summary>
internal static class CastEffectHelpers
{
    public static bool IsTableRole(string? targetRole) =>
        targetRole is "TABLE" or "ALL_OTHER_PLAYERS";

    /// <summary>A card with exactly one effect row reports it; any other has none.</summary>
    public static SpellCardEffectRow? SoleEffect(RoundSnapshot s, Guid cardId)
    {
        SpellCardEffectRow? sole = null;
        foreach (var e in s.SpellCardEffects)
        {
            if (e.CardId != cardId) continue;
            if (sole is not null) return null;
            sole = e;
        }
        return sole;
    }

    /// <summary>Whether a cast is awaiting an explicit player target (deferred target, not a table/all-other-players fan-out).</summary>
    public static bool IsAwaitingExplicitTarget(SpellCastRow cast) =>
        cast.TargetPending && !IsTableRole(cast.TargetRole);

    /// <summary>Parses the <c>tiers</c> array from a dispel effect's <c>effect_params</c>.</summary>
    public static HashSet<string> DispelTiers(JsonElement? effectParams) =>
        effectParams.Get("tiers").Items()
            .Where(t => t.ValueKind == JsonValueKind.String)
            .Select(t => t.GetString()!)
            .ToHashSet();

    /// <summary>Live active effects that can be dispelled by a dispel covering <paramref name="tiers"/>.</summary>
    public static IEnumerable<(ActiveEffectRow Effect, SpellCardRow Card)> DispellableEffects(
        IEnumerable<ActiveEffectRow> live,
        IReadOnlyDictionary<Guid, SpellCardRow> cardsById,
        IReadOnlySet<string> tiers)
    {
        foreach (var e in live)
        {
            if (e.IsUndispellable) continue;
            if (cardsById.TryGetValue(e.CardId, out var card) && tiers.Contains(card.Tier))
                yield return (e, card);
        }
    }

    /// <summary>Whether a cast row represents a targetable spell card (excluding Courage Token spends, #439).</summary>
    public static bool IsTargetableCast(SpellCastRow cast) =>
        !cast.CastInputs.Has("courage_token_cast_id");

    public static IReadOnlyList<string> OrderedParticipants(RoundSnapshot s, Guid roundId) =>
        [.. s.RoundParticipants
            .Where(p => p.RoundId == roundId)
            .Select(p => p.PlayerId)
            .Order(StringComparer.Ordinal)];

    /// <summary>Enumerates the fanned-out target players and pre-rolled <c>dice_modifier</c> inputs
    /// for a <c>TABLE</c> or <c>ALL_OTHER_PLAYERS</c> effect in ordinal participant order.</summary>
    public static IEnumerable<(string PlayerId, JsonElement? CastInputs)> FanOutTargets(
        IEnumerable<string> orderedParticipants,
        string? targetRole,
        string casterId,
        string? effectKind,
        JsonElement? effectParams,
        IDieRoller dice,
        string diceContext)
    {
        foreach (var participant in orderedParticipants)
        {
            if (targetRole == "ALL_OTHER_PLAYERS" && participant == casterId) continue;
            yield return (participant, PreRollDiceModifier(effectKind, effectParams, dice, diceContext));
        }
    }

    /// <summary>For a <c>dice_modifier</c> effect whose die rolls eagerly (chosen-player casts and
    /// table/reaction fan-outs), parses the spec, rolls it, and returns the typed <c>dice_roll</c>
    /// cast_inputs payload; returns null for other effect kinds.</summary>
    public static JsonElement? PreRollDiceModifier(
        string? effectKind,
        JsonElement? effectParams,
        IDieRoller dice,
        string context)
    {
        if (effectKind != EffectKind.DiceModifier.ToWire()) return null;
        var total = DiceSpec.Parse(effectParams.Text("dice"), context).Roll(dice);
        return DomainJson.ToElement(new DiceRollInputs(total));
    }

    /// <summary>Rolls a <c>dice_modifier</c>'s dice spec if parseable (or <paramref name="fallback"/>
    /// if provided); returns null when the spec is missing/invalid and no fallback was given.</summary>
    public static int? TryRollDiceModifier(JsonElement? effectParams, IDieRoller dice, DiceSpec? fallback = null) =>
        (DiceSpec.TryParse(effectParams.Text("dice")) ?? fallback)?.Roll(dice);

    public static IEnumerable<SpellCastRow> OrderedCastGroup(RoundSnapshot s, Guid cardInstanceId) =>
        s.SpellCasts.Where(c => c.CardInstanceId == cardInstanceId).OrderBy(c => c.Seq);

    /// <summary>_rr_build_copy_inputs: every fresh copy RNG for Saucerer's Apprentice, drawn now and
    /// keyed by the copied row's id, so resolve_round stays pure.</summary>
    public static CopyInputsPayload BuildCopyInputs(
        RoundSnapshot s, Guid roundId, Guid sourceGroup, string apprentice, IDieRoller dice)
    {
        var byCast = new Dictionary<string, CopyCastInput>();
        int? apprRoll = s.Rolls.FirstOrDefault(r => r.RoundId == roundId && r.PlayerId == apprentice && r.Layer == 0)?.Value;
        foreach (var row in OrderedCastGroup(s, sourceGroup))
        {
            CopyCastInput? output = null;
            var kind = EffectKinds.TryParse(row.EffectKind);
            if (kind == EffectKind.ContestedNegate)
            {
                output = new CopyCastInput(DcD20: dice.Roll(20), Dc: row.CastInputs.Int("dc") ?? 10);
            }
            else if (kind == EffectKind.DiceModifier)
            {
                output = new CopyCastInput(DiceRoll: TryRollDiceModifier(row.EffectParams, dice, fallback: new DiceSpec(1, 6)));
            }
            else if (kind is { } k && (EffectKinds.IsCopyableEager(row.EffectKind) || k == EffectKind.FixedRoll) && apprRoll is { } before)
            {
                output = new CopyCastInput(RollTransform: BuildCopyTransform(k, row.EffectParams, apprentice, before, dice));
            }
            if (output is not null) byCast[row.Id.ToString()] = output;
        }
        return new CopyInputsPayload(byCast);
    }

    /// <summary>_rr_record_backfire (#308): on a natural 1, every server-RNG draw resolve_round needs
    /// to re-apply the victim group's rows onto the reactor.</summary>
    public static BackfirePayload BuildBackfire(RoundSnapshot s, Guid victimGroup, IDieRoller dice)
    {
        var group = OrderedCastGroup(s, victimGroup).ToList();
        var transforms = new List<BackfireTransform>();
        foreach (var row in group.Where(c => EffectKinds.IsCopyableEager(c.EffectKind)).DistinctBy(c => (c.EffectKind, c.EffectParams.Canon())))
            transforms.Add(BuildBackfireTransform(EffectKinds.Parse(row.EffectKind!), dice));

        var diceRolls = new Dictionary<string, int>();
        foreach (var row in group.Where(c => c.EffectKind == EffectKind.DiceModifier.ToWire()))
        {
            if (TryRollDiceModifier(row.EffectParams, dice) is { } rolled)
                diceRolls[row.Id.ToString()] = rolled;
        }
        return new BackfirePayload(transforms, diceRolls);
    }

    private static RollTransformPayload BuildCopyTransform(EffectKind kind, JsonElement? effectParams, string player, int before, IDieRoller dice)
    {
        var (after, rolled) = kind switch
        {
            EffectKind.Advantage => RollCompare(before, dice.Roll(20), Math.Max),
            EffectKind.Disadvantage => RollCompare(before, dice.Roll(20), Math.Min),
            EffectKind.ForcedReroll => (dice.Roll(20), (IReadOnlyList<int>?)null),
            EffectKind.RollFlip => (21 - before, null),
            EffectKind.FixedRoll => (effectParams.Int("value") ?? before, null),
            // roll_swap: a zero-impact copy; there is no coherent swap on one player.
            _ => (before, null),
        };
        return new RollTransformPayload(
            kind.ToWire(),
            kind.RollTransformOrder(),
            [new RollTransformPlayer(player, before, after)],
            Dice: rolled);
    }

    private static BackfireTransform BuildBackfireTransform(EffectKind kind, IDieRoller dice)
    {
        IReadOnlyList<int> extra = kind switch
        {
            EffectKind.Advantage or EffectKind.Disadvantage => [dice.Roll(20), dice.Roll(20)],
            EffectKind.ForcedReroll => [dice.Roll(20)],
            _ => [],
        };
        return new BackfireTransform(kind.ToWire(), kind.RollTransformOrder(), extra);
    }

    private static (int After, IReadOnlyList<int>? Dice) RollCompare(int before, int rolled, Func<int, int, int> pick) =>
        (pick(before, rolled), [before, rolled]);
}
