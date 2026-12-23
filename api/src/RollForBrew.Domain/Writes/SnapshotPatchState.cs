using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>
/// Mutable, lazily-cloning working state for <see cref="SnapshotPatcher"/>.
/// Clones each <see cref="RoundSnapshot"/> collection only on its first mutation so multi-write
/// loops can apply writes incrementally via <see cref="Apply(Write)"/> and observe <see cref="Current"/>
/// without cloning the snapshot or its lists on every iteration.
/// </summary>
public sealed class SnapshotPatchState
{
    private const uint BitRounds = 1u << 0;
    private const uint BitParticipants = 1u << 1;
    private const uint BitLayerParticipants = 1u << 2;
    private const uint BitRolls = 1u << 3;
    private const uint BitCasts = 1u << 4;
    private const uint BitEffects = 1u << 5;
    private const uint BitDeck = 1u << 6;
    private const uint BitRoomPlayers = 1u << 7;
    private const uint BitWindows = 1u << 8;
    private const uint BitPasses = 1u << 9;
    private const uint BitSkipVotes = 1u << 10;
    private const uint BitPendingReplays = 1u << 11;
    private const uint BitInDeck = 1u << 12;
    private const uint BitPendingDraws = 1u << 13;

    private readonly RoundSnapshot _base;
    private RoundSnapshot? _current;
    private uint _owned;

    private List<RoundRow>? _rounds;
    private List<RoundParticipantRow>? _participants;
    private List<RoundLayerParticipantRow>? _layerParticipants;
    private List<RollRow>? _rolls;
    private List<SpellCastRow>? _casts;
    private List<ActiveEffectRow>? _effects;
    private List<DeckInstanceRow>? _deck;
    private List<RoomPlayerRow>? _roomPlayers;
    private List<ReactionWindowRow>? _windows;
    private List<ReactionPassRow>? _passes;
    private List<ReactionSkipVoteRow>? _skipVotes;
    private List<PendingRoundReplayRow>? _pendingReplays;
    private List<Guid>? _inDeck;
    private List<PendingSpellDrawRow>? _pendingDraws;
    private Dictionary<Guid, (string TraceJson, string SummaryJson)>? _roundTraces;
    private long? _maxSeq;

    internal SnapshotPatchState(RoundSnapshot snapshot)
    {
        _base = snapshot;
        _current = snapshot;
    }

    /// <summary>
    /// Live snapshot view reflecting all writes applied so far. Reuses the cached
    /// <see cref="RoundSnapshot"/> instance while mutations touch already-cloned collections.
    /// Call <see cref="Build"/> when handing a snapshot off past subsequent <see cref="Apply(Write)"/> calls.
    /// </summary>
    public RoundSnapshot Current => _current ??= _base with
    {
        Rounds = _rounds ?? _base.Rounds,
        RoundParticipants = _participants ?? _base.RoundParticipants,
        RoundLayerParticipants = _layerParticipants ?? _base.RoundLayerParticipants,
        Rolls = _rolls ?? _base.Rolls,
        SpellCasts = _casts ?? _base.SpellCasts,
        ActiveEffects = _effects ?? _base.ActiveEffects,
        DeckInstances = _deck ?? _base.DeckInstances,
        RoomPlayers = _roomPlayers ?? _base.RoomPlayers,
        ReactionWindows = _windows ?? _base.ReactionWindows,
        ReactionPasses = _passes ?? _base.ReactionPasses,
        ReactionSkipVotes = _skipVotes ?? _base.ReactionSkipVotes,
        PendingRoundReplays = _pendingReplays ?? _base.PendingRoundReplays,
        InDeckCardIds = _inDeck ?? _base.InDeckCardIds,
        PendingSpellDraws = _pendingDraws ?? _base.PendingSpellDraws,
    };

    /// <summary>Applies a single <see cref="Write"/> to this state and returns <see langword="this"/>.</summary>
    public SnapshotPatchState Apply(Write write)
    {
        SnapshotPatcher.Dispatch(this, write);
        return this;
    }

    /// <summary>Applies every <see cref="Write"/> in order and returns <see langword="this"/>.</summary>
    public SnapshotPatchState Apply(IEnumerable<Write> writes)
    {
        foreach (var write in writes)
            SnapshotPatcher.Dispatch(this, write);
        return this;
    }

    /// <summary>
    /// Materializes the patched <see cref="RoundSnapshot"/> (returning the original instance unchanged
    /// when no collections were modified) and detaches internal list ownership so any later
    /// <see cref="Apply(Write)"/> copies on write rather than mutating the returned snapshot.
    /// </summary>
    public RoundSnapshot Build()
    {
        var snapshot = Current;
        _owned = 0;
        return snapshot;
    }

    internal DateTimeOffset DbNow => _base.DbNow;

    internal IReadOnlyList<RoundRow> CurrentRounds => _rounds ?? _base.Rounds;
    internal IReadOnlyList<RollRow> CurrentRolls => _rolls ?? _base.Rolls;
    internal IReadOnlyList<RoundLayerParticipantRow> CurrentLayerParticipants => _layerParticipants ?? _base.RoundLayerParticipants;
    internal IReadOnlyList<SpellCastRow> CurrentCasts => _casts ?? _base.SpellCasts;

    internal List<RoundRow> Rounds() => Mutable(ref _rounds, _base.Rounds, BitRounds);
    internal List<RoundParticipantRow> Participants() => Mutable(ref _participants, _base.RoundParticipants, BitParticipants);
    internal List<RoundLayerParticipantRow> LayerParticipants() => Mutable(ref _layerParticipants, _base.RoundLayerParticipants, BitLayerParticipants);
    internal List<RollRow> Rolls() => Mutable(ref _rolls, _base.Rolls, BitRolls);
    internal List<SpellCastRow> Casts() => Mutable(ref _casts, _base.SpellCasts, BitCasts);
    internal List<ActiveEffectRow> Effects() => Mutable(ref _effects, _base.ActiveEffects, BitEffects);
    internal List<DeckInstanceRow> Deck() => Mutable(ref _deck, _base.DeckInstances, BitDeck);
    internal List<RoomPlayerRow> RoomPlayers() => Mutable(ref _roomPlayers, _base.RoomPlayers, BitRoomPlayers);
    internal List<ReactionWindowRow> Windows() => Mutable(ref _windows, _base.Windows, BitWindows);
    internal List<ReactionPassRow> Passes() => Mutable(ref _passes, _base.Passes, BitPasses);
    internal List<ReactionSkipVoteRow> SkipVotes() => Mutable(ref _skipVotes, _base.SkipVotes, BitSkipVotes);
    internal List<PendingRoundReplayRow> PendingReplays() => Mutable(ref _pendingReplays, _base.PendingReplays, BitPendingReplays);
    internal List<Guid> InDeck() => Mutable(ref _inDeck, _base.InDeck, BitInDeck);
    internal List<PendingSpellDrawRow> PendingDraws() => Mutable(ref _pendingDraws, _base.PendingDraws, BitPendingDraws);

    internal long NextSeq()
    {
        _maxSeq ??= CurrentCasts.Select(c => c.Seq).DefaultIfEmpty(0).Max();
        _maxSeq = _maxSeq.Value + 1;
        return _maxSeq.Value;
    }

    internal void MarkInDeck(Guid cardId)
    {
        var list = InDeck();
        if (!list.Contains(cardId)) list.Add(cardId);
    }

    internal void StashRoundTrace(Guid roundId, string traceJson, string summaryJson) =>
        (_roundTraces ??= [])[roundId] = (traceJson, summaryJson);

    internal bool TryGetRoundTrace(Guid roundId, out (string TraceJson, string SummaryJson) trace)
    {
        if (_roundTraces is not null && _roundTraces.TryGetValue(roundId, out trace))
            return true;
        trace = default;
        return false;
    }

    internal void ClearRoundTrace(Guid roundId) => _roundTraces?.Remove(roundId);

    private List<T> Mutable<T>(ref List<T>? field, IReadOnlyList<T> fallback, uint bit)
    {
        if ((_owned & bit) != 0)
            return field!;

        field = [.. field ?? fallback];
        _owned |= bit;
        _current = null;
        return field;
    }

    internal static readonly JsonSerializerOptions UnescapedJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonElement EmptyObject = ToElement(new JsonObject());

    internal static void UpdateEach<T>(List<T> list, Func<T, bool> match, Func<T, T> update)
    {
        for (var i = 0; i < list.Count; i++)
            if (match(list[i])) list[i] = update(list[i]);
    }

    internal static JsonElement ParseElement(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    internal static JsonElement ToElement(JsonNode node) =>
        JsonSerializer.SerializeToElement(node, UnescapedJson);

    internal static JsonElement MergeObject(JsonElement? existing, JsonObject patch)
    {
        var merged = existing is { ValueKind: JsonValueKind.Object } obj
            ? JsonObject.Create(obj) ?? new JsonObject()
            : new JsonObject();
        foreach (var (k, v) in patch)
            merged[k] = v?.DeepClone();
        return ToElement(merged);
    }

    internal static void PatchCastInputs(List<SpellCastRow> casts, Func<SpellCastRow, bool> match, JsonObject patch) =>
        UpdateEach(casts, match, c => c with { CastInputs = MergeObject(c.CastInputs, patch) });

    internal static void PatchCastInputs(List<SpellCastRow> casts, Func<SpellCastRow, bool> match, string patchJson)
    {
        JsonObject? patch = null;
        UpdateEach(casts, match, c =>
        {
            patch ??= JsonNode.Parse(patchJson)!.AsObject();
            return c with { CastInputs = MergeObject(c.CastInputs, patch) };
        });
    }
}
