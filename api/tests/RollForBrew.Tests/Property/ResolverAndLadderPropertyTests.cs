using System.Text.Json;
using CsCheck;
using RollForBrew.Domain;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests.Property;

public class ResolverAndLadderPropertyTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static JsonElement JsonObj(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RoundSnapshot EmptySnapshot(Guid roomId, bool isTest = false) =>
        new(roomId, T0,
            [new RoomRow(roomId, isTest)],
            [], [], [], [], [], [], [], [], [], [], []);

    private static RoundRow MakeRound(
        Guid roundId, Guid roomId, string status, DateTimeOffset startedAt,
        string? brewerId = null, int? cupsMade = null, int layer = 0, int brewerModifierGain = 0,
        DateTimeOffset? closedAt = null, DateTimeOffset? resolvedAt = null) =>
        new(roundId, roomId, "p0", status, startedAt, resolvedAt, closedAt,
            brewerId, cupsMade, layer, brewerModifierGain, 0, [], null, null, null);

    private static SpellCardRow MakeCard(Guid cardId, string name, string castingTime = "A", string target = "SELF", string tier = "common") =>
        new(cardId, name, castingTime, target, tier, "", null, null);

    private static SpellCastRow MakeCast(
        Guid id, Guid roundId, Guid instId, string casterId, string? targetPlayerId, string? targetRole,
        string? effectKind, JsonElement? effectParams, JsonElement? castInputs, long seq, DateTimeOffset castAt,
        Guid? parentCastId = null, Guid? reactionWindowId = null, bool targetPending = false, bool negated = false) =>
        new(id, roundId, casterId, instId, targetPlayerId, targetPending, effectKind, effectParams,
            parentCastId, castAt, reactionWindowId, negated, seq, targetRole, castInputs,
            null, null, null, 0, null);

    /// <summary>
    /// #395 (381d8ed3e): BaseModifier &amp; ModifierBreakdown sum brewer_modifier_gain, not cups_made,
    /// so suppressed gains (0 from Drip Tray / Eternal Steep ward) never leak back on recompute.
    /// </summary>
    [Fact]
    public void Prop_395_BaseModifier_sums_brewer_modifier_gain_never_cups_made()
    {
        var gen = Gen.Select(
            Gen.Int[1, 8],
            Gen.Int[0, 12],
            Gen.Int[-5, 5].List[0, 4]);

        gen.Sample((cupsMade, gain, adjustments) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var round = MakeRound(roundId, roomId, "resolved", T0, brewerId: "p0", cupsMade: cupsMade,
                brewerModifierGain: gain, closedAt: T0.AddMinutes(1), resolvedAt: T0.AddMinutes(2));
            var adjs = adjustments.Select((d, i) =>
                new ModifierAdjustmentRow(Guid.NewGuid(), roomId, "p0", "p1", d, $"adj-{i}", T0)).ToList();

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [round],
                ModifierAdjustments = adjs,
            };

            var expected = (decimal)gain + adjustments.Sum();
            Assert.Equal(expected, RoundQueries.BaseModifier(snap, roomId, "p0"));
            var (cups, adjSum, _) = RoundQueries.ModifierBreakdown(snap, roomId, "p0");
            Assert.Equal(gain, cups);
            Assert.Equal(adjustments.Sum(), adjSum);
        });
    }

    /// <summary>
    /// #289 (9c8180e4e): A genuine natural 1 (DiceReduced = false) always outranks a Calami-floored 1
    /// (DiceReduced = true) in lowest-roller selection, regardless of modifiers.
    /// </summary>
    [Fact]
    public void Prop_289_Genuine_nat1_always_outranks_calami_floored_1()
    {
        var gen = Gen.Select(
            Gen.Int[-10, 10],
            Gen.Int[-10, 10],
            Gen.Int[2, 19].List[0, 4]);

        gen.Sample((nat1Mod, flooredMod, otherRolls) =>
        {
            var entries = new List<RollEntry>
            {
                new("genuine", 1, nat1Mod, DiceReduced: false),
                new("floored", 1, flooredMod, DiceReduced: true),
            };
            for (var i = 0; i < otherRolls.Count; i++)
                entries.Add(new($"other{i}", otherRolls[i], 0, DiceReduced: false));

            var picked = RoundQueries.PickLowest(entries);
            Assert.Equal(["genuine"], picked);
        });
    }

    /// <summary>
    /// #432 / #219 / 57fdcc33c: Tie-break layers (layer &gt; 0) bypass all spell logic/trace,
    /// and CupsMade always equals the round's full participant count, never the tied subset.
    /// </summary>
    [Fact]
    public void Prop_432_219_Tie_layer_bypasses_spells_and_reports_full_participant_count()
    {
        var gen = Gen.Select(
            Gen.Int[3, 8],
            Gen.Int[2, 3],
            Gen.Int[1, 5],
            Gen.Int[2, 19].List[3, 3]);

        gen.Sample((fullCount, tiedCount, layer, rawRolls) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var allPlayers = Enumerable.Range(0, fullCount).Select(i => $"p{i}").ToArray();
            var tiedPlayers = allPlayers.Take(tiedCount).ToArray();

            var cardId = Guid.NewGuid();
            var instId = Guid.NewGuid();
            var cast = MakeCast(Guid.NewGuid(), roundId, instId, "p0", "p1", "TARGET",
                "flat_modifier", JsonObj("""{"delta": 5}"""), JsonObj("{}"), 1, T0);

            var snap = new RoundSnapshot(
                roomId, T0,
                [new RoomRow(roomId, false)],
                [MakeRound(roundId, roomId, "closed", T0, layer: layer, closedAt: T0)],
                allPlayers.Select(p => new RoundParticipantRow(roundId, p, T0, null)).ToList(),
                tiedPlayers.Select(p => new RoundLayerParticipantRow(roundId, layer, p, T0, null)).ToList(),
                tiedPlayers.Select((p, i) => new RollRow(roundId, p, layer, rawRolls[i], "manual", 0, T0, null, false, 0)).ToList(),
                [cast],
                [],
                [new DeckInstanceRow(instId, cardId, "discarded", null)],
                [MakeCard(cardId, "Test Card", "A", "OPPONENT")],
                [], [], []);

            var res = Evaluator.Evaluate(snap, roundId, new NoDiceRoller());
            Assert.Equal(layer, res.Layer);
            Assert.Equal(fullCount, res.CupsMade);
            Assert.Empty(res.Trace);
            Assert.Null(res.Players);
            Assert.True(res.Outcome is "brewer" or "tie");
        });
    }

    /// <summary>
    /// #470 (ca680620f): Last Drip (prev_round_highest) skips absent and roll-exempt rollers
    /// and picks the highest remaining roller, or returns inert when nobody qualifies.
    /// </summary>
    [Fact]
    public void Prop_470_LastDrip_skips_absent_and_exempt_rollers()
    {
        var gen = Gen.Select(
            Gen.Int[1, 20].List[2, 6],
            Gen.Bool.List[2, 6],
            Gen.Bool.List[2, 6]);

        gen.Sample((prevRolls, presentFlags, exemptFlags) =>
        {
            var count = prevRolls.Count;
            var roomId = Guid.NewGuid();
            var prevId = Guid.NewGuid();
            var currId = Guid.NewGuid();
            var cardId = Guid.NewGuid();
            var players = Enumerable.Range(0, count).Select(i => $"p{i}").ToArray();

            var participants = new List<RoundParticipantRow>();
            var rolls = new List<RollRow>();
            var casts = new List<SpellCastRow>();
            var instances = new List<DeckInstanceRow>();

            for (var i = 0; i < count; i++)
            {
                participants.Add(new RoundParticipantRow(prevId, players[i], T0, null));
                rolls.Add(new RollRow(prevId, players[i], 0, prevRolls[i], "manual", 0, T0, null, false, 0));

                var isPresent = presentFlags[i % presentFlags.Count];
                if (isPresent)
                    participants.Add(new RoundParticipantRow(currId, players[i], T0.AddHours(1), null));

                if (isPresent && exemptFlags[i % exemptFlags.Count])
                {
                    var instId = Guid.NewGuid();
                    instances.Add(new DeckInstanceRow(instId, cardId, "discarded", null));
                    casts.Add(MakeCast(Guid.NewGuid(), currId, instId, players[i], null, "SELF",
                        "roll_exemption", JsonObj("""{"exempt_from_rolling": true}"""), JsonObj("{}"),
                        i + 1, T0.AddHours(1)));
                }
            }

            var snap = EmptySnapshot(roomId) with
            {
                Rounds =
                [
                    MakeRound(prevId, roomId, "resolved", T0, brewerId: "p0", cupsMade: count,
                        closedAt: T0.AddMinutes(1), resolvedAt: T0.AddMinutes(2)),
                    MakeRound(currId, roomId, "closed", T0.AddHours(1), closedAt: T0.AddHours(1).AddMinutes(1)),
                ],
                RoundParticipants = participants,
                Rolls = rolls,
                SpellCasts = casts,
                DeckInstances = instances,
                SpellCards = [MakeCard(cardId, "Loaf of Lipton", "A", "SELF", "rare")],
            };

            var result = RoundQueries.LastDripTarget(snap, currId);
            if (result.TargetPlayerId is not null)
            {
                var idx = Array.IndexOf(players, result.TargetPlayerId);
                Assert.True(presentFlags[idx % presentFlags.Count]);
                Assert.False(exemptFlags[idx % exemptFlags.Count]);
            }
            else
            {
                Assert.Equal("no_eligible_roller", result.Reason);
                for (var i = 0; i < count; i++)
                    if (presentFlags[i % presentFlags.Count])
                        Assert.True(exemptFlags[i % exemptFlags.Count]);
            }
        });
    }

    /// <summary>
    /// #429 (9bca7e364): ActiveEffects.AsOf only lets an Earl title cast at or before asOfRound
    /// displace an older Earl title, so historical reads still see the earlier round's Earl.
    /// </summary>
    [Fact]
    public void Prop_429_Earl_displacement_is_scoped_to_asOfRound()
    {
        Gen.Int[1, 10].Sample(gapMinutes =>
        {
            var roomId = Guid.NewGuid();
            var r1 = Guid.NewGuid();
            var r2 = Guid.NewGuid();
            var t1 = T0;
            var t2 = T0.AddMinutes(gapMinutes);

            var cast1Id = Guid.NewGuid();
            var cast2Id = Guid.NewGuid();
            var cardId = Guid.NewGuid();
            var inst1 = Guid.NewGuid();
            var inst2 = Guid.NewGuid();

            var snap = EmptySnapshot(roomId) with
            {
                Rounds =
                [
                    MakeRound(r1, roomId, "resolved", t1, brewerId: "p1", cupsMade: 2, closedAt: t1, resolvedAt: t1),
                    MakeRound(r2, roomId, "closed", t2, closedAt: t2),
                ],
                SpellCards = [MakeCard(cardId, "Earl of Earl Grey", "A", "SELF", "rare")],
                DeckInstances =
                [
                    new DeckInstanceRow(inst1, cardId, "discarded", null),
                    new DeckInstanceRow(inst2, cardId, "discarded", null),
                ],
                SpellCasts =
                [
                    MakeCast(cast1Id, r1, inst1, "p0", "p0", "SELF", "brewer_immunity", JsonObj("""{"mode":"earl"}"""), JsonObj("{}"), 1, t1),
                    MakeCast(cast2Id, r2, inst2, "p1", "p1", "SELF", "brewer_immunity", JsonObj("""{"mode":"earl"}"""), JsonObj("{}"), 2, t2),
                ],
                ActiveEffects =
                [
                    new ActiveEffectRow(Guid.NewGuid(), roomId, "p0", "p0", cast1Id, cardId, "brewer_immunity", JsonObj("""{"mode":"earl"}"""), null, t1, false, null),
                    new ActiveEffectRow(Guid.NewGuid(), roomId, "p1", "p1", cast2Id, cardId, "brewer_immunity", JsonObj("""{"mode":"earl"}"""), null, t2, false, null),
                ],
            };

            var asOfR1 = ActiveEffects.AsOf(snap, roomId, r1);
            Assert.Contains(asOfR1, e => e.TargetPlayerId == "p0");

            var asOfR2 = ActiveEffects.AsOf(snap, roomId, r2);
            Assert.Single(asOfR2);
            Assert.Equal("p1", asOfR2[0].TargetPlayerId);
        });
    }

    /// <summary>
    /// #464 (402421ad2): ActiveEffects.AsOf computes positive RoundsRemaining and excludes
    /// expired or dispelled effects.
    /// </summary>
    [Fact]
    public void Prop_464_ActiveEffects_AsOf_computes_RoundsRemaining_and_excludes_dispelled()
    {
        var gen = Gen.Select(
            Gen.Int[1, 5],
            Gen.Int[0, 6],
            Gen.Bool);

        gen.Sample((duration, elapsed, dispelled) =>
        {
            var roomId = Guid.NewGuid();
            var cardId = Guid.NewGuid();
            var instId = Guid.NewGuid();
            var castId = Guid.NewGuid();
            var effId = Guid.NewGuid();
            var dispelInstId = Guid.NewGuid();

            var rounds = new List<RoundRow>();
            var participants = new List<RoundParticipantRow>();
            for (var i = 0; i <= elapsed; i++)
            {
                var rid = Guid.NewGuid();
                var status = i < elapsed ? "resolved" : "closed";
                var ts = T0.AddMinutes(i * 10);
                rounds.Add(MakeRound(rid, roomId, status, ts,
                    brewerId: status == "resolved" ? "p0" : null,
                    cupsMade: status == "resolved" ? 2 : null,
                    closedAt: ts,
                    resolvedAt: status == "resolved" ? ts : null));
                participants.Add(new RoundParticipantRow(rid, "p0", ts, null));
            }

            var casts = new List<SpellCastRow>
            {
                MakeCast(castId, rounds[0].Id, instId, "p0", "p0", "SELF", "flat_modifier",
                    JsonObj("""{"delta":-1}"""), JsonObj("{}"), 1, T0)
            };

            if (dispelled)
            {
                casts.Add(MakeCast(Guid.NewGuid(), rounds[^1].Id, dispelInstId, "p1", "p0", "TARGET", "dispel",
                    JsonDocument.Parse($$"""{"ended_effect_id":"{{effId}}"}""").RootElement.Clone(),
                    JsonObj("{}"), 2, T0.AddMinutes(elapsed * 10)));
            }

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = rounds,
                RoundParticipants = participants,
                SpellCards = [MakeCard(cardId, "Caffeine Crash", "A", "SELF")],
                DeckInstances =
                [
                    new DeckInstanceRow(instId, cardId, "discarded", null),
                    new DeckInstanceRow(dispelInstId, cardId, "discarded", null),
                ],
                SpellCasts = casts,
                ActiveEffects =
                [
                    new ActiveEffectRow(effId, roomId, "p0", "p0", castId, cardId, "flat_modifier", JsonObj("""{"delta":-1}"""), duration, T0, false, null)
                ],
            };

            var live = ActiveEffects.AsOf(snap, roomId, rounds[^1].Id);
            var expectedRemaining = duration - elapsed;
            if (dispelled || expectedRemaining <= 0)
            {
                Assert.Empty(live);
            }
            else
            {
                Assert.Single(live);
                Assert.Equal(expectedRemaining, live[0].RoundsRemaining);
            }
        });
    }

    /// <summary>
    /// #427 (fcbca046a): Phase 5 Tier 2 honours Phase 1 redirects on tea_maker_override casts,
    /// so a redirected PG Tipped names its caster rather than forcing the original target.
    /// </summary>
    [Fact]
    public void Prop_427_Redirected_tea_maker_override_targets_caster()
    {
        var gen = Gen.Select(
            Gen.Int[2, 19],
            Gen.Int[2, 19]);

        gen.Where(t => t.Item1 != t.Item2).Sample((r0, r1) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var cardOverride = Guid.NewGuid();
            var cardRedirect = Guid.NewGuid();
            var instOverride = Guid.NewGuid();
            var instRedirect = Guid.NewGuid();
            var winId = Guid.NewGuid();
            var castOverrideId = Guid.NewGuid();

            var casts = new List<SpellCastRow>
            {
                MakeCast(castOverrideId, roundId, instOverride, "p0", "p1", "OPPONENT",
                    "tea_maker_override", JsonObj("""{"mode":"chosen"}"""), JsonObj("{}"), 1, T0),
                MakeCast(Guid.NewGuid(), roundId, instRedirect, "p1", "p0", "CARD",
                    "redirect", JsonObj("{}"), JsonObj("{}"), 2, T0.AddSeconds(1),
                    parentCastId: castOverrideId, reactionWindowId: winId),
            };

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [MakeRound(roundId, roomId, "closed", T0, closedAt: T0)],
                RoundParticipants =
                [
                    new RoundParticipantRow(roundId, "p0", T0, null),
                    new RoundParticipantRow(roundId, "p1", T0, null),
                ],
                Rolls =
                [
                    new RollRow(roundId, "p0", 0, r0, "manual", 0, T0, null, false, 0),
                    new RollRow(roundId, "p1", 0, r1, "manual", 0, T0, null, false, 0),
                ],
                ReactionWindows = [new ReactionWindowRow(winId, roundId, 0, "closed", 1, T0, T0)],
                SpellCards =
                [
                    MakeCard(cardOverride, "Tea-Maker Override", "A", "OPPONENT", "rare"),
                    MakeCard(cardRedirect, "Redirect", "R", "CARD", "rare"),
                ],
                DeckInstances =
                [
                    new DeckInstanceRow(instOverride, cardOverride, "discarded", null),
                    new DeckInstanceRow(instRedirect, cardRedirect, "discarded", null),
                ],
                SpellCasts = casts,
            };

            var res = Evaluator.Evaluate(snap, roundId, new NoDiceRoller());
            Assert.Equal("brewer", res.Outcome);
            Assert.Equal("p0", res.BrewerId);
        });
    }
}
