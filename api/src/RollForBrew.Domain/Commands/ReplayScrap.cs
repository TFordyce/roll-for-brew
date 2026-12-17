using System.Text.Json;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// _rr_scrap_round, ported at #672: the caster confirmed a Round Replay, so the resolved round backs
/// out to a freshly closed round of the next generation. The writes run in SQL's order: snapshot the
/// generation's Recap payload, mark the Time for Brew cast scrapped, hand back any Tea Heist, un-end
/// what the attempt ended, delete its Cast Log, rolls, Layer participants, windows and Brew Ratings,
/// reset the round, then recompute the modifier cache of everyone the generation could have moved.
/// </summary>
public static class ReplayScrap
{
    private static readonly HashSet<string> TransferKinds = ["persistent_modifier_transfer", "persistent_modifier_spend"];

    public static IReadOnlyList<Write> Scrap(RoundSnapshot s, Guid roundId)
    {
        var round = s.Rounds.FirstOrDefault(r => r.Id == roundId)
            ?? throw new InvalidOperationException("_rr_scrap_round: round not found");
        if (round.Status != "resolved")
            throw new InvalidOperationException($"_rr_scrap_round: round is not resolved (status {round.Status})");

        var casts = s.SpellCasts.Where(c => c.RoundId == roundId).OrderBy(c => c.Seq).ToList();
        var participants = s.RoundParticipants.Where(p => p.RoundId == roundId).Select(p => p.PlayerId).ToHashSet();

        // Everyone whose cache the generation could have moved: the brewer, every participant, and both
        // sides of a persistent-modifier transfer or spend. Captured before the delete pass.
        var affected = new HashSet<string>();
        if (round.BrewerId is { } brewer) affected.Add(brewer);
        affected.UnionWith(participants);
        affected.UnionWith(casts.Where(c => c.EffectKind is { } k && TransferKinds.Contains(k) && c.TargetPlayerId is not null)
            .Select(c => c.TargetPlayerId!));

        // #351: a participant holding a live negative-polarity roll-domain ward keeps their Layer-0 roll.
        var frozen = WardRules.FrozenRollersOnReplay(s, roundId);

        var writes = new List<Write> { new AppendScrappedGeneration(roundId), new MarkReplayScrapped(roundId) };

        // #438: a Heist the attempt carried out goes back to the victim's free slot, or the deck, while the thief holds it.
        var deck = s.DeckInstances.ToList();
        foreach (var heist in casts.Where(c => c.EffectKind == "card_heist" && ((JsonElement?)c.CastInputs).Flag("heist_moved")))
        {
            if (((JsonElement?)heist.CastInputs).GuidOf("stolen_instance_id") is not { } stolen || heist.TargetPlayerId is not { } victim)
                continue;
            var slot = RoundQueries.FreeHandSlot(deck, victim) ?? "in_deck";
            var holder = slot == "in_deck" ? null : victim;
            writes.Add(new ReturnHeistedCard(stolen, heist.CasterId, slot, holder));
            deck = [.. deck.Select(i => i.Id == stolen && i.HeldByPlayer == heist.CasterId && i.Location is "held" or "pending_swap"
                ? i with { Location = slot == "in_deck" && i.IsTestCopy ? "test_spent" : slot, HeldByPlayer = holder } : i)];
        }

        writes.AddRange(
        [
            new UnendEffects(roundId),
            new DeleteScrappedCasts(roundId),
            new DetachReplayCastWindow(roundId),
            new DeleteScrappedRolls(roundId, frozen),
            new DeleteRoundLayerParticipants(roundId),
            new DeleteReactionWindows(roundId),
            new DeleteBrewRatings(roundId),
            new ResetRoundForReplay(roundId, frozen),
        ]);

        // The cache is what the remaining history sums to: this round no longer resolved, and only its
        // Time for Brew cast left in the Cast Log.
        var after = s with
        {
            Rounds = [.. s.Rounds.Select(r => r.Id == roundId ? r with { Status = "closed", BrewerId = null, BrewerModifierGain = 0 } : r)],
            SpellCasts = [.. s.SpellCasts.Where(c => c.RoundId != roundId || c.EffectKind == "round_replay")],
        };
        foreach (var player in affected.Order(StringComparer.Ordinal))
            writes.Add(new SetRoomPlayerModifier(round.RoomId, player, RoundQueries.ModifierCache(after, round.RoomId, player)));
        return writes;
    }
}
