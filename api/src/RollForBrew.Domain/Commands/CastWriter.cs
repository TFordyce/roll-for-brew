using System.Text.Json;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Shared builder and write emitter for <see cref="SpellCastRow"/> and <see cref="InsertSpellCast"/>,
/// eliminating duplicated 20-argument <see cref="SpellCastRow"/> instantiations across
/// <see cref="SpellCasting"/>, <see cref="ReactionCasting"/>, <see cref="ActiveEffectPersistence"/>,
/// and <see cref="SpellDice"/>.
/// </summary>
public sealed class CastWriter
{
    private readonly List<Write> _writes;
    private readonly Guid _roundId;
    private readonly string _casterId;
    private readonly Guid _cardInstanceId;
    private readonly DateTimeOffset _castAt;
    private readonly Guid? _reactionWindowId;
    private readonly Func<Guid> _newId;

    public CastWriter(
        List<Write> writes,
        Guid roundId,
        string casterId,
        Guid cardInstanceId,
        DateTimeOffset castAt,
        Guid? reactionWindowId = null,
        Func<Guid>? newId = null)
    {
        _writes = writes;
        _roundId = roundId;
        _casterId = casterId;
        _cardInstanceId = cardInstanceId;
        _castAt = castAt;
        _reactionWindowId = reactionWindowId;
        _newId = newId ?? Guid.NewGuid;
    }

    public IReadOnlyList<Write> Writes => _writes;

    /// <summary>Builds a new <see cref="SpellCastRow"/> with canonical defaults for newly inserted casts.</summary>
    public static SpellCastRow BuildRow(
        Guid roundId,
        string casterId,
        Guid cardInstanceId,
        DateTimeOffset castAt,
        string? effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? reactionWindowId = null,
        Guid? sourceCastId = null,
        Guid? id = null) =>
        new(
            id ?? Guid.NewGuid(),
            roundId,
            casterId,
            cardInstanceId,
            targetPlayerId,
            targetPending,
            effectKind,
            effectParams?.Clone(),
            parentCastId,
            castAt,
            reactionWindowId,
            negated,
            0,
            targetRole,
            castInputs?.Clone(),
            null,
            null,
            null,
            0,
            sourceCastId);

    /// <summary>Builds a new <see cref="SpellCastRow"/> using a strongly-typed <see cref="EffectKind"/>.</summary>
    public static SpellCastRow BuildRow(
        Guid roundId,
        string casterId,
        Guid cardInstanceId,
        DateTimeOffset castAt,
        EffectKind effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? reactionWindowId = null,
        Guid? sourceCastId = null,
        Guid? id = null) =>
        BuildRow(
            roundId, casterId, cardInstanceId, castAt, effectKind.ToWire(),
            targetPlayerId, effectParams, castInputs, targetRole, targetPending,
            negated, parentCastId, reactionWindowId, sourceCastId, id);

    /// <summary>Creates an <see cref="InsertSpellCast"/> write directly (for one-off inserts or fan-out loops).</summary>
    public static InsertSpellCast CreateInsert(
        Guid roundId,
        string casterId,
        Guid cardInstanceId,
        DateTimeOffset castAt,
        string? effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? reactionWindowId = null,
        Guid? sourceCastId = null,
        Guid? id = null) =>
        new(BuildRow(
            roundId, casterId, cardInstanceId, castAt, effectKind,
            targetPlayerId, effectParams, castInputs, targetRole, targetPending,
            negated, parentCastId, reactionWindowId, sourceCastId, id));

    /// <summary>Creates an <see cref="InsertSpellCast"/> write using a strongly-typed <see cref="EffectKind"/>.</summary>
    public static InsertSpellCast CreateInsert(
        Guid roundId,
        string casterId,
        Guid cardInstanceId,
        DateTimeOffset castAt,
        EffectKind effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? reactionWindowId = null,
        Guid? sourceCastId = null,
        Guid? id = null) =>
        new(BuildRow(
            roundId, casterId, cardInstanceId, castAt, effectKind.ToWire(),
            targetPlayerId, effectParams, castInputs, targetRole, targetPending,
            negated, parentCastId, reactionWindowId, sourceCastId, id));

    /// <summary>Appends an <see cref="InsertSpellCast"/> write to the scoped write list and returns the minted cast id.</summary>
    public Guid Emit(
        string? effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? sourceCastId = null)
    {
        var id = _newId();
        _writes.Add(CreateInsert(
            _roundId, _casterId, _cardInstanceId, _castAt, effectKind,
            targetPlayerId, effectParams, castInputs, targetRole, targetPending,
            negated, parentCastId, _reactionWindowId, sourceCastId, id));
        return id;
    }

    /// <summary>Appends an <see cref="InsertSpellCast"/> write using a strongly-typed <see cref="EffectKind"/>
    /// and returns the minted cast id.</summary>
    public Guid Emit(
        EffectKind effectKind,
        string? targetPlayerId = null,
        JsonElement? effectParams = null,
        JsonElement? castInputs = null,
        string? targetRole = null,
        bool targetPending = false,
        bool negated = false,
        Guid? parentCastId = null,
        Guid? sourceCastId = null) =>
        Emit(
            effectKind.ToWire(), targetPlayerId, effectParams, castInputs, targetRole,
            targetPending, negated, parentCastId, sourceCastId);
}
