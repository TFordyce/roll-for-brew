using System.Text.Json.Nodes;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Domain.Commands;

/// <summary>A broadcast the command sends if it commits. The store stamps <c>version</c>
/// onto the payload, so a decision never needs to know the room's version.</summary>
public sealed record RoomEvent(string Name, JsonObject Payload);

/// <summary>The whole command contract (ADR 0012). An empty write list means no version bump
/// and no broadcast. Every command is single-pass: multi-step transitions compose in-memory via
/// <see cref="SnapshotPatcher"/> before emitting one flat write list.</summary>
public sealed record Decision<T>(
    IReadOnlyList<Write> Writes,
    IReadOnlyList<RoomEvent> Events,
    T Result);

public static class DecisionExtensions
{
    /// <summary>Composes <see cref="AdvanceRound.Decide"/> in-process after a command's writes,
    /// patching the snapshot in memory so both execute in one transaction.</summary>
    public static Decision<T> AndThenAdvance<T>(
        this Decision<T> first,
        Snapshot.RoundSnapshot? snapshot,
        Guid roundId,
        AdvanceRound.Entry entry,
        Dice.IDieRoller dice,
        Func<Guid>? newId = null)
    {
        if (first.Writes.Count == 0 || snapshot is null) return first;
        var patched = SnapshotPatcher.Apply(snapshot, first.Writes);
        var adv = AdvanceRound.Decide(patched, roundId, entry, dice, newId);
        if (adv.Writes.Count == 0 && adv.Events.Count == 0) return first;
        return new Decision<T>(
            [.. first.Writes, .. adv.Writes],
            [.. first.Events, .. adv.Events],
            first.Result);
    }
}
