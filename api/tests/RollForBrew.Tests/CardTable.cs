using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>A closed round with cards already played on it, each a card of its own. A card's rows share
/// one instance, and rows are in play order.</summary>
internal sealed class CardTable
{
    private readonly List<SpellCardRow> _cards = [];
    private readonly List<DeckInstanceRow> _instances = [];
    private readonly List<SpellCastRow> _casts = [];
    private readonly List<ActiveEffectRow> _effects = [];
    private long _seq;

    /// <summary>Plays a card with one row. Pass <paramref name="on"/> to add another row to a card already played.</summary>
    public SpellCastRow Play(
        string card, string caster, string? kind, string effect = "{}", string? target = null, string inputs = "{}",
        SpellCastRow? on = null, Guid? answering = null, bool reaction = true, int? duration = null, string tier = "rare",
        string role = "TARGET", bool lasting = false, bool pending = false, Guid? source = null)
    {
        var instance = on?.CardInstanceId ?? Guid.NewGuid();
        if (on is null)
        {
            var row = new SpellCardRow(Guid.NewGuid(), card, reaction ? "R" : "A", "TABLE", tier, "", duration, null);
            _cards.Add(row);
            _instances.Add(new DeckInstanceRow(instance, row.Id, "in_deck", null));
        }
        var seq = ++_seq;
        var cast = new SpellCastRow(
            Guid.NewGuid(), Round, caster, instance, target, pending, kind, Json(effect), answering,
            Now.AddMinutes(-1).AddSeconds(seq), reaction ? Window : null, false, seq, role, Json(inputs), null, null, null, 0, source);
        _casts.Add(cast);
        if (lasting)
            _effects.Add(new ActiveEffectRow(Guid.NewGuid(), Room, target ?? caster, caster, cast.Id,
                _instances.Single(i => i.Id == instance).CardId, kind!, Json(effect), duration, cast.CastAt, false, null));
        return cast;
    }

    /// <summary>A flat bonus or penalty for the round.</summary>
    public SpellCastRow Modify(string player, int delta) =>
        Play("Lucky Sip", player, "flat_modifier", $$"""{"delta": {{delta}}}""", player, role: "CASTER");

    public RoundSnapshot Snapshot(int[] rolls, int[]? modifiers = null) =>
        Closed(rolls, modifiers, _casts, _instances, _cards) with { ActiveEffects = [.. _effects] };
}
