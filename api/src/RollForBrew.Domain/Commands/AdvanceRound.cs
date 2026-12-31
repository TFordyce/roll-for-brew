using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

public sealed record RevealedRollDto(string PlayerId, int Value, int? DiscardedValue, bool EnteredByAdmin);

public sealed record LayerRollsDto(int Layer, IReadOnlyList<RevealedRollDto> Rolls);

/// <summary>Typed wire contract for <c>POST /rounds/{roundId}/advance</c> and <c>POST /rounds/{roundId}/finalize</c>.</summary>
public sealed record AdvanceOutcome(
    string Outcome,
    int? Layer = null,
    string? Reason = null,
    string? BrewerId = null,
    int? CupsMade = null,
    IReadOnlyList<RevealedRollDto>? Rolls = null,
    bool? ReplayPending = null,
    IReadOnlyList<string>? TiedPlayerIds = null,
    bool? Rolloff = null,
    bool? WindowClosed = null,
    AdvanceOutcome? Finalization = null,
    LayerRollsDto? LayerRolls = null,
    long? Version = null);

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

    public Decision<AdvanceOutcome> Decide(RoundSnapshot? s, Guid roundId, Entry entry) =>
        Decide(s, roundId, entry, dice, newId);

    public static Decision<AdvanceOutcome> Decide(
        RoundSnapshot? s, Guid roundId, Entry entry, IDieRoller dice, Func<Guid>? newId = null)
    {
        if (s?.Rounds.FirstOrDefault(r => r.Id == roundId) is not { } round)
            return Nothing(Noop("round_not_found"));
        if (round.Status != "closed") return Nothing(Noop("round_not_closed"));
        return entry == Entry.Finalize ? AsDecision(Finalize(s, round, dice)) : Advance(s, round, dice, newId ?? Guid.NewGuid);
    }

    private static Decision<AdvanceOutcome> Advance(RoundSnapshot s, RoundRow round, IDieRoller dice, Func<Guid> newId)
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

        // A pick is all that was left to do: this Layer's rolls were revealed when it was asked for.
        if (RoundQueries.HasStoppedForRevoltPick(s, round.Id)) return AsDecision(Finalize(s, round, dice));

        // The first call to find this Layer complete reveals its raw rolls, before any transform.
        var layerRolls = new LayerRollsDto(layer, RollsOf(s, round.Id, layer));

        if (layer > 0)
        {
            var finalized = Finalize(s, round, dice);
            return new Decision<AdvanceOutcome>(
                finalized.Writes,
                [LayerRollsRevealed(round.Id, layerRolls), .. finalized.Events],
                finalized.Payload with { LayerRolls = layerRolls });
        }

        var writes = new List<Write>(Compelled.ForfeitUntargetableReactions(s, round.Id, newId));
        var afterForfeit = SnapshotPatcher.Apply(s, writes);

        var windowId = newId();
        var openWrites = new List<Write> { new OpenReactionWindow(windowId, round.Id, 0) };
        var attachIds = afterForfeit.SpellCasts
            .Where(c => c.RoundId == round.Id
                && (c.EffectKind == EffectKind.ForcedReroll.ToWire() || c.EffectKind == EffectKind.RollPairTransform.ToWire())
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

        return new Decision<AdvanceOutcome>(
            writes,
            [LayerRollsRevealed(round.Id, layerRolls), .. final?.Events ?? []],
            new AdvanceOutcome(
                Outcome: "windowOpened",
                Layer: 0,
                WindowClosed: closed,
                Finalization: final?.Payload,
                LayerRolls: layerRolls));
    }

    private sealed record Finalized(IReadOnlyList<Write> Writes, IReadOnlyList<RoomEvent> Events, AdvanceOutcome Payload);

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

        // A Swap or Tea-Maker Roll-off only settles a card's pick, so the round then resolves as its Layer 0.
        var resolving = CardRolloffs.IsAt(s, round.Id, layer) ? 0 : layer;

        var settled = resolving == 0 && !debt ? CastLog.Settle(s, round.Id) : [];
        s = SnapshotPatcher.Apply(s, settled);

        // A debt round has no rolls to transform. A Tea-Maker Roll-off and a Revolt Pick come after they were transformed.
        var transformed = TeaMakerRolloffs.At(s, round.Id, layer) is not null || RoundQueries.HasStoppedForRevoltPick(s, round.Id);
        List<Write> moved = [];
        if (!debt && !transformed)
        {
            var seen = resolving == 0 ? CastLog.ForTheDice(s, round.Id) : s;
            if (resolving == 0 && layer == 0) moved.AddRange(CastLog.RollAgain(s, seen, round.Id, dice));
            var shim = RollShim.Apply(SnapshotPatcher.Apply(seen, moved), round, resolving, dice);
            moved.AddRange(shim.Writes);
            if (shim.RolloffPlayerIds is { } rollingOff)
                return Tie([.. settled, .. moved], round.Id, layer + 1, rollingOff, rolloff: true);
        }

        var shimmed = SnapshotPatcher.Apply(s, moved);
        var resolution = Evaluator.Evaluate(
            resolving == layer ? shimmed : shimmed with
            {
                Rounds = [.. shimmed.Rounds.Select(r => r.Id == round.Id ? r with { CurrentLayer = resolving } : r)],
            },
            round.Id, dice);
        if (resolution.Outcome == "brewer" && !shimmed.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == resolution.BrewerId))
            throw Refusals.ResolveRoundNotParticipant.Exception("resolve_round: brewer is not a participant in this round");

        List<Write> writes = [.. settled, .. moved];
        writes.AddRange(Committer.Commit(resolution));

        if (resolution.PendingPick is not null)
            return new Finalized(writes, [new RoomEvent("room-changed", [])], Noop("revolt_pick_pending"));

        if (resolution.Outcome == "brewer")
        {
            var replayPending = resolution.Derived.PendingReplayCaster is not null;
            var rolls = RollsOf(shimmed, round.Id, resolving);
            var payload = new AdvanceOutcome(
                Outcome: "brewer",
                Layer: resolving,
                BrewerId: resolution.BrewerId,
                CupsMade: resolution.CupsMade,
                Rolls: rolls,
                ReplayPending: replayPending);
            var revealed = new RoomEvent("round-revealed", new JsonObject
            {
                ["roundId"] = round.Id.ToString(),
                ["layer"] = resolving,
                ["brewerId"] = resolution.BrewerId,
                ["cupsMade"] = resolution.CupsMade,
                ["rolls"] = BroadcastRolls(rolls),
            });
            return new Finalized(writes, replayPending ? [revealed, new RoomEvent("room-changed", [])] : [revealed], payload);
        }

        return Tie(writes, round.Id, layer + 1, resolution.TiedPlayerIds!, rolloff: resolution.Outcome == "rolloff");
    }

    private static Finalized Tie(IReadOnlyList<Write> writes, Guid roundId, int nextLayer, IReadOnlyList<string> tied, bool rolloff) =>
        new(writes,
            [new RoomEvent("layer-tied", new JsonObject
            {
                ["roundId"] = roundId.ToString(),
                ["layer"] = nextLayer,
                ["tiedPlayerIds"] = new JsonArray([.. tied.Select(p => (JsonNode?)p)]),
            })],
            new AdvanceOutcome(
                Outcome: "tie",
                Layer: nextLayer,
                TiedPlayerIds: tied,
                Rolloff: rolloff));

    private static bool IsDebtRound(RoundSnapshot s, RoundRow round) =>
        round.CurrentLayer == 0 && RoundQueries.BrewDebtDue(s, round.Id) is not null;

    private static Decision<AdvanceOutcome> Nothing(AdvanceOutcome payload) => new([], [], payload);

    private static Decision<AdvanceOutcome> AsDecision(Finalized f) => new(f.Writes, f.Events, f.Payload);

    private static AdvanceOutcome Noop(string reason) => new("noop", Reason: reason);

    private static RoomEvent LayerRollsRevealed(Guid roundId, LayerRollsDto layerRolls) => new("layer-rolls-revealed", new JsonObject
    {
        ["roundId"] = roundId.ToString(),
        ["layer"] = layerRolls.Layer,
        ["rolls"] = BroadcastRolls(layerRolls.Rolls),
    });

    private static IReadOnlyList<RevealedRollDto> RollsOf(RoundSnapshot s, Guid roundId, int layer) =>
        [.. s.Rolls.Where(r => r.RoundId == roundId && r.Layer == layer)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal)
            .Select(r => new RevealedRollDto(r.PlayerId, r.Value, r.DiscardedValue, r.EnteredByAdmin))];

    private static JsonArray BroadcastRolls(IReadOnlyList<RevealedRollDto> rolls) =>
        [.. rolls.Select(r => (JsonNode?)new JsonObject
        {
            ["playerId"] = r.PlayerId,
            ["value"] = r.Value,
            ["discardedValue"] = r.DiscardedValue,
            ["enteredByAdmin"] = r.EnteredByAdmin,
        })];
}
