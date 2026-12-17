using System.Text.RegularExpressions;

namespace RollForBrew.Domain.Dice;

/// <summary>Parsed <c>NdS</c> dice notation (e.g. <c>1d6</c>, <c>2d4</c>), shared across
/// spell casting, reaction casting, placeholder fan-out, Pending Spell Dice, and stall recovery.</summary>
public readonly partial record struct DiceSpec(int Count, int Sides)
{
    [GeneratedRegex(@"^(\d+)d(\d+)$")]
    private static partial Regex Pattern();

    public int Min => Count;

    public int Max => Count * Sides;

    public bool Contains(int value) => value >= Min && value <= Max;

    public int Roll(IDieRoller dice)
    {
        var total = 0;
        for (var i = 0; i < Count; i++) total += dice.Roll(Sides);
        return total;
    }

    public static DiceSpec? TryParse(string? spec)
    {
        if (spec is null) return null;
        var m = Pattern().Match(spec);
        return m.Success ? new DiceSpec(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    public static DiceSpec Parse(string? spec, string? context = null) =>
        TryParse(spec) ?? throw new InvalidOperationException(
            context is null ? $"bad dice spec {spec}" : $"{context}: bad dice spec {spec}");
}
