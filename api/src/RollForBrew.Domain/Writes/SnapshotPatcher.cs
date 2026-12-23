using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>
/// Pure in-memory projection of <see cref="Write"/>s onto a <see cref="RoundSnapshot"/>.
/// Lets multi-step commands (<c>AdvanceRound</c>, <c>RoundLifecycle.Close</c>, <c>StallEnforcement</c>,
/// <c>ActiveEffectPersistence</c>, <c>Compelled</c>, <c>ReactionCasting</c>, <c>SpellDice</c>,
/// <c>RollShim</c>, <c>ReplayScrap</c>, <c>Committer</c>) observe the exact post-write state in a
/// single pass with zero database reloads.
/// </summary>
public static partial class SnapshotPatcher
{
    /// <summary>Starts an incremental patch session over <paramref name="s"/>.</summary>
    public static SnapshotPatchState Begin(RoundSnapshot s) => new(s);

    public static RoundSnapshot Apply(RoundSnapshot s, Write write) => Begin(s).Apply(write).Build();

    public static RoundSnapshot Apply(RoundSnapshot s, IEnumerable<Write> writes) => Begin(s).Apply(writes).Build();

    internal static void Dispatch(SnapshotPatchState state, Write write)
    {
        if (TryApplyRoundWrite(state, write)
            || TryApplyReplayWrite(state, write)
            || TryApplyCastingWrite(state, write)
            || TryApplyReactionWindowWrite(state, write)
            || TryApplyActiveEffectWrite(state, write)
            || TryApplyDeckDrawWrite(state, write))
            return;

        switch (write)
        {
            // public.brew_ratings is not loaded into RoundSnapshot (no domain rule reads brew ratings).
            case DeleteBrewRatings:
            // public.spell_draws is an append-only draw history table not loaded into RoundSnapshot.
            case RecordSpellDraw:
                return;

            default:
                throw new NotSupportedException($"SnapshotPatcher has no handler for {write.GetType().Name}");
        }
    }
}
