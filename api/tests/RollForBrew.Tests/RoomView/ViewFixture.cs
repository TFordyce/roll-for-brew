using System.Text.Json;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests.RoomView;

public sealed class ViewFixture
{
    public static readonly Guid RoomId = Guid.Parse("00000000-0000-4000-8000-000000000a01");
    public static readonly Guid RoundId = Guid.Parse("00000000-0000-4000-8000-000000000b01");
    public static readonly DateTimeOffset T0 = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

    public string Viewer = "ann";
    public bool IsTest;
    public DateTimeOffset Now = T0.AddMinutes(1);
    public string[] RoomPlayers = ["ann", "bob", "cat"];
    public List<RoundRow> Rounds = [];
    public List<RoundParticipantRow> Participants = [];
    public List<RoundLayerParticipantRow> LayerParticipants = [];
    public List<RollRow> Rolls = [];
    public List<SpellCastRow> Casts = [];
    public List<ActiveEffectRow> ActiveEffects = [];
    public List<SpellCardRow> Cards = [];
    public List<SpellCardEffectRow> CardEffects = [];
    public List<DeckInstanceRow> Deck = [];
    public List<ReactionWindowRow> Windows = [];
    public List<ReactionPassRow> Passes = [];
    public List<ReactionSkipVoteRow> SkipVotes = [];
    public List<PendingRoundReplayRow> PendingReplays = [];
    public ViewExtras Extras = null!;
    private long _seq;

    public ViewFixture()
    {
        Extras = new ViewExtras(
            RoomPlayers.Append("zed").Select(p => new PlayerInfo(p, p.ToUpperInvariant(), $"{p}@x.test", null, false)).ToList(),
            null, null, [], null, null);
    }

    public static RoundRow Round(Guid id, string status, string startedBy = "ann", int layer = 0, DateTimeOffset? started = null,
        DateTimeOffset? closed = null, DateTimeOffset? resolved = null, string? brewer = null, int generation = 1) =>
        new(id, RoomId, startedBy, status, started ?? T0, resolved, closed, brewer, null, layer, 0, generation, [], null, null, null);

    public static RoundParticipantRow Participant(string player, Guid? round = null, DateTimeOffset? at = null, DateTimeOffset? excluded = null) =>
        new(round ?? RoundId, player, at ?? T0, excluded);

    public static RollRow Roll(string player, int value, int layer = 0, Guid? round = null, int generation = 1, int? discarded = null) =>
        new(round ?? RoundId, player, layer, value, "in_app", 0, T0.AddSeconds(30), discarded, false, generation);

    public SpellCardRow AddCard(string name, string castingTime = "A", string target = "PLAYER", string tier = "common",
        string? polarity = null, string? edition = "4th", string? soleEffectKind = null, string? soleEffectParams = null)
    {
        var card = new SpellCardRow(Guid.NewGuid(), name, castingTime, target, tier, "text", null, polarity, edition);
        Cards.Add(card);
        if (soleEffectKind is not null)
            CardEffects.Add(new SpellCardEffectRow(Guid.NewGuid(), card.Id, "TARGET", soleEffectKind,
                JsonDocument.Parse(soleEffectParams ?? "{}").RootElement, 1));
        return card;
    }

    public DeckInstanceRow AddHeld(string player, SpellCardRow card, string location = "held")
    {
        var inst = new DeckInstanceRow(Guid.NewGuid(), card.Id, location, player);
        Deck.Add(inst);
        return inst;
    }

    public SpellCastRow AddCast(string caster, SpellCardRow card, string? effectKind, string? target = null,
        bool targetPending = false, string? effectParams = null, string? castInputs = null, Guid? roundId = null,
        Guid? windowId = null, bool negated = false, long? seq = null, string? targetRole = null)
    {
        var inst = new DeckInstanceRow(Guid.NewGuid(), card.Id, "in_deck", null);
        Deck.Add(inst);
        var row = new SpellCastRow(
            Guid.NewGuid(), roundId ?? RoundId, caster, inst.Id, target, targetPending, effectKind,
            effectParams is null ? null : JsonDocument.Parse(effectParams).RootElement,
            null, T0.AddSeconds(10), windowId, negated, seq ?? ++_seq, targetRole,
            castInputs is null ? null : JsonDocument.Parse(castInputs).RootElement,
            null, null, null, 0, null);
        Casts.Add(row);
        return row;
    }

    public ActiveEffectRow AddEffect(string target, string caster, SpellCardRow card, Guid sourceCastId,
        string effectKind, string effectParams = "{}", int? roundsRemaining = null, bool undispellable = false)
    {
        var row = new ActiveEffectRow(Guid.NewGuid(), RoomId, target, caster, sourceCastId, card.Id, effectKind,
            JsonDocument.Parse(effectParams).RootElement, roundsRemaining, T0.AddSeconds(5), undispellable, null);
        ActiveEffects.Add(row);
        return row;
    }

    public ViewFixture WithExtras(Func<ViewExtras, ViewExtras> f) { Extras = f(Extras); return this; }

    public ViewFixture OpenRound(params string[] declared)
    {
        Rounds.Add(Round(RoundId, "open"));
        foreach (var p in declared) Participants.Add(Participant(p));
        return this;
    }

    public ViewFixture ClosedRound(int layer = 0, params string[] declared)
    {
        Rounds.Add(Round(RoundId, "closed", layer: layer, closed: T0.AddSeconds(20)));
        foreach (var p in declared) Participants.Add(Participant(p));
        return this;
    }

    public RoundSnapshot Snapshot() => new(
        RoomId, Now,
        [new RoomRow(RoomId, IsTest, 7)],
        Rounds, Participants, LayerParticipants, Rolls, Casts, ActiveEffects, Deck, Cards, CardEffects,
        RoomPlayers.Select((p, i) => new RoomPlayerRow(RoomId, p, 3 - i)).ToList(),
        [], Windows, Passes, SkipVotes, PendingReplays);

    public RoomViewResponse Project() => RoomViewProjector.Project(Snapshot(), 7, Viewer, Extras);

    public string Json() => JsonSerializer.Serialize(Project(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
