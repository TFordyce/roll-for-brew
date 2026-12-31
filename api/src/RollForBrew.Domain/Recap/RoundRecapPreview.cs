using System.Text.Json;
using System.Text.Json.Serialization;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Recap;

[JsonConverter(typeof(JsonStringEnumConverter<LayerZeroOutcomeKind>))]
public enum LayerZeroOutcomeKind
{
    [JsonStringEnumMemberName("brewer")] Brewer,
    [JsonStringEnumMemberName("tie")] Tie,
}

[JsonConverter(typeof(JsonStringEnumConverter<NatKind>))]
public enum NatKind
{
    [JsonStringEnumMemberName("nat1")] Nat1,
    [JsonStringEnumMemberName("nat20")] Nat20,
}

[JsonConverter(typeof(JsonStringEnumConverter<CastPhaseKind>))]
public enum CastPhaseKind
{
    [JsonStringEnumMemberName("preroll")] Preroll,
    [JsonStringEnumMemberName("reaction")] Reaction,
}

[JsonConverter(typeof(JsonStringEnumConverter<ReactionSkipReason>))]
public enum ReactionSkipReason
{
    [JsonStringEnumMemberName("vote")] Vote,
    [JsonStringEnumMemberName("timeout")] Timeout,
}

public sealed record ReactionSkip(string PlayerId, ReactionSkipReason Reason);

/// <summary>The round's stored Trace and Summary. Not in the snapshot, which spans history.</summary>
public sealed record StoredResolution(JsonElement? Trace, JsonElement? Summary);

public sealed record RecapSummaryEntry(
    string PlayerId,
    decimal Roll,
    decimal Snapshot,
    decimal Composed,
    decimal Total,
    NatKind? Nat,
    bool DiceReduced);

public sealed record RecapCast(
    Guid CastId,
    long Seq,
    string CardName,
    string CasterPlayerId,
    string? TargetPlayerId,
    bool TargetPending,
    string? EffectKind,
    CastPhaseKind Phase,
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

public sealed record RecapSwapRolloff(int Layer, SwapEnd End);

public sealed record RecapTraceSourceCast(
    Guid? CastId,
    Guid? ActiveEffectId,
    string? CardName,
    string? CasterPlayerId);

public sealed record RecapTraceValue(string Type, JsonElement? Value);

public sealed record RecapTraceStep(
    int Index,
    string DisplayKind,
    RecapTraceSourceCast SourceCast,
    string? TargetPlayer,
    RecapTraceValue Before,
    RecapTraceValue After,
    string Outcome,
    bool Negated,
    bool Backfire,
    IReadOnlyDictionary<string, JsonElement>? Extras);

public sealed record RecapScrappedGeneration(
    int Generation,
    string? BrewerId,
    int? CupsMade,
    int? BrewerModifierGain,
    string? ResolvedAt,
    IReadOnlyList<RecapTraceStep> Trace,
    IReadOnlyList<RecapSummaryEntry>? Summary,
    IReadOnlyList<RecapLayerRoll> Layers,
    IReadOnlyList<RecapLayerParticipant> LayerParticipants,
    IReadOnlyList<RecapSwapRolloff> SwapRolloffs,
    IReadOnlyList<int> TeaMakerRolloffLayers);

/// <summary>Typed wire contract for <c>GET /rounds/{roundId}/recap</c>.</summary>
public sealed record RoundRecapResponse(
    bool Resolved,
    LayerZeroOutcomeKind? LayerZeroOutcome,
    IReadOnlyList<RecapTraceStep> Trace,
    IReadOnlyList<RecapSummaryEntry>? Players,
    bool Provisional,
    IReadOnlyList<RecapCast> Casts,
    IReadOnlyList<RecapScrappedGeneration> ScrappedGenerations,
    IReadOnlyList<RecapLayerRoll> Layers,
    IReadOnlyList<RecapLayerParticipant> LayerParticipants,
    IReadOnlyList<ReactionSkip> ReactionSkips,
    IReadOnlyList<RecapSwapRolloff> SwapRolloffs,
    IReadOnlyList<int> TeaMakerRolloffLayers);

/// <summary>
/// The Round Recap (the Ledger): typed response for <c>GET /rounds/{roundId}/recap</c>.
/// A live round whose Layer 0 is ready gets its Trace and Summary from the
/// resolver with no persister; anything else reads what is stored. Nothing here writes.
/// </summary>
public static class RoundRecapPreview
{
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
            .Select(p => new ReactionSkip(
                p.PlayerId,
                p.Reason == "vote" ? ReactionSkipReason.Vote : ReactionSkipReason.Timeout))];
    }

    public static RoundRecapResponse Build(RoundSnapshot s, RoundRow round, StoredResolution stored, IReadOnlyList<ReactionSkip>? skips = null)
    {
        skips ??= ReactionSkips(s, round.Id);
        var trace = ParseStoredTrace(stored.Trace);
        var summary = ParseStoredSummary(stored.Summary);
        var provisional = IsProvisional(s, round, stored);
        if (provisional)
        {
            var preview = Evaluator.Preview(s, round.Id);
            var previewNode = DomainJson.ToElement((System.Text.Json.Nodes.JsonNode?)TraceJson.ToNode(preview.Trace));
            trace = ParseStoredTrace(previewNode);
            summary = preview.Players?.Select(p => new RecapSummaryEntry(
                p.PlayerId, p.Roll, p.Snapshot, p.Composed, p.Total, ParseNat(p.Nat), p.DiceReduced)).ToList();
        }

        return new RoundRecapResponse(
            Resolved: round.Status == "resolved",
            LayerZeroOutcome: round.Status != "resolved" ? null
                : s.Rolls.Any(r => r.RoundId == round.Id && r.Layer > 0 && !CardRolloffs.IsAt(s, round.Id, r.Layer))
                    ? LayerZeroOutcomeKind.Tie
                    : LayerZeroOutcomeKind.Brewer,
            Trace: trace,
            Players: summary,
            Provisional: provisional,
            Casts: Casts(s, round),
            ScrappedGenerations: ParseScrappedGenerations(round.ScrappedGenerations),
            Layers: RevealedRolls(s, round),
            LayerParticipants: [.. s.RoundLayerParticipants.Where(p => p.RoundId == round.Id)
                .Select(p => new RecapLayerParticipant(p.Layer, p.PlayerId))],
            ReactionSkips: skips,
            SwapRolloffs: [.. SwapRolloffs.Of(s, round.Id).Select(r => new RecapSwapRolloff(r.Layer, r.End))],
            TeaMakerRolloffLayers: [.. TeaMakerRolloffs.Of(s, round.Id).Select(r => r.Layer)]);
    }

    private static NatKind? ParseNat(string? nat) => nat switch
    {
        "nat1" => NatKind.Nat1,
        "nat20" => NatKind.Nat20,
        _ => null,
    };

    private static readonly HashSet<string> CommonTraceKeys = new(StringComparer.Ordinal)
    {
        "index", "display_kind", "source_cast", "target_player",
        "before", "after", "outcome", "negated", "backfire",
    };

    private static IReadOnlyList<RecapTraceStep> ParseStoredTrace(JsonElement? stored)
    {
        if (stored is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<RecapTraceStep>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var sc = el.TryGetProperty("source_cast", out var scEl) && scEl.ValueKind == JsonValueKind.Object ? scEl : default;
            var beforeEl = el.TryGetProperty("before", out var bEl) && bEl.ValueKind == JsonValueKind.Object ? bEl : default;
            var afterEl = el.TryGetProperty("after", out var aEl) && aEl.ValueKind == JsonValueKind.Object ? aEl : default;

            Dictionary<string, JsonElement>? extras = null;
            foreach (var prop in el.EnumerateObject())
            {
                if (CommonTraceKeys.Contains(prop.Name)) continue;
                extras ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                extras[prop.Name] = prop.Value.Clone();
            }

            list.Add(new RecapTraceStep(
                Index: el.TryGetProperty("index", out var idx) && idx.TryGetInt32(out var i) ? i : 0,
                DisplayKind: el.TryGetProperty("display_kind", out var dk) ? dk.GetString() ?? "" : "",
                SourceCast: new RecapTraceSourceCast(
                    CastId: sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("cast_id", out var cid) && cid.ValueKind == JsonValueKind.String && Guid.TryParse(cid.GetString(), out var g1) ? g1 : null,
                    ActiveEffectId: sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("active_effect_id", out var aeid) && aeid.ValueKind == JsonValueKind.String && Guid.TryParse(aeid.GetString(), out var g2) ? g2 : null,
                    CardName: sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("card_name", out var cn) ? cn.GetString() : null,
                    CasterPlayerId: sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("caster_player_id", out var cpid) ? cpid.GetString() : null),
                TargetPlayer: el.TryGetProperty("target_player", out var tp) ? tp.GetString() : null,
                Before: new RecapTraceValue(
                    beforeEl.ValueKind == JsonValueKind.Object && beforeEl.TryGetProperty("type", out var bt) ? bt.GetString() ?? "" : "",
                    beforeEl.ValueKind == JsonValueKind.Object && beforeEl.TryGetProperty("value", out var bv) ? bv.Clone() : null),
                After: new RecapTraceValue(
                    afterEl.ValueKind == JsonValueKind.Object && afterEl.TryGetProperty("type", out var at) ? at.GetString() ?? "" : "",
                    afterEl.ValueKind == JsonValueKind.Object && afterEl.TryGetProperty("value", out var av) ? av.Clone() : null),
                Outcome: el.TryGetProperty("outcome", out var oc) ? oc.GetString() ?? "no-op" : "no-op",
                Negated: el.TryGetProperty("negated", out var neg) && neg.ValueKind == JsonValueKind.True,
                Backfire: el.TryGetProperty("backfire", out var bf) && bf.ValueKind == JsonValueKind.True,
                Extras: extras));
        }
        return list;
    }

    private static IReadOnlyList<RecapScrappedGeneration> ParseScrappedGenerations(JsonElement? stored)
    {
        if (stored is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<RecapScrappedGeneration>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var rolls = new List<RecapLayerRoll>();
            if (el.TryGetProperty("rolls", out var rollsEl) && rollsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rollsEl.EnumerateArray())
                {
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    rolls.Add(new RecapLayerRoll(
                        PlayerId: r.TryGetProperty("player_id", out var pid) ? pid.GetString() ?? "" : "",
                        Layer: r.TryGetProperty("layer", out var lyr) && lyr.TryGetInt32(out var l) ? l : 0,
                        Value: r.TryGetProperty("value", out var val) && val.TryGetInt32(out var v) ? v : 0,
                        ModifierSnapshot: r.TryGetProperty("modifier_snapshot", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt32() : 0,
                        DiscardedValue: r.TryGetProperty("discarded_value", out var dv) && dv.ValueKind == JsonValueKind.Number ? dv.GetInt32() : null,
                        EnteredByAdmin: r.TryGetProperty("entered_by_admin", out var eba) && eba.ValueKind == JsonValueKind.True));
                }
            }

            var participants = new List<RecapLayerParticipant>();
            if (el.TryGetProperty("layer_participants", out var lpEl) && lpEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var lp in lpEl.EnumerateArray())
                {
                    if (lp.ValueKind != JsonValueKind.Object) continue;
                    participants.Add(new RecapLayerParticipant(
                        Layer: lp.TryGetProperty("layer", out var lyr) && lyr.TryGetInt32(out var l) ? l : 0,
                        PlayerId: lp.TryGetProperty("player_id", out var pid) ? pid.GetString() ?? "" : ""));
                }
            }

            var trace = el.TryGetProperty("resolution_trace", out var rt) ? ParseStoredTrace(rt) : [];
            list.Add(new RecapScrappedGeneration(
                Generation: el.TryGetProperty("generation", out var gen) && gen.TryGetInt32(out var g) ? g : 0,
                BrewerId: el.TryGetProperty("brewer_id", out var bid) ? bid.GetString() : null,
                CupsMade: el.TryGetProperty("cups_made", out var cm) && cm.ValueKind == JsonValueKind.Number ? cm.GetInt32() : null,
                BrewerModifierGain: el.TryGetProperty("brewer_modifier_gain", out var bmg) && bmg.ValueKind == JsonValueKind.Number ? bmg.GetInt32() : null,
                ResolvedAt: el.TryGetProperty("resolved_at", out var ra) ? ra.GetString() : null,
                Trace: trace,
                Summary: el.TryGetProperty("players", out var pl) ? ParseStoredSummary(pl) : null,
                Layers: rolls,
                LayerParticipants: participants,
                SwapRolloffs: [.. RolloffsIn<SwapRolloffTrace>(trace, SwapRolloffs.InputsKey)
                    .Select(r => new RecapSwapRolloff(r.Layer, r.End)).Distinct().OrderBy(r => r.Layer)],
                TeaMakerRolloffLayers: [.. RolloffsIn<TeaMakerRolloffTrace>(trace, TeaMakerRolloffs.InputsKey).Select(r => r.Layer)]));
        }
        return list;
    }

    /// <summary>A scrapped attempt's casts are gone, so its roll-offs are read off its Trace.</summary>
    private static IEnumerable<T> RolloffsIn<T>(IReadOnlyList<RecapTraceStep> trace, string key) =>
        trace.SelectMany(t => t.Extras is not null && t.Extras.TryGetValue(key, out var held)
            ? held.Deserialize<List<T>>(DomainJson.Snake) ?? []
            : []);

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
                Phase: c.ReactionWindowId is null ? CastPhaseKind.Preroll : CastPhaseKind.Reaction,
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
