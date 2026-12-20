using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Recap;

public sealed record ReactionSkip(string PlayerId, string Reason);

/// <summary>The round's stored Trace and Summary. Not in the snapshot, which spans history.</summary>
public sealed record StoredResolution(JsonElement? Trace, JsonElement? Summary);

public sealed record RecapSummaryEntry(
    string PlayerId,
    decimal Roll,
    decimal Snapshot,
    decimal Composed,
    decimal Total,
    string? Nat,
    bool DiceReduced);

public sealed record RecapCast(
    Guid CastId,
    long Seq,
    string CardName,
    string CasterPlayerId,
    string? TargetPlayerId,
    bool TargetPending,
    string? EffectKind,
    string Phase,
    bool Negated,
    Guid? RedirectedToCastId,
    string? CompelledByCastId,
    bool OnStack);

public sealed record RecapLayerRoll(
    string PlayerId,
    int Layer,
    int Value,
    int ModifierSnapshot,
    int? DiscardedValue,
    bool EnteredByAdmin);

public sealed record RecapLayerParticipant(int Layer, string PlayerId);

/// <summary>Typed wire contract for <c>GET /rounds/{roundId}/recap</c>.</summary>
public sealed record RoundRecapResponse(
    bool Resolved,
    string? LayerZeroOutcome,
    JsonElement Trace,
    IReadOnlyList<RecapSummaryEntry>? Players,
    bool Provisional,
    IReadOnlyList<RecapCast> Casts,
    JsonElement ScrappedGenerations,
    IReadOnlyList<RecapLayerRoll> Layers,
    IReadOnlyList<RecapLayerParticipant> LayerParticipants,
    IReadOnlyList<ReactionSkip> ReactionSkips);

/// <summary>
/// The Round Recap (the Ledger): typed response for <c>GET /rounds/{roundId}/recap</c>.
/// A live round whose Layer 0 is ready gets its Trace and Summary from the
/// resolver with no persister; anything else reads what is stored. Nothing here writes.
/// </summary>
public static class RoundRecapPreview
{
    private static readonly JsonElement EmptyArray = JsonDocument.Parse("[]").RootElement.Clone();

    /// <summary>The holds a Provisional Recap shows through (#466). A Revolt Pick is ignored
    /// because the resolver reports it itself, as pick_pending. A compelled Action cast is
    /// ignored because it stops all rolling, so the roll count holds the Recap back first.
    /// The exception is a Layer with nobody left to roll, which shows the Recap early.</summary>
    public static readonly IReadOnlySet<LayerHoldKind> IgnoredHolds =
        new HashSet<LayerHoldKind> { LayerHoldKind.RevoltPick, LayerHoldKind.CompelledCast };

    public static bool IsProvisional(RoundSnapshot s, RoundRow round, StoredResolution stored)
    {
        if (round.Status != "closed" || round.CurrentLayer != 0 || stored.Summary is not null) return false;
        var layer = LayerReadiness.Of(s, round.Id, 0);
        return layer.RolledIds.Count >= layer.ExpectedRollerIds.Count && layer.Holds.All(h => IgnoredHolds.Contains(h.Kind));
    }

    /// <summary>Any member of the round's room may read it: a spectator follows the round too.</summary>
    public static bool MayRead(RoundSnapshot s, RoundRow round, string playerId) =>
        s.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == playerId)
        || s.RoomPlayers.Any(p => p.RoomId == round.RoomId && p.PlayerId == playerId);

    /// <summary>Who the round's latest Layer-0 window stopped waiting on, and why.</summary>
    public static IReadOnlyList<ReactionSkip> ReactionSkips(RoundSnapshot s, Guid roundId)
    {
        var window = s.Windows
            .Where(w => w.RoundId == roundId && w.Layer == 0)
            .OrderByDescending(w => w.OpenedAt)
            .FirstOrDefault();
        if (window is null) return [];
        return [.. s.Passes
            .Where(p => p.WindowId == window.Id && p.Reason != "pass")
            .OrderBy(p => p.PlayerId, StringComparer.Ordinal)
            .Select(p => new ReactionSkip(p.PlayerId, p.Reason))];
    }

    public static RoundRecapResponse Build(RoundSnapshot s, RoundRow round, StoredResolution stored, IReadOnlyList<ReactionSkip>? skips = null)
    {
        skips ??= ReactionSkips(s, round.Id);
        var trace = StoredElement(stored.Trace) ?? EmptyArray;
        var summary = ParseStoredSummary(stored.Summary);
        var provisional = IsProvisional(s, round, stored);
        if (provisional)
        {
            var preview = Evaluator.Preview(s, round.Id);
            trace = DomainJson.ToElement((System.Text.Json.Nodes.JsonNode?)TraceJson.ToNode(preview.Trace)) ?? EmptyArray;
            summary = preview.Players?.Select(p => new RecapSummaryEntry(
                p.PlayerId, p.Roll, p.Snapshot, p.Composed, p.Total, p.Nat, p.DiceReduced)).ToList();
        }

        return new RoundRecapResponse(
            Resolved: round.Status == "resolved",
            LayerZeroOutcome: round.Status != "resolved" ? null
                : s.Rolls.Any(r => r.RoundId == round.Id && r.Layer > 0) ? "tie" : "brewer",
            Trace: trace,
            Players: summary,
            Provisional: provisional,
            Casts: Casts(s, round),
            ScrappedGenerations: StoredElement(round.ScrappedGenerations) ?? EmptyArray,
            Layers: RevealedRolls(s, round),
            LayerParticipants: [.. s.RoundLayerParticipants.Where(p => p.RoundId == round.Id)
                .Select(p => new RecapLayerParticipant(p.Layer, p.PlayerId))],
            ReactionSkips: skips);
    }

    private static JsonElement? StoredElement(JsonElement? json) =>
        json is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } j ? j.Clone() : null;

    private static IReadOnlyList<RecapSummaryEntry>? ParseStoredSummary(JsonElement? stored)
    {
        if (stored is not { ValueKind: JsonValueKind.Array } arr) return null;
        return arr.Deserialize<List<RecapSummaryEntry>>(DomainJson.Snake);
    }

    private static IReadOnlyList<RecapCast> Casts(RoundSnapshot s, RoundRow round)
    {
        var instances = s.DeckInstances.ToDictionary(d => d.Id);
        var cards = s.SpellCards.ToDictionary(c => c.Id);
        return [.. s.SpellCasts.Where(c => c.RoundId == round.Id && instances.ContainsKey(c.CardInstanceId))
            .OrderBy(c => c.Seq)
            .Select(c => new RecapCast(
                CastId: c.Id,
                Seq: c.Seq,
                CardName: cards[instances[c.CardInstanceId].CardId].Name,
                CasterPlayerId: c.CasterId,
                TargetPlayerId: c.TargetPlayerId,
                TargetPending: c.TargetPending,
                EffectKind: c.EffectKind,
                Phase: c.ReactionWindowId is null ? "preroll" : "reaction",
                Negated: c.Negated,
                RedirectedToCastId: c.RedirectedToCastId,
                CompelledByCastId: c.CastInputs.Text("compelled_by"),
                OnStack: c.ReactionWindowId is not null || round.Status != "open"))];
    }

    /// <summary>Only Layers whose rolls are all in, so a Layer never leaks mid-roll.</summary>
    private static IReadOnlyList<RecapLayerRoll> RevealedRolls(RoundSnapshot s, RoundRow round)
    {
        var rolls = s.Rolls.Where(r => r.RoundId == round.Id).ToList();
        var revealed = rolls.GroupBy(r => r.Layer)
            .Where(g => g.Count() >= LayerReadiness.Of(s, round.Id, g.Key).ExpectedRollerIds.Count)
            .Select(g => g.Key).ToHashSet();
        return [.. rolls.Where(r => revealed.Contains(r.Layer))
            .Select(r => new RecapLayerRoll(
                PlayerId: r.PlayerId,
                Layer: r.Layer,
                Value: r.Value,
                ModifierSnapshot: r.ModifierSnapshot,
                DiscardedValue: r.DiscardedValue,
                EnteredByAdmin: r.EnteredByAdmin))];
    }
}
