namespace RollForBrew.Domain.Resolver;

// Casting (#555). One statement each in WritePersister.
/// <summary>A cast or dispel spends the card: its instance goes back to the deck.</summary>
public sealed record ReturnCardToDeck(Guid InstanceId) : Write;
/// <summary>Wild Brew Surge's branch 1 and Kettle Crash: every room player's stored modifier goes to 0.</summary>
public sealed record ResetRoomModifiers(Guid RoomId) : Write;
/// <summary>An active-effect row: the declared-number sentinel, or what <see cref="Commands.ActiveEffectPersistence"/>
/// records for a persistent effect (record_active_effect_if_persistent, ported at #672).</summary>
public sealed record InsertActiveEffect(
    Guid RoomId, string TargetPlayerId, string CasterId, Guid SourceCastId, Guid CardId,
    string EffectKind, string EffectParamsJson, int? RoundsRemaining, bool IsUndispellable = false) : Write;
/// <summary>Merges <paramref name="PatchJson"/> into <c>cast_inputs</c> on every row of one cast.</summary>
public sealed record MergeCastInputs(Guid RoundId, Guid CardInstanceId, string CasterId, string PatchJson) : Write;
/// <summary>A deferred target is named: the cast stops waiting on it.</summary>
public sealed record SetCastTarget(Guid CastId, string TargetPlayerId) : Write;

// Spell dice, Revolt Pick, Courage Token (#556). One statement each in WritePersister.
/// <summary>A Pending Spell Die is rolled or entered: its raw, unsigned total lands in <c>cast_inputs.dice_roll</c>.</summary>
public sealed record SetCastDiceRoll(Guid CastId, int DiceRoll) : Write;
/// <summary>The Tea Party Revolt pick fills every outstanding Revolt cast and stamps who picked.</summary>
public sealed record PickRevoltTarget(IReadOnlyList<Guid> CastIds, string TargetPlayerId, string PickedBy) : Write;

// Reaction Window lifecycle (#558). One statement each in WritePersister.
/// <summary>Pass rows for one poll round, with why: the player's own pass, or an auto-pass (vote, timeout).</summary>
public sealed record InsertReactionPasses(Guid WindowId, int PollRound, IReadOnlyList<string> PlayerIds, string Reason) : Write;
/// <summary>A Skip vote in one poll round.</summary>
public sealed record InsertSkipVote(Guid WindowId, int PollRound, string PlayerId) : Write;
/// <summary>close_reaction_window: the window closes now.</summary>
public sealed record CloseReactionWindow(Guid WindowId) : Write;
/// <summary>Inserts a single open Reaction Window row with a Domain-minted id.</summary>
public sealed record OpenReactionWindow(Guid WindowId, Guid RoundId, int Layer) : Write;
/// <summary>Attaches explicitly named cast rows to a Reaction Window.</summary>
public sealed record AttachCastsToWindow(Guid WindowId, IReadOnlyList<Guid> CastIds) : Write;
/// <summary>A chaining bump: a new poll round, with its clock restarted.</summary>
public sealed record BumpReactionPoll(Guid WindowId) : Write;

// Reaction casts and the card swap (#559). One statement each in WritePersister.
/// <summary>A counter's provisional negation of its target cast; resolve_round Phase 1 recomputes it.</summary>
public sealed record MarkCastNegated(Guid CastId) : Write;
/// <summary>A redirect's provisional pointer on the cast it redirects.</summary>
public sealed record SetCastRedirectedTo(Guid CastId, Guid RedirectCastId) : Write;
/// <summary>Keep-or-swap, keeping the new card: the pending instance becomes the held one.</summary>
public sealed record HoldPendingCard(Guid InstanceId) : Write;

// Stall recovery (#561). One statement in WritePersister.
/// <summary>resolve_stalled_pending_forced_reroll_casts / resolve_stalled_revolt_picks: each held
/// cast is negated and stamped <c>cast_inputs.{Flag} = true</c>; a deferred target also stops
/// pending (<paramref name="ClearTargetPending"/>).</summary>
public sealed record AbandonHeldCasts(IReadOnlyList<Guid> CastIds, string Flag, bool ClearTargetPending) : Write;

// Brewmageddon's compelled casts (#672). One statement each in WritePersister.
/// <summary>_fix_compelled_set's update: every unnegated Brewmageddon cast of the round records who owes which card.</summary>
public sealed record SetCompelledSet(Guid RoundId, string CompelledJson) : Write;
/// <summary>_forfeit_compelled_card: the owed card goes back to the deck while the player still holds it, and a
/// <c>forfeit</c> row with a Domain-minted id answers the compulsion.</summary>
public sealed record ForfeitCompelledCard(
    Guid CastId, Guid RoundId, string PlayerId, Guid InstanceId, string? CastingTime, Guid CompelledBy, string Reason) : Write;
