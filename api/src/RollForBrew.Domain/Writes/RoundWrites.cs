namespace RollForBrew.Domain.Resolver;

// Round lifecycle (#550). One statement each in WritePersister.
public sealed record InsertRoundParticipant(Guid RoundId, string PlayerId) : Write;
public sealed record DeleteRoundParticipant(Guid RoundId, string PlayerId) : Write;
public sealed record CloseRound(Guid RoundId) : Write;
public sealed record CancelRound(Guid RoundId) : Write;
public sealed record ExcludeParticipant(Guid RoundId, string PlayerId, int Layer) : Write;
/// <summary>The caster kept the round: stamps <c>scrapped = false</c> on the replay cast so a re-resolve never re-asks.</summary>
public sealed record MarkReplayKept(Guid RoundId) : Write;
public sealed record ClearPendingReplay(Guid RoundId) : Write;

// Roll submission (#551). One statement each in WritePersister.
public sealed record InsertRoll(
    Guid RoundId, string PlayerId, int Layer, int Value, string InputMode, int ModifierSnapshot,
    int? DiscardedValue = null, bool EnteredByAdmin = false) : Write;
public sealed record EnsureRoomPlayer(Guid RoomId, string PlayerId) : Write;

// Round Replay scrap (_rr_scrap_round, #672). One statement each in WritePersister, in the order SQL ran them.
/// <summary>Appends the generation's Recap payload (rolls, Layer participants, Trace, Summary) to <c>scrapped_generations</c>.</summary>
public sealed record AppendScrappedGeneration(Guid RoundId) : Write;
/// <summary>_rr_mark_replay_cast_scrapped: stamps <c>scrapped = true</c> on the round's Time for Brew cast.</summary>
public sealed record MarkReplayScrapped(Guid RoundId) : Write;
/// <summary>A Tea Heist the scrapped attempt carried out goes back to the victim's free slot, or to the deck, while the thief still holds it.</summary>
public sealed record ReturnHeistedCard(Guid InstanceId, string ThiefPlayerId, string Slot, string? VictimPlayerId) : Write;
/// <summary>Every effect the scrapped attempt ended is live again.</summary>
public sealed record UnendEffects(Guid RoundId) : Write;
/// <summary>Every Cast Log row of the round but the Time for Brew cast goes (and their active effects cascade).</summary>
public sealed record DeleteScrappedCasts(Guid RoundId) : Write;
/// <summary>The kept Time for Brew cast stops pointing at the window about to go.</summary>
public sealed record DetachReplayCastWindow(Guid RoundId) : Write;
/// <summary>Every roll goes but the Layer-0 rolls of <paramref name="FrozenRollers"/>.</summary>
public sealed record DeleteScrappedRolls(Guid RoundId, IReadOnlyList<string> FrozenRollers) : Write;
public sealed record DeleteRoundLayerParticipants(Guid RoundId) : Write;
public sealed record DeleteReactionWindows(Guid RoundId) : Write;
public sealed record DeleteBrewRatings(Guid RoundId) : Write;
/// <summary>Back to a freshly closed round of the next generation, awaiting Layer-0 rolls.</summary>
public sealed record ResetRoundForReplay(Guid RoundId, IReadOnlyList<string> FrozenRollers) : Write;
