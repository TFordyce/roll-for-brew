namespace RollForBrew.Domain.Resolver;

// Draw Redirects & Card Landing. One statement each in WritePersister.
/// <summary>Records an earned Pending Spell Draw slot (idempotent on <c>(round_id, player_id)</c>).</summary>
public sealed record InsertPendingSpellDraw(Guid RoundId, string PlayerId, string Trigger) : Write;
/// <summary>Clears a claimed or empty-deck Pending Spell Draw slot.</summary>
public sealed record DeletePendingSpellDraw(Guid RoundId, string PlayerId) : Write;
/// <summary>Moves a deck instance into a player's slot (<c>held</c> or <c>pending_swap</c>) or back to the deck.</summary>
public sealed record LandCardInstance(Guid InstanceId, string Location, string? HeldByPlayer) : Write;
/// <summary>Creates a fresh test-copy deck instance for a Test Player (#644).</summary>
public sealed record InsertTestCardInstance(Guid InstanceId, Guid CardId, string Location, string HeldByPlayer) : Write;
/// <summary>Logs a landed draw or admin allocation in <c>spell_draws</c> with a Domain-minted id.</summary>
public sealed record RecordSpellDraw(Guid DrawId, string PlayerId, Guid CardInstanceId, string Trigger) : Write;
/// <summary>Marks a Draw Redirect cast (<c>next_crit</c> or <c>next_draw</c>) as spent with its outcome (<c>redirected</c> or <c>fizzled</c>).</summary>
public sealed record ConsumeDrawRedirectMark(
    Guid SourceCastId,
    string Outcome,
    Guid? ConsumedByDraw = null,
    Guid? ConsumedByRound = null,
    int? ConsumedAtLayer = null,
    int? ConsumedInGeneration = null) : Write;
