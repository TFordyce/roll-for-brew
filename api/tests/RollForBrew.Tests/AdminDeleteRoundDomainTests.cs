using RollForBrew.Domain;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 8 (#563): what Admin Round Deletion leaves for the evaluator, at the
/// domain seam. <see cref="Deleted"/> applies the foreign keys a <c>delete from rounds</c> fires
/// (its participants, rolls and casts cascade; active effects cascade with their source cast;
/// other casts' <c>source_cast_id</c> is set null, 0116). The parity-audit rows logged for slice 8
/// on Bitter Leech, Calami-Tea and Brew IOU are covered here; the HTTP side (the delete, the audit
/// row and the cache recompute) is <see cref="AdminHttpTests"/>.</summary>
public class AdminDeleteRoundDomainTests
{
    private static RoundSnapshot Deleted(RoundSnapshot s, Guid roundId)
    {
        var goneCasts = s.SpellCasts.Where(c => c.RoundId == roundId).Select(c => c.Id).ToHashSet();
        return s with
        {
            Rounds = s.Rounds.Where(r => r.Id != roundId).ToList(),
            RoundParticipants = s.RoundParticipants.Where(p => p.RoundId != roundId).ToList(),
            RoundLayerParticipants = s.RoundLayerParticipants.Where(p => p.RoundId != roundId).ToList(),
            Rolls = s.Rolls.Where(r => r.RoundId != roundId).ToList(),
            SpellCasts = s.SpellCasts.Where(c => c.RoundId != roundId)
                .Select(c => c.SourceCastId is { } src && goneCasts.Contains(src) ? c with { SourceCastId = null } : c).ToList(),
            ActiveEffects = s.ActiveEffects.Where(e => !goneCasts.Contains(e.SourceCastId)).ToList(),
        };
    }

    private static Guid OriginRound(GoldenFixture fx, string effectKind)
    {
        var effect = fx.Snapshot.ActiveEffects.Single(e => e.EffectKind == effectKind);
        var origin = fx.Snapshot.SpellCasts.Single(c => c.Id == effect.SourceCastId).RoundId;
        Assert.NotEqual(fx.RoundId, origin);
        return origin;
    }

    [Fact]
    public void Bitter_Leech_deleting_the_origin_round_stops_the_drain()
    {
        var fx = GoldenFixture.Load("4b-pre-bitter-leech-tick-synthesis");
        Assert.NotEmpty(Evaluator.Evaluate(fx.Snapshot, fx.RoundId, new ScriptedDieRoller()).Derived.SynthesizedCasts);

        var after = Deleted(fx.Snapshot, OriginRound(fx, "persistent_modifier_transfer"));
        var res = Evaluator.Evaluate(after, fx.RoundId, new ScriptedDieRoller());

        Assert.DoesNotContain(res.Derived.SynthesizedCasts, c => c.CastInputs?.TryGetProperty("bitter_leech_tick", out _) == true);
    }

    [Fact]
    public void Calami_Tea_deleting_the_origin_round_stops_the_dice_tick()
    {
        var fx = GoldenFixture.Load("3-pre-calami-tea-tick-warded");
        var origin = OriginRound(fx, "per_round_dice_tick");
        var anchor = fx.Snapshot.ActiveEffects.Single(e => e.EffectKind == "per_round_dice_tick").SourceCastId;

        var roller = new ScriptedDieRoller();
        var res = Evaluator.Evaluate(Deleted(fx.Snapshot, origin), fx.RoundId, roller);

        Assert.DoesNotContain(res.Derived.SynthesizedCasts, c => c.SourceCastId == anchor || c.EffectKind == "per_round_dice_tick");
    }

    [Fact]
    public void Brew_IOU_deleting_the_IOU_round_erases_the_debt()
    {
        var fx = GoldenFixture.Load("05-brew-debt-round-paid");
        Assert.Equal("brew_debt", Evaluator.Evaluate(fx.Snapshot, fx.RoundId, new ScriptedDieRoller()).BrewerSource);
        var iou = fx.Snapshot.Rounds.Single(r => r.BrewerSource == "brew_iou").Id;

        // With the debt gone the round is an ordinary one, which nobody has rolled in yet.
        var e = Assert.Throws<RefusalException>(() => Evaluator.Evaluate(Deleted(fx.Snapshot, iou), fx.RoundId, new ScriptedDieRoller()));
        Assert.Equal("resolve_round_not_all_rolled", e.Code);
    }

    [Fact]
    public void Brew_IOU_deleting_the_paying_round_makes_the_debt_owed_again()
    {
        var fx = GoldenFixture.Load("05-brew-debt-round-paid");
        var t0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var castId = fx.Snapshot.SpellCasts.Single().Id;
        var paying = new RoundRow(
            Guid.NewGuid(), fx.Snapshot.RoomId, "p", "resolved", t0, t0, t0, "p", 1, 0, 1, 0, [], "brew_debt", castId, null);
        var paid = fx.Snapshot with { Rounds = [.. fx.Snapshot.Rounds, paying] };
        Assert.Throws<RefusalException>(() => Evaluator.Evaluate(paid, fx.RoundId, new ScriptedDieRoller()));

        var res = Evaluator.Evaluate(Deleted(paid, paying.Id), fx.RoundId, new ScriptedDieRoller());

        Assert.Equal("brew_debt", res.BrewerSource);
    }
}
