namespace RollForBrew.Domain;

/// <summary>Authoritative classification of a single spell effect (<c>effect_kind</c> in Postgres).</summary>
public enum EffectKind
{
    FlatModifier,
    DiceModifier,
    ModifierMultiplier,
    SetModifier,
    Advantage,
    Disadvantage,
    Dispel,
    ForcedReroll,
    ContestedNegate,
    Redirect,
    ResetPersistentModifier,
    RollSwap,
    RollFlip,
    FixedRoll,
    RollPairTransform,
    LowestGainsHighestModifier,
    TeaMakerOverride,
    DeclaredNumberTeaMaker,
    WildDispatch,
    Ward,
    PersistentModifierTransfer,
    PersistentModifierSpend,
    RoundReplay,
    DrawRedirect,
    TargetingSkip,
    PerRoundDiceTick,
    CardHeist,
    CompelCast,
    Forfeit,
    BrewerImmunity,
    NamedTeaMakerRolloff,
    CourageToken,
}

public enum EffectCategory
{
    Modifier,
    RollInput,
    PersistentModifier,
    Counter,
    TeaMaker,
    Protection,
    Utility,
}

public sealed record EffectKindSpec(
    EffectKind Kind,
    string Wire,
    EffectCategory Category,
    bool TableFanOut = false,
    int? RollTransformOrder = null,
    bool IsEagerShim = false,
    bool PersistentTransfer = false,
    bool CanPersistWithoutDuration = false);

/// <summary>Single authoritative metadata table and wire converter for <see cref="EffectKind"/>.</summary>
public static class EffectKinds
{
    private static readonly EffectKindSpec[] AllSpecs =
    [
        new(EffectKind.FlatModifier, "flat_modifier", EffectCategory.Modifier, TableFanOut: true),
        new(EffectKind.DiceModifier, "dice_modifier", EffectCategory.Modifier, TableFanOut: true),
        new(EffectKind.ModifierMultiplier, "modifier_multiplier", EffectCategory.Modifier, TableFanOut: true),
        new(EffectKind.SetModifier, "set_modifier", EffectCategory.Modifier, TableFanOut: true),

        new(EffectKind.FixedRoll, "fixed_roll", EffectCategory.RollInput, RollTransformOrder: 0),
        new(EffectKind.Advantage, "advantage", EffectCategory.RollInput, RollTransformOrder: 1, IsEagerShim: true, CanPersistWithoutDuration: true),
        new(EffectKind.Disadvantage, "disadvantage", EffectCategory.RollInput, RollTransformOrder: 1, IsEagerShim: true, CanPersistWithoutDuration: true),
        new(EffectKind.ForcedReroll, "forced_reroll", EffectCategory.RollInput, TableFanOut: true, RollTransformOrder: 2, IsEagerShim: true),
        new(EffectKind.PerRoundDiceTick, "per_round_dice_tick", EffectCategory.RollInput, RollTransformOrder: 2),
        new(EffectKind.RollFlip, "roll_flip", EffectCategory.RollInput, RollTransformOrder: 3, IsEagerShim: true),
        new(EffectKind.RollSwap, "roll_swap", EffectCategory.RollInput, RollTransformOrder: 4, IsEagerShim: true),
        new(EffectKind.RollPairTransform, "roll_pair_transform", EffectCategory.RollInput, RollTransformOrder: 5, IsEagerShim: true),

        new(EffectKind.PersistentModifierTransfer, "persistent_modifier_transfer", EffectCategory.PersistentModifier, PersistentTransfer: true),
        new(EffectKind.PersistentModifierSpend, "persistent_modifier_spend", EffectCategory.PersistentModifier, PersistentTransfer: true),
        new(EffectKind.ResetPersistentModifier, "reset_persistent_modifier", EffectCategory.PersistentModifier),

        new(EffectKind.ContestedNegate, "contested_negate", EffectCategory.Counter),
        new(EffectKind.Redirect, "redirect", EffectCategory.Counter),

        new(EffectKind.TeaMakerOverride, "tea_maker_override", EffectCategory.TeaMaker),
        new(EffectKind.DeclaredNumberTeaMaker, "declared_number_tea_maker", EffectCategory.TeaMaker),
        new(EffectKind.NamedTeaMakerRolloff, "named_tea_maker_rolloff", EffectCategory.TeaMaker),

        new(EffectKind.Ward, "ward", EffectCategory.Protection),
        new(EffectKind.BrewerImmunity, "brewer_immunity", EffectCategory.Protection, CanPersistWithoutDuration: true),
        new(EffectKind.TargetingSkip, "targeting_skip", EffectCategory.Protection),

        new(EffectKind.Dispel, "dispel", EffectCategory.Utility),
        new(EffectKind.LowestGainsHighestModifier, "lowest_gains_highest_modifier", EffectCategory.Utility),
        new(EffectKind.WildDispatch, "wild_dispatch", EffectCategory.Utility),
        new(EffectKind.RoundReplay, "round_replay", EffectCategory.Utility),
        new(EffectKind.DrawRedirect, "draw_redirect", EffectCategory.Utility, CanPersistWithoutDuration: true),
        new(EffectKind.CardHeist, "card_heist", EffectCategory.Utility),
        new(EffectKind.CompelCast, "compel_cast", EffectCategory.Utility),
        new(EffectKind.Forfeit, "forfeit", EffectCategory.Utility),
        new(EffectKind.CourageToken, "courage_token", EffectCategory.Utility, CanPersistWithoutDuration: true),
    ];

    private static readonly Dictionary<EffectKind, EffectKindSpec> ByKind = AllSpecs.ToDictionary(s => s.Kind);
    private static readonly Dictionary<string, EffectKindSpec> ByWire = AllSpecs.ToDictionary(s => s.Wire, StringComparer.Ordinal);

    public static IReadOnlyList<EffectKindSpec> All => AllSpecs;

    public static EffectKind? TryParse(string? wire) =>
        wire is not null && ByWire.TryGetValue(wire, out var spec) ? spec.Kind : null;

    public static EffectKind Parse(string wire) =>
        ByWire.TryGetValue(wire, out var spec) ? spec.Kind : throw new ArgumentException($"unknown effect_kind: {wire}", nameof(wire));

    public static string ToWire(this EffectKind kind) => ByKind[kind].Wire;

    public static EffectKindSpec Spec(this EffectKind kind) => ByKind[kind];

    public static EffectKindSpec? Spec(string? wire) =>
        wire is not null && ByWire.TryGetValue(wire, out var spec) ? spec : null;

    public static bool IsModifier(string? wire) => Spec(wire)?.Category == EffectCategory.Modifier;
    public static bool IsRollTransform(string? wire) => Spec(wire)?.RollTransformOrder is not null;
    public static bool IsEagerShim(string? wire) => Spec(wire)?.IsEagerShim == true;
    public static bool IsCopyableEager(string? wire) => Spec(wire) is { IsEagerShim: true, RollTransformOrder: <= 4 };
    public static bool IsTableFanOut(string? wire) => Spec(wire)?.TableFanOut == true;
    public static bool IsPersistentTransfer(string? wire) => Spec(wire)?.PersistentTransfer == true;
    public static bool CanPersistWithoutDuration(string? wire) => Spec(wire)?.CanPersistWithoutDuration == true;
    public static bool IsCounter(string? wire) => Spec(wire)?.Category == EffectCategory.Counter;
    public static int RollTransformOrder(this EffectKind kind) =>
        ByKind[kind].RollTransformOrder ?? throw new InvalidOperationException($"{kind} has no roll transform order");
    public static int RollTransformOrder(string wire) =>
        Spec(wire)?.RollTransformOrder ?? throw new InvalidOperationException($"{wire} has no roll transform order");
}
