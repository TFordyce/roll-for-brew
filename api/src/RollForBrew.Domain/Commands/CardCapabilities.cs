namespace RollForBrew.Domain.Commands;

/// <summary>
/// Single source of truth for special-cased spell card names and capability metadata shared across
/// <see cref="SpellCasting"/>, <see cref="ReactionCasting"/>, <see cref="Compelled"/>, and
/// <see cref="Queries.RoundQueries"/>.
/// </summary>
public static class CardCapabilities
{
    // Action cards with dedicated casting/targeting behaviour
    public const string StirThePot = "Stir the Pot";
    public const string SteamingMugBond = "Steaming Mug Bond";
    public const string TeaForTwo = "Tea for Two";
    public const string BesTea = "Bes-Tea";
    public const string TeaLeaf = "Tea Leaf";
    public const string Spillage = "Spillage";
    public const string ChaingeOfHeart = "Chai-nge of Heart";
    public const string BitterLeech = "Bitter Leech";
    public const string TeaHeist = "Tea Heist";
    public const string WildBrewSurge = "Wild Brew Surge";
    public const string KettleCrash = "Kettle Crash";
    public const string GenieInTheTeapot = "Genie in the Teapot";

    // Reaction cards with dedicated casting/invocation behaviour
    public const string BrewtalSwap = "Brew-tal Swap";
    public const string SaucerersApprentice = "Saucerer's Apprentice";
    public const string BrewMerang = "Brew-merang";
    public const string TeaTallySpent = "Tea-tally Spent";

    /// <summary>Cards that invoke another card/cast; an invocation card cannot invoke another invocation card.</summary>
    public static IReadOnlySet<string> InvocationCards { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        SaucerersApprentice,
        BrewMerang,
        GenieInTheTeapot,
    };

    /// <summary>Action cards resolved through a by-name or WILD branch that Genie in the Teapot cannot invoke.</summary>
    public static IReadOnlySet<string> GenieNotInvokable { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        BesTea,
        TeaLeaf,
        Spillage,
        ChaingeOfHeart,
        BitterLeech,
        TeaHeist,
        WildBrewSurge,
        KettleCrash,
    };

    public static bool IsInvocationCard(string? cardName) =>
        cardName is not null && InvocationCards.Contains(cardName);

    public static bool IsGenieNotInvokable(string? cardName) =>
        cardName is not null && GenieNotInvokable.Contains(cardName);

    public static bool IsGenie(string? cardName) =>
        string.Equals(cardName, GenieInTheTeapot, StringComparison.Ordinal);

    public static bool IsReactionInvocation(string? cardName) =>
        cardName is SaucerersApprentice or BrewMerang;

    public static bool IsBrewMerang(string? cardName) =>
        string.Equals(cardName, BrewMerang, StringComparison.Ordinal);

    public static bool IsStirThePot(string? cardName) =>
        string.Equals(cardName, StirThePot, StringComparison.Ordinal);

    public static bool IsTeaHeist(string? cardName) =>
        string.Equals(cardName, TeaHeist, StringComparison.Ordinal);

    public static bool IsModifierSnapshotCard(string? cardName) =>
        cardName is BesTea or TeaLeaf or Spillage;

    /// <summary>Cards that act between two players, so they do nothing once turned on their own caster.</summary>
    public static bool NeedsSomeoneElse(string? cardName) => cardName is
        BesTea or TeaLeaf or Spillage or ChaingeOfHeart or BitterLeech or TeaHeist
        or BrewtalSwap or SteamingMugBond or TeaForTwo or StirThePot;

    /// <summary>Cards whose compelled-cast legality requires at least two other active participants in the round.</summary>
    public static bool RequiresTwoOtherParticipants(string? cardName) =>
        IsStirThePot(cardName);

    /// <summary>Cards whose compelled-cast legality requires another participant currently holding a card.</summary>
    public static bool RequiresTargetHoldingCard(string? cardName) =>
        IsTeaHeist(cardName);

    /// <summary>The <c>roll_pair_transform</c> <c>op</c> for pair-transform cards, or null for other cards.</summary>
    public static string? PairTransformOp(string? cardName) => cardName switch
    {
        StirThePot or BrewtalSwap => "swap",
        SteamingMugBond => "min",
        TeaForTwo => "max",
        _ => null,
    };
}
