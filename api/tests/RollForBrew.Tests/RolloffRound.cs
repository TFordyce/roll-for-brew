using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>A round played in memory through <see cref="AdvanceRound"/>, each decision's writes carried into the next snapshot.</summary>
internal static class RolloffRound
{
    public static readonly Guid Room = Guid.NewGuid();
    public static readonly Guid Round = Guid.NewGuid();
    public static readonly Guid Window = Guid.NewGuid();
    public static readonly DateTimeOffset Now = new(2026, 12, 31, 10, 37, 0, TimeSpan.Zero);

    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>A closed round whose Reaction Window has closed, with p-a, p-b, ... on the given rolls.</summary>
    public static RoundSnapshot Closed(
        int[] rolls, int[]? modifiers, IReadOnlyList<SpellCastRow> casts, IReadOnlyList<DeckInstanceRow> instances, IReadOnlyList<SpellCardRow> cards)
    {
        var players = rolls.Select((_, i) => $"p-{(char)('a' + i)}").ToList();
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [new RoundRow(Round, Room, "p-a", "closed", Now, null, Now, null, null, 0, 0, 0, [], null, null, null)],
            [.. players.Select(p => new RoundParticipantRow(Round, p, Now, null))], [],
            [.. players.Select((p, i) => new RollRow(Round, p, 0, rolls[i], "in_app", modifiers?[i] ?? 0, Now, null, false, 0))],
            [.. casts], [], [.. instances], [.. cards], [],
            [.. players.Select((p, i) => new RoomPlayerRow(Room, p, modifiers?[i] ?? 0))], [],
            [new ReactionWindowRow(Window, Round, 0, "closed", 1, Now, Now, Now)]);
    }

    public static (RoundSnapshot After, Decision<AdvanceOutcome> Decision) Advance(RoundSnapshot s, IDieRoller? dice = null)
    {
        var d = AdvanceRound.Decide(s, Round, AdvanceRound.Entry.Advance, dice ?? new NoDiceRoller());
        return (SnapshotPatcher.Apply(s, d.Writes), d);
    }

    /// <summary>The players of the current Layer roll these numbers, and the round advances.</summary>
    public static (RoundSnapshot After, Decision<AdvanceOutcome> Decision) Roll(RoundSnapshot s, params (string Player, int Value)[] rolls)
    {
        foreach (var (player, value) in rolls)
            s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, player, value).Writes);
        return Advance(s);
    }

    public static int LayerZero(RoundSnapshot s, string player) =>
        s.Rolls.Single(r => r.Layer == 0 && r.PlayerId == player).Value;

    public static void AssertRollsOff(Decision<AdvanceOutcome> d, int layer, params string[] players)
    {
        Assert.Equal("tie", d.Result.Outcome);
        Assert.Equal(true, d.Result.Rolloff);
        Assert.Equal(layer, d.Result.Layer);
        Assert.Equal(players, d.Result.TiedPlayerIds);
        Assert.DoesNotContain(d.Writes, w => w is SetRollValue or SetRoundTraceAndSummary);
    }
}
