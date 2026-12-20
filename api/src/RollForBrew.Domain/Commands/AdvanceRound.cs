using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// C# deciding layer advancement and round resolution (ADR 0010): what advance_layer and
/// finalize_layer decide, with the same outcome payload, the writes as data and the
/// broadcasts as events. Pure single-pass: opening Layer 0's Reaction Window mints its id,
/// explicitly attaches eligible pre-roll casts, patches the snapshot via <see cref="SnapshotPatcher"/>,
/// and if nobody has a Reaction Source closes and finalizes in the same pass with zero reloads.
/// </summary>
public sealed class AdvanceRound(IDieRoller dice, Func<Guid>? newId = null)
{
    public enum Entry { Advance, Finalize }

    public Decision<JsonObject> Decide(RoundSnapshot? s, Guid roundId, Entry entry) =>
        Decide(s, roundId, entry, dice, newId);

    public static Decision<JsonObject> Decide(
        RoundSnapshot? s, Guid roundId, Entry entry, IDieRoller dice, Func<Guid>? newId = null)
    {
        if (s?.Rounds.FirstOrDefault(r => r.Id == roundId) is not { } round)
            return Nothing(Noop("round_not_found"));
        if (round.Status != "closed") return Nothing(Noop("round_not_closed"));
        return entry == Entry.Finalize ? AsDecision(Finalize(s, round, dice)) : Advance(s, round, dice, newId ?? Guid.NewGuid);
    }

    private static Decision<JsonObject> Advance(RoundSnapshot s, RoundRow round, IDieRoller dice, Func<Guid> newId)
    {
        var layer = round.CurrentLayer;
        var readiness = LayerReadiness.Of(s, round.Id, layer);
        if (!readiness.IsComplete) return Nothing(Noop(readiness.HoldReason));
        if (IsDebtRound(s, round)) return AsDecision(Finalize(s, round, dice));

        var window0 = s.Windows.Where(w => w.RoundId == round.Id && w.Layer == 0).ToList();
        if (layer == 0 && window0.Count > 0)
        {
            if (window0.Any(w => w.Status == "open")) return Nothing(Noop("window_open"));
            return AsDecision(Finalize(s, round, dice));
        }

        // The first call to find this Layer complete reveals its raw rolls, before any transform.
        var layerRolls = new JsonObject { ["layer"] = layer, ["rolls"] = RollsJson(s, round.Id, layer) };

        if (layer > 0)
        {
            var finalized = Finalize(s, round, dice);
            finalized.Payload["layer_rolls"] = layerRolls;
            return new Decision<JsonObject>(finalized.Writes, [LayerRollsRevealed(round.Id, layerRolls), .. finalized.Events], finalized.Payload);
        }

        var writes = new List<Write>(Compelled.ForfeitUntargetableReactions(s, round.Id, newId));
        var afterForfeit = SnapshotPatcher.Apply(s, writes);

        var windowId = newId();
        var openWrites = new List<Write> { new OpenReactionWindow(windowId, round.Id, 0) };
        var attachIds = afterForfeit.SpellCasts
            .Where(c => c.RoundId == round.Id
                && c.EffectKind is "forced_reroll" or "roll_pair_transform"
                && c.ReactionWindowId is null && !c.TargetPending && !c.Negated)
            .Select(c => c.Id)
            .ToList();
        if (attachIds.Count > 0)
            openWrites.Add(new AttachCastsToWindow(windowId, attachIds));

        writes.AddRange(openWrites);
        var afterOpen = SnapshotPatcher.Apply(afterForfeit, openWrites);
        var closed = ReactionWindows.EligibleCount(afterOpen, round.Id) == 0;
        Finalized? final = null;
        if (closed)
        {
            var closeWrite = new CloseReactionWindow(windowId);
            writes.Add(closeWrite);
            var afterClose = SnapshotPatcher.Apply(afterOpen, closeWrite);
            final = Finalize(afterClose, afterClose.Rounds.First(r => r.Id == round.Id), dice);
            writes.AddRange(final.Writes);
        }

        return new Decision<JsonObject>(
            writes,
            [LayerRollsRevealed(round.Id, layerRolls), .. final?.Events ?? []],
            new JsonObject
            {
                ["outcome"] = "windowOpened",
                ["layer"] = 0,
                ["window_closed"] = closed,
                ["finalization"] = final?.Payload,
                ["layer_rolls"] = layerRolls,
            });
    }

    private sealed record Finalized(IReadOnlyList<Write> Writes, IReadOnlyList<RoomEvent> Events, JsonObject Payload);

    private static Finalized Finalize(RoundSnapshot s, RoundRow round, IDieRoller dice)
    {
        var layer = round.CurrentLayer;
        var debt = IsDebtRound(s, round);
        if (layer == 0 && !debt)
        {
            var windows = s.Windows.Where(w => w.RoundId == round.Id && w.Layer == 0).ToList();
            if (windows.Count == 0) return new Finalized([], [], Noop("no_window"));
            if (windows.Any(w => w.Status == "open")) return new Finalized([], [], Noop("window_open"));
        }

        var readiness = LayerReadiness.Of(s, round.Id, layer);
        if (!readiness.IsComplete) return new Finalized([], [], Noop(readiness.HoldReason));

        // A debt round has no rolls to transform.
        var (shimmed, shimWrites) = debt ? (s, (IReadOnlyList<Write>)[]) : RollShim.Apply(s, round, layer, dice);
        var resolution = Evaluator.Evaluate(shimmed, round.Id, dice);
        if (resolution.Outcome == "brewer" && !shimmed.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == resolution.BrewerId))
            throw new ResolveException("resolve_round_not_participant", "resolve_round: brewer is not a participant in this round");

        var writes = new List<Write>(shimWrites);
        writes.AddRange(Committer.Commit(resolution));
        writes.AddRange(Committer.EndOlderEarlTitles(shimmed, round, resolution));

        if (resolution.Outcome == "brewer")
        {
            var replayPending = resolution.Derived.PendingReplayCaster is not null;
            var rolls = RollsJson(shimmed, round.Id, layer);
            var payload = new JsonObject
            {
                ["outcome"] = "brewer",
                ["layer"] = layer,
                ["brewer_id"] = resolution.BrewerId,
                ["cups_made"] = resolution.CupsMade,
                ["rolls"] = rolls,
                ["replay_pending"] = replayPending,
            };
            var revealed = new RoomEvent("round-revealed", new JsonObject
            {
                ["roundId"] = round.Id.ToString(),
                ["layer"] = layer,
                ["brewerId"] = resolution.BrewerId,
                ["cupsMade"] = resolution.CupsMade,
                ["rolls"] = BroadcastRolls(rolls),
            });
            return new Finalized(writes, replayPending ? [revealed, new RoomEvent("room-changed", [])] : [revealed], payload);
        }

        var tied = new JsonArray([.. resolution.TiedPlayerIds!.Select(p => (JsonNode?)p)]);
        return new Finalized(writes,
            [new RoomEvent("layer-tied", new JsonObject
            {
                ["roundId"] = round.Id.ToString(),
                ["layer"] = layer + 1,
                ["tiedPlayerIds"] = tied.DeepClone(),
            })],
            new JsonObject
            {
                ["outcome"] = "tie",
                ["layer"] = layer + 1,
                ["tied_player_ids"] = tied,
                ["rolloff"] = resolution.Outcome == "rolloff",
            });
    }

    private static bool IsDebtRound(RoundSnapshot s, RoundRow round) =>
        round.CurrentLayer == 0 && RoundQueries.BrewDebtDue(s, round.Id) is not null;

    private static Decision<JsonObject> Nothing(JsonObject payload) => new([], [], payload);

    private static Decision<JsonObject> AsDecision(Finalized f) => new(f.Writes, f.Events, f.Payload);

    private static JsonObject Noop(string reason) => new() { ["outcome"] = "noop", ["reason"] = reason };

    private static RoomEvent LayerRollsRevealed(Guid roundId, JsonObject layerRolls) => new("layer-rolls-revealed", new JsonObject
    {
        ["roundId"] = roundId.ToString(),
        ["layer"] = layerRolls["layer"]!.DeepClone(),
        ["rolls"] = BroadcastRolls(layerRolls["rolls"]!.AsArray()),
    });

    private static JsonArray RollsJson(RoundSnapshot s, Guid roundId, int layer) =>
        [.. s.Rolls.Where(r => r.RoundId == roundId && r.Layer == layer)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal)
            .Select(r => (JsonNode?)new JsonObject
            {
                ["player_id"] = r.PlayerId,
                ["value"] = r.Value,
                ["discarded_value"] = r.DiscardedValue,
                ["entered_by_admin"] = r.EnteredByAdmin,
            })];

    private static JsonArray BroadcastRolls(JsonArray rolls) =>
        [.. rolls.Select(r => (JsonNode?)new JsonObject
        {
            ["playerId"] = r!["player_id"]!.DeepClone(),
            ["value"] = r["value"]!.DeepClone(),
            ["discardedValue"] = r["discarded_value"]?.DeepClone(),
            ["enteredByAdmin"] = r["entered_by_admin"]!.DeepClone(),
        })];
}
