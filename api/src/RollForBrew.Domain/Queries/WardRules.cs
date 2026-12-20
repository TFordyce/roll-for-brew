using System.Text.Json;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>A live ward that matched a domain/polarity, <c>block_copy</c>, or <c>block_earned_modifier</c> check.</summary>
public sealed record WardHit(Guid CastId, string CardName, bool BlockEarnedModifier = false);

/// <summary>
/// Single authoritative ward matching rules over live active effects (<see cref="ActiveEffects.AsOf"/>).
/// Unifies ward checks across the resolver (Phase 0b/2/3/4a/4b/4c/5), RollShim, RollSubmission,
/// SpellCasting (Bes-Tea, Tea Leaf, Spillage, Chai-nge of Heart), and ReplayScrap.
/// </summary>
public static class WardRules
{
    /// <summary>Whether <paramref name="effect"/> is a ward matching <paramref name="domain"/> and
    /// <paramref name="polarity"/>. A neutral change is never warded.</summary>
    public static bool Matches(ActiveEffectRow effect, string domain, string polarity) =>
        effect.EffectKind == EffectKind.Ward.ToWire()
        && ((JsonElement?)effect.EffectParams).Read<WardSpec>() is { } spec
        && spec.Matches(domain, polarity);

    /// <summary>Earliest matching live ward on <paramref name="targetPlayerId"/> for <paramref name="roundId"/>
    /// that predates <paramref name="beforeSeq"/> (when both are in the same round).</summary>
    public static WardHit? FindHit(
        RoundSnapshot s, Guid roundId, string targetPlayerId, string domain, string polarity, long? beforeSeq = null)
    {
        if (polarity == "neutral") return null;
        var round = s.Rounds.First(r => r.Id == roundId);
        var live = ActiveEffects.AsOf(s, round.RoomId, roundId);
        var casts = s.SpellCasts.ToDictionary(c => c.Id);
        return FindHit(s, live, casts, roundId, targetPlayerId, domain, polarity, beforeSeq);
    }

    /// <summary>Earliest matching live ward using precomputed <paramref name="liveEffects"/> and <paramref name="casts"/>.</summary>
    public static WardHit? FindHit(
        RoundSnapshot s, IReadOnlyList<ActiveEffectRow> liveEffects, IReadOnlyDictionary<Guid, SpellCastRow> casts,
        Guid roundId, string targetPlayerId, string domain, string polarity, long? beforeSeq = null)
    {
        if (polarity == "neutral") return null;
        var hit = liveEffects
            .Where(e => e.TargetPlayerId == targetPlayerId && Matches(e, domain, polarity))
            .Where(e => !casts.TryGetValue(e.SourceCastId, out var wc) || wc.RoundId != roundId || beforeSeq is null || wc.Seq < beforeSeq)
            .OrderBy(e => e.CreatedAt)
            .FirstOrDefault();
        if (hit is null || s.SpellCards.FirstOrDefault(c => c.Id == hit.CardId) is not { } card) return null;
        return new WardHit(hit.SourceCastId, card.Name, ((JsonElement?)hit.EffectParams).Flag("block_earned_modifier"));
    }

    /// <summary>Earliest live <c>block_copy</c> ward (e.g. Bag for Life) on <paramref name="targetPlayerId"/>
    /// as of <paramref name="roundId"/>. Always filtered through <see cref="ActiveEffects.AsOf"/> so dispelled,
    /// negated, ended, or expired wards never block Bes-Tea, Saucerer's Apprentice, or Brew-merang.</summary>
    public static WardHit? FindBlockCopy(RoundSnapshot s, Guid roundId, string targetPlayerId)
    {
        var round = s.Rounds.First(r => r.Id == roundId);
        return FindBlockCopy(s, ActiveEffects.AsOf(s, round.RoomId, roundId), targetPlayerId);
    }

    /// <summary>Earliest live <c>block_copy</c> ward using precomputed <paramref name="liveEffects"/>.</summary>
    public static WardHit? FindBlockCopy(RoundSnapshot s, IReadOnlyList<ActiveEffectRow> liveEffects, string targetPlayerId)
    {
        var hit = liveEffects
            .Where(e => e.TargetPlayerId == targetPlayerId && e.EffectKind == EffectKind.Ward.ToWire()
                && ((JsonElement?)e.EffectParams).Read<WardSpec>()?.BlockCopy == true)
            .OrderBy(e => e.CreatedAt)
            .FirstOrDefault();
        if (hit is null || s.SpellCards.FirstOrDefault(c => c.Id == hit.CardId) is not { } card) return null;
        return new WardHit(hit.SourceCastId, card.Name);
    }

    /// <summary>Earliest live <c>block_earned_modifier</c> ward (e.g. Eternal Steep) on
    /// <paramref name="targetPlayerId"/> using precomputed <paramref name="liveEffects"/>.</summary>
    public static WardHit? FindEarnedModifierBlock(RoundSnapshot s, IReadOnlyList<ActiveEffectRow> liveEffects, string targetPlayerId)
    {
        var hit = liveEffects
            .Where(e => e.TargetPlayerId == targetPlayerId && e.EffectKind == EffectKind.Ward.ToWire()
                && ((JsonElement?)e.EffectParams).Read<WardSpec>()?.BlockEarnedModifier == true)
            .OrderBy(e => e.CreatedAt)
            .FirstOrDefault();
        if (hit is null || s.SpellCards.FirstOrDefault(c => c.Id == hit.CardId) is not { } card) return null;
        return new WardHit(hit.SourceCastId, card.Name, BlockEarnedModifier: true);
    }

    /// <summary>Participants of <paramref name="roundId"/> holding a live negative-polarity roll-domain ward,
    /// whose Layer-0 roll stays frozen across a Round replay scrap (#351).</summary>
    public static IReadOnlyList<string> FrozenRollersOnReplay(RoundSnapshot s, Guid roundId)
    {
        var round = s.Rounds.First(r => r.Id == roundId);
        var participants = s.RoundParticipants.Where(p => p.RoundId == roundId).Select(p => p.PlayerId).ToHashSet();
        return [.. ActiveEffects.AsOf(s, round.RoomId, roundId)
            .Where(e => Matches(e, "roll", "negative") && participants.Contains(e.TargetPlayerId))
            .Select(e => e.TargetPlayerId)
            .Distinct()
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>_rr_ward_wards_ward: whether an earlier ward's domain and polarity sets both overlap a later ward's.</summary>
    public static bool Overlaps(JsonElement? earlier, JsonElement? later) =>
        earlier.Read<WardSpec>() is { } e && later.Read<WardSpec>() is { } l && e.Overlaps(l);
}
