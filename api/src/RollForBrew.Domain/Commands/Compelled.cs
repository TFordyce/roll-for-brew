using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Brewmageddon's compelled casts, ported at #672: _fix_compelled_set, _forfeit_compelled_card,
/// _forfeit_untargetable_compelled_reactions and _compelled_card_has_legal_target. SQL forfeited one
/// player at a time, and a forfeit (the card back in the deck, a <c>forfeit</c> row) can change the
/// next player's legal targets, so each forfeit is applied to the snapshot before the next check.
/// </summary>
public static class Compelled
{
    // cast_spell_card's by-name branches Genie in the Teapot cannot name (keep in sync with SpellCasting.NotInvokable,
    // which adds Tea Heist: this list is the SQL check's own).
    private static readonly HashSet<string> GenieExcluded =
        ["Genie in the Teapot", "Bes-Tea", "Tea Leaf", "Spillage", "Chai-nge of Heart", "Bitter Leech", "Wild Brew Surge", "Kettle Crash"];

    /// <summary>Whether the round has a Brewmageddon whose compelled set <see cref="FixSet"/> would fix.</summary>
    public static bool HasCompulsion(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Any(c => c.RoundId == roundId && c.EffectKind == "compel_cast" && !c.Negated);

    /// <summary>_fix_compelled_set, run once the round closes: every unnegated Brewmageddon records each
    /// non-excluded participant's held card, then an owed Action card with no legal target is forfeited.</summary>
    public static IReadOnlyList<Write> FixSet(RoundSnapshot s, Guid roundId)
    {
        if (!HasCompulsion(s, roundId)) return [];

        var cards = s.SpellCards.ToDictionary(c => c.Id);
        var held = s.RoundParticipants
            .Where(p => p.RoundId == roundId && p.ExcludedAt is null)
            .SelectMany(p => s.DeckInstances.Where(i => i.HeldByPlayer == p.PlayerId && i.Location == "held")
                .Where(i => cards.ContainsKey(i.CardId))
                .Select(i => (Player: p.PlayerId, Instance: i.Id, CastingTime: cards[i.CardId].CastingTime)))
            .OrderBy(h => h.Player, StringComparer.Ordinal).ThenBy(h => h.Instance, Jb.UuidOrder)
            .ToList();
        var set = new JsonArray([.. held.Select(h => (JsonNode)new JsonObject
        {
            ["player_id"] = h.Player,
            ["card_instance_id"] = h.Instance.ToString(),
            ["casting_time"] = h.CastingTime,
        })]);
        var patch = new JsonObject { ["compelled"] = set }.ToJsonString();

        var writes = new List<Write> { new SetCompelledSet(roundId, patch) };
        var sim = s with
        {
            SpellCasts = [.. s.SpellCasts.Select(c => c.RoundId == roundId && c.EffectKind == "compel_cast" && !c.Negated
                ? c with { CastInputs = Merge(c.CastInputs, patch) } : c)],
        };
        var inDeck = s.InDeck.ToHashSet();
        foreach (var owed in LayerReadiness.OutstandingCompulsions(sim, roundId).Where(o => o.CastingTime == "A").ToList())
            if (!HasLegalTarget(sim, roundId, owed.Player, owed.Instance, inDeck))
                ApplyForfeit(ref sim, writes, inDeck, roundId, owed.Player, "no_legal_target");
        return writes;
    }

    /// <summary>_forfeit_untargetable_compelled_reactions, as the Layer-0 window opens: an owed Reaction card
    /// with nothing to answer is forfeited.</summary>
    public static IReadOnlyList<Write> ForfeitUntargetableReactions(RoundSnapshot s, Guid roundId)
    {
        var writes = new List<Write>();
        var sim = s;
        var inDeck = new HashSet<Guid>();
        foreach (var owed in LayerReadiness.OutstandingCompulsions(s, roundId).Where(o => o.CastingTime == "R").ToList())
            if (!HasLegalTarget(sim, roundId, owed.Player, owed.Instance, inDeck))
                ApplyForfeit(ref sim, writes, inDeck, roundId, owed.Player, "no_legal_target");
        return writes;
    }

    /// <summary>_forfeit_compelled_card: the player's first outstanding compulsion is forfeited, or nothing
    /// when they owe none.</summary>
    public static IReadOnlyList<Write> Forfeit(RoundSnapshot s, Guid roundId, string player, string reason)
    {
        var writes = new List<Write>();
        var sim = s;
        ApplyForfeit(ref sim, writes, [], roundId, player, reason);
        return writes;
    }

    private static void ApplyForfeit(ref RoundSnapshot s, List<Write> writes, HashSet<Guid> inDeck, Guid roundId, string player, string reason)
    {
        if (LayerReadiness.OutstandingCompulsions(s, roundId).FirstOrDefault(o => o.Player == player) is not { } owed) return;
        var instance = owed.Instance ?? throw new InvalidOperationException($"_forfeit_compelled_card: {player} owes no card instance");
        writes.Add(new ForfeitCompelledCard(roundId, player, instance, owed.CastingTime, owed.CompelledBy, reason));

        // A test copy goes to test_spent, not the deck (_park_test_copy_out_of_deck).
        var deck = s.DeckInstances.Select(i => i.Id == instance && i.HeldByPlayer == player && i.Location == "held"
            ? i with { Location = i.IsTestCopy ? "test_spent" : "in_deck", HeldByPlayer = null } : i).ToList();
        if (deck.FirstOrDefault(i => i.Id == instance) is { Location: "in_deck" } back) inDeck.Add(back.CardId);
        var seq = s.SpellCasts.Select(c => c.Seq).DefaultIfEmpty(0).Max();
        var inputs = new JsonObject
        {
            ["compelled_by"] = owed.CompelledBy.ToString(),
            ["casting_time"] = owed.CastingTime,
            ["reason"] = reason,
        };
        var row = new SpellCastRow(
            Guid.NewGuid(), roundId, player, instance, player, false, "forfeit", SpellCasting.Json(new JsonObject()), null, s.DbNow,
            null, false, seq + 1, null, SpellCasting.Json(inputs), null, null, null, 0, null);
        s = s with { DeckInstances = deck, SpellCasts = [.. s.SpellCasts, row] };
    }

    /// <summary>_compelled_card_has_legal_target: whether <paramref name="player"/>'s owed card could be cast now.</summary>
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

        if (card.Name == "Stir the Pot") return others >= 2;

        if (card.Name == "Tea Heist")
            // Only a player holding a card can be robbed.
            return s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId != player && p.ExcludedAt is null
                && s.DeckInstances.Any(i => i.HeldByPlayer == p.PlayerId && i.Location == "held"));

        if (card.Name == "Genie in the Teapot")
            // Any card Genie could name: mirrors the cast's Genie checks.
            return s.SpellCards.Any(c => inDeckCardIds.Contains(c.Id)
                && c.CastingTime == "A" && c.Tier != "epic" && c.Target != "WILD" && !GenieExcluded.Contains(c.Name)
                && s.SpellCardEffects.Any(e => e.CardId == c.Id && e.TargetRole != "WILD"));

        if (card.Target == "OPPONENT") return others >= 1;
        return card.Target is "SELF" or "PLAYER" or "CHOSEN_PLAYERS" or "TABLE" or "WILD";
    }

    private static JsonElement Merge(JsonElement? inputs, string patchJson)
    {
        var o = inputs is { ValueKind: JsonValueKind.Object } i ? (JsonObject)JsonNode.Parse(i.GetRawText())! : new JsonObject();
        foreach (var (k, v) in JsonNode.Parse(patchJson)!.AsObject()) o[k] = v?.DeepClone();
        return JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();
    }
}
