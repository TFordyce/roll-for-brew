using System.Text.Json;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Resolver.Phases;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>Whether a card has anybody to act on right now. One that hasn't can't be played (#715, #727).</summary>
public static class CardPlayability
{
    /// <summary>Why <paramref name="player"/> can't play <paramref name="card"/> right now, or null if they can.</summary>
    public static Refusal? BlockedBy(RoundSnapshot s, Guid roundId, SpellCardRow card, string player)
    {
        foreach (var e in s.SpellCardEffects.Where(e => e.CardId == card.Id))
        {
            var kind = EffectKinds.TryParse(e.EffectKind);
            var blocked = (kind, ((JsonElement?)e.EffectParams).Text("mode")) switch
            {
                (EffectKind.TeaMakerOverride, "prev_round_highest") => LastDrip(s, roundId, player),
                (EffectKind.TeaMakerOverride, "highest_modifier") => DripTray(s, roundId, player),
                (EffectKind.NamedTeaMakerRolloff, _) => LooseLeaf(s, roundId, player),
                _ => NobodyToPick(s, roundId, player, card.Target, e.EffectKind, e.EffectParams),
            };
            if (blocked is not null) return blocked;
        }
        return null;
    }

    /// <summary>Why <paramref name="target"/> can't be picked for an effect, or null if they can. If nobody can be,
    /// anyone will do and the effect does nothing, so a card already played never holds the round up.</summary>
    public static Refusal? RefusesTarget(
        RoundSnapshot s, Guid roundId, string caster, string stamp, string? effectKind, JsonElement? effectParams, string target)
    {
        if (Rule(s, roundId, caster, effectKind, effectParams) is not { } rule || rule.Allows(target)) return null;
        return Pickable(s, roundId, caster, stamp).Any(rule.Allows) ? rule.Refusal : null;
    }

    /// <summary>Whether a card <paramref name="caster"/> played can make <paramref name="player"/> brew. The Earl can be
    /// made to, passing the title to the caster, unless the caster is the Earl.</summary>
    public static bool CanBeMadeToBrew(IReadOnlyList<ActiveEffectRow> live, string player, string caster) =>
        live.Where(e => e.TargetPlayerId == player && e.EffectKind == EffectKind.BrewerImmunity.ToWire())
            .All(e => ActiveEffects.IsEarl(e) && player != caster);

    private sealed record TargetRule(Refusal Refusal, Func<string, bool> Allows);

    private static TargetRule? Rule(RoundSnapshot s, Guid roundId, string caster, string? effectKind, JsonElement? effectParams)
    {
        switch (EffectKinds.TryParse(effectKind))
        {
            case EffectKind.TeaMakerOverride when effectParams.Text("mode") is "chosen" or "conditional_chosen":
                var live = Live(s, roundId);
                return new TargetRule(Refusals.TargetCannotMakeTea, p => CanBeMadeToBrew(live, p, caster));
            case EffectKind.ForcedReroll:
                var skipping = NotRolling(s, roundId);
                return new TargetRule(Refusals.TargetNotRolling, p => !skipping.Contains(p));
            default:
                return null;
        }
    }

    private static Refusal? NobodyToPick(
        RoundSnapshot s, Guid roundId, string player, string stamp, string effectKind, JsonElement? effectParams)
    {
        if (Rule(s, roundId, player, effectKind, effectParams) is not { } rule) return null;
        var pickable = Pickable(s, roundId, player, stamp);
        // Before anyone else has joined, a card that picks later can still be played.
        return pickable.Count == 0 || pickable.Any(rule.Allows) ? null : Refusals.NoValidTarget;
    }

    private static Refusal? LastDrip(RoundSnapshot s, Guid roundId, string player)
    {
        var drip = RoundQueries.LastDripTarget(s, roundId);
        return drip.Reason switch
        {
            "no_previous_round" => Refusals.NoPreviousRound,
            not null => Refusals.LastTeaMakerAbsent,
            null => CanBeMadeToBrew(Live(s, roundId), drip.TargetPlayerId!, player) ? null : Refusals.NoValidTarget,
        };
    }

    private static Refusal? DripTray(RoundSnapshot s, Guid roundId, string player)
    {
        var ctx = Evaluator.Modifiers(s, roundId);
        if (ctx.Rollers.Count == 0) return null;
        var live = Live(s, roundId);
        return Phase5TeaMaker.HighestModifiers(ctx, ctx.Modifiers).Any(p => CanBeMadeToBrew(live, p, player)) ? null : Refusals.NoValidTarget;
    }

    private static Refusal? LooseLeaf(RoundSnapshot s, Guid roundId, string player)
    {
        var active = Pickable(s, roundId, player, "PLAYER");
        var live = Live(s, roundId);
        var skipping = NotRolling(s, roundId);
        return active.Count >= Phase5TeaMaker.LooseLeafNeeds
            && active.Any(p => p != player && !skipping.Contains(p) && CanBeMadeToBrew(live, p, player))
            ? null : Refusals.NoValidTarget;
    }

    private static List<string> Pickable(RoundSnapshot s, Guid roundId, string player, string stamp) =>
        [.. s.RoundParticipants.Where(p => p.RoundId == roundId && p.ExcludedAt is null).Select(p => p.PlayerId)
            .Where(p => stamp switch { "OPPONENT" => p != player, "SELF" => p == player, _ => true })];

    private static HashSet<string> NotRolling(RoundSnapshot s, Guid roundId) =>
        [.. RoundQueries.RollExemptions(s, roundId).Select(e => e.PlayerId)];

    private static IReadOnlyList<ActiveEffectRow> Live(RoundSnapshot s, Guid roundId) =>
        ActiveEffects.AsOf(s, s.Rounds.First(r => r.Id == roundId).RoomId, roundId);
}
