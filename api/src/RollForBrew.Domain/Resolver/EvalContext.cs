using System.Text.Json;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

internal sealed class WorkingCast
{
    public required Guid Id { get; init; }
    public required Guid RoundId { get; init; }
    public required string CasterId { get; init; }
    public required Guid CardInstanceId { get; init; }
    public string? TargetPlayerId { get; set; }
    public bool TargetPending { get; set; }
    public string? EffectKind { get; init; }
    public JsonElement? EffectParams { get; init; }
    public Guid? ParentCastId { get; init; }
    public DateTimeOffset CastAt { get; init; }
    public Guid? ReactionWindowId { get; init; }
    public bool Negated { get; set; }
    public long Seq { get; init; }
    public string? TargetRole { get; set; }
    public JsonElement? CastInputs { get; init; }
    public Guid? RedirectedToCastId { get; set; }
    public Guid? SeizedByCastId { get; set; }
    public Guid? CopiedCastId { get; set; }
    public int Generation { get; init; }
    public Guid? SourceCastId { get; init; }
    public bool SeizedKept { get; set; }
    public bool Synthesized { get; init; }

    public bool IsCourageSpend => CastInputs.Has("courage_token_cast_id");

    public static WorkingCast From(SpellCastRow r) => new()
    {
        Id = r.Id, RoundId = r.RoundId, CasterId = r.CasterId, CardInstanceId = r.CardInstanceId,
        TargetPlayerId = r.TargetPlayerId, TargetPending = r.TargetPending, EffectKind = r.EffectKind,
        EffectParams = r.EffectParams, ParentCastId = r.ParentCastId, CastAt = r.CastAt,
        ReactionWindowId = r.ReactionWindowId, Negated = r.Negated, Seq = r.Seq, TargetRole = r.TargetRole,
        CastInputs = r.CastInputs, RedirectedToCastId = r.RedirectedToCastId, SeizedByCastId = r.SeizedByCastId,
        CopiedCastId = r.CopiedCastId, Generation = r.Generation, SourceCastId = r.SourceCastId,
        SeizedKept = r.CastInputs.Flag("seized_kept"),
    };

    public SpellCastRow ToRow() => new(
        Id, RoundId, CasterId, CardInstanceId, TargetPlayerId, TargetPending, EffectKind, EffectParams,
        ParentCastId, CastAt, ReactionWindowId, Negated, Seq, TargetRole, CastInputs, RedirectedToCastId,
        SeizedByCastId, CopiedCastId, Generation, SourceCastId);

    public CastFlags Flags() => new(Id, Negated, RedirectedToCastId, SeizedByCastId, CopiedCastId, TargetPlayerId, TargetRole, TargetPending, SeizedKept);
}

internal sealed class RollerState(string playerId, int roll, decimal snapshotModifier)
{
    public string PlayerId { get; } = playerId;
    public int Roll { get; set; } = roll;
    public decimal SnapshotModifier { get; } = snapshotModifier;
    public decimal ComposedModifier { get; set; } = snapshotModifier;
    public bool DiceReduced { get; set; }
}

internal sealed record ModEffect(
    long? PlayedAt, string Kind, Guid? CastId, Guid? ActiveEffectId, string? CardName, string? CasterPlayerId,
    string TargetPlayer, decimal? Flat = null, decimal? Mult = null, decimal? Set = null, bool Backfire = false, bool CourageToken = false,
    (string, object?)[]? Extras = null);

internal sealed class EvalContext
{
    public EvalContext(RoundSnapshot snapshot, RoundRow round, IDieRoller dice)
    {
        S = snapshot; Round = round; RoundId = round.Id; RoomId = round.RoomId; Gen = round.ReplayGeneration; Dice = dice;
        _instances = snapshot.DeckInstances.ToDictionary(d => d.Id);
        _cards = snapshot.SpellCards.ToDictionary(c => c.Id);
        AllCasts = snapshot.SpellCasts.Select(WorkingCast.From).ToDictionary(c => c.Id);
        Casts = AllCasts.Values.Where(c => c.RoundId == RoundId).OrderBy(c => c.Seq).ToList();
        _live = new Lazy<IReadOnlyList<ActiveEffectRow>>(() => Live(snapshot));
        _skipMap = new Lazy<IReadOnlyDictionary<string, (Guid AeId, string CasterId)>>(BuildSkipMap);
    }

    public RoundSnapshot S { get; }
    public RoundRow Round { get; }
    public Guid RoundId { get; }
    public Guid RoomId { get; }
    public int Gen { get; }
    public IDieRoller Dice { get; }
    public bool IsPreview { get; init; }

    /// <summary>A counter can itself be countered until Layer 0's window closes.</summary>
    public bool Layer0WindowClosed => RoundQueries.IsLayer0WindowClosed(S, RoundId);

    public Dictionary<Guid, WorkingCast> AllCasts { get; }
    public List<WorkingCast> Casts { get; }
    private long _nextSeq;
    public WorkingCast AddCast(Func<long, WorkingCast> make)
    {
        if (_nextSeq == 0) _nextSeq = AllCasts.Values.Select(c => c.Seq).DefaultIfEmpty(0).Max();
        var c = make(++_nextSeq);
        AllCasts[c.Id] = c;
        Casts.Add(c);
        if (EffectKinds.IsCounter(c.EffectKind))
        {
            _clrCache = null;
            _exemptionsCache = null;
            _invocationsCache = null;
        }
        return c;
    }

    private readonly Dictionary<Guid, DeckInstanceRow> _instances;
    private readonly Dictionary<Guid, SpellCardRow> _cards;
    public SpellCardRow? CardOfInstance(Guid instanceId) =>
        _instances.TryGetValue(instanceId, out var i) && _cards.TryGetValue(i.CardId, out var c) ? c : null;
    public SpellCardRow? CardOfCast(WorkingCast c) => CardOfInstance(c.CardInstanceId);
    public SpellCardRow? Card(Guid cardId) => _cards.GetValueOrDefault(cardId);

    private Lazy<IReadOnlyList<ActiveEffectRow>> _live;
    public IReadOnlyList<ActiveEffectRow> LiveEffects => _live.Value;

    private List<ActiveEffectRow> Live(RoundSnapshot s) => [.. ActiveEffects.AsOf(s, RoomId, RoundId).Where(e => e.RoomId == RoomId)];

    /// <summary>Reads the lasting effects again now it's settled which cards were cancelled this round (#724).</summary>
    public void RefreshLiveEffects()
    {
        if (!S.SpellCasts.Any(c => AllCasts[c.Id].Negated != c.Negated)) return;
        _live = new Lazy<IReadOnlyList<ActiveEffectRow>>(Live(S with { SpellCasts = [.. S.SpellCasts.Select(c => c with { Negated = AllCasts[c.Id].Negated })] }));
    }

    private readonly Lazy<IReadOnlyDictionary<string, (Guid AeId, string CasterId)>> _skipMap;
    public IReadOnlyDictionary<string, (Guid AeId, string CasterId)> SkipMap => _skipMap.Value;

    private IReadOnlyDictionary<string, (Guid AeId, string CasterId)> BuildSkipMap()
    {
        var map = new Dictionary<string, (Guid AeId, string CasterId)>(StringComparer.Ordinal);
        foreach (var g in LiveEffects.Where(e => e.EffectKind == EffectKind.TargetingSkip.ToWire()).GroupBy(e => e.TargetPlayerId))
        {
            var first = g.OrderBy(e => e.CreatedAt).First();
            map[g.Key] = (first.Id, first.CasterId);
        }
        return map;
    }

    private List<ClrRow>? _clrCache;
    private List<RollExemption>? _exemptionsCache;
    private List<Invocation>? _invocationsCache;

    public List<ClrRow> GetCastLogResolution() => _clrCache ??= Rules.CastLogResolution(this);
    public List<RollExemption> GetRollExemptions() => _exemptionsCache ??= Rules.RollExemptions(this, GetCastLogResolution());
    public List<Invocation> GetInvocationResolution() => _invocationsCache ??= Rules.InvocationResolution(this);

    private readonly Dictionary<string, RollerState> _rollersById = new(StringComparer.Ordinal);
    public List<RollerState> Rollers { get; } = [];

    /// <summary>What each player's modifier counts as this round, cards included. Players who don't roll are here too.</summary>
    public Dictionary<string, decimal> Modifiers { get; } = new(StringComparer.Ordinal);

    /// <summary><see cref="Modifiers"/> as they stood when a card that picks by modifier was played, by cast.</summary>
    public Dictionary<Guid, IReadOnlyDictionary<string, decimal>> ModifiersWhenPlayed { get; } = [];

    public void AddRoller(RollerState roller)
    {
        Rollers.Add(roller);
        _rollersById[roller.PlayerId] = roller;
    }

    public RollerState? FindRoller(string? playerId) =>
        playerId is not null && _rollersById.TryGetValue(playerId, out var r) ? r : null;

    public bool HasRoller(string? playerId) =>
        playerId is not null && _rollersById.ContainsKey(playerId);

    public bool HasInvocations { get; set; }
    public bool HasCounters { get; set; }
    public List<ClrRow> ClrRows { get; set; } = [];
    public HashSet<Guid> NegatedGroups { get; } = [];
    public Dictionary<Guid, string> RedirectMap { get; } = [];
    public List<ActiveEffectRow> WardEffects { get; } = [];
    public Dictionary<string, int> RoomPlayerModifierWrites { get; } = [];
    public List<HeistMove> HeistMoves { get; } = [];

    public List<TraceStep> Trace { get; } = [];
    public TraceStep Emit(
        string kind, SourceCast source, string? target, TraceValue before, TraceValue after,
        params (string Key, object? Value)[] extras)
    {
        var step = TraceStep.Create(Trace.Count, kind, source, target, before, after, extras);
        Trace.Add(step);
        return step;
    }

    public List<SummaryEntry> Summary { get; } = [];
    public string Outcome { get; set; } = "brewer";
    public string? BrewerId { get; set; }
    public string? BrewerSource { get; set; }
    public List<string>? TiedPlayers { get; set; }
    public PendingTeaMakerRolloff? PendingRolloff { get; set; }
    public PendingRevoltPick? PendingPick { get; set; }
    public int? ModifierGain { get; set; }
    public EarlTransfer? EarlTransfer { get; set; }
    public BrewerRecord? BrewerRecord { get; set; }

    public int ParticipantCount => S.RoundParticipants.Count(p => p.RoundId == RoundId);
}
