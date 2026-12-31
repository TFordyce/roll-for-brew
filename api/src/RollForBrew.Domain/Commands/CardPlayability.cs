using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>Whether a card has anybody to act on right now. One that hasn't can't be played (#715).</summary>
public static class CardPlayability
{
    /// <summary>Why nobody can play <paramref name="card"/> right now, or null if they can.</summary>
    public static Refusal? BlockedBy(RoundSnapshot s, Guid roundId, SpellCardRow card)
    {
        var names = s.SpellCardEffects.Where(e => e.CardId == card.Id && e.EffectKind == EffectKind.TeaMakerOverride.ToWire())
            .Select(e => ((JsonElement?)e.EffectParams).Text("mode"));
        if (!names.Contains("prev_round_highest")) return null;
        return RoundQueries.LastDripTarget(s, roundId).Reason switch
        {
            null => null,
            "no_previous_round" => Refusals.NoPreviousRound,
            _ => Refusals.LastTeaMakerAbsent,
        };
    }
}
