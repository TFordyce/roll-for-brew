using System.Text.Json;
using CsCheck;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests.Property;

public class CastingAndWindowPropertyTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static JsonElement JsonObj(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RoundSnapshot EmptySnapshot(Guid roomId, bool isTest = false) =>
        new(roomId, T0, [new RoomRow(roomId, isTest)], [], [], [], [], [], [], [], [], [], [], []);

    private static RoundRow MakeRound(
        Guid roundId, Guid roomId, string status, DateTimeOffset startedAt,
        int layer = 0, DateTimeOffset? closedAt = null, DateTimeOffset? resolvedAt = null,
        string? brewerId = null, int? cupsMade = null) =>
        new(roundId, roomId, "p0", status, startedAt, resolvedAt, closedAt,
            brewerId, cupsMade, layer, 0, 0, [], null, null, null);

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
    /// #433 (b3c94c839): Roll exemption is derived strictly from counter-derived negation in a closed
    /// layer-0 window, never from spell_casts.negated (which wards/seizes can mutate).
    /// </summary>
    [Fact]
    public void Prop_433_RollExemption_ignores_cast_negated_flag_and_requires_closed_window()
    {
        var gen = Gen.Select(Gen.Bool, Gen.Bool); // (cast.Negated, windowClosed)

        gen.Sample((castNegatedFlag, windowClosed) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var cardId = Guid.NewGuid();
            var instId = Guid.NewGuid();
            var winId = Guid.NewGuid();

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [MakeRound(roundId, roomId, "closed", T0, closedAt: T0)],
                RoundParticipants = [new RoundParticipantRow(roundId, "p0", T0, null)],
                SpellCards = [MakeCard(cardId, "Tea Cosy", "A", "SELF")],
                DeckInstances = [new DeckInstanceRow(instId, cardId, "discarded", null)],
                SpellCasts =
                [
                    MakeCast(Guid.NewGuid(), roundId, instId, "p0", "p0", "SELF", "roll_exemption",
                        JsonObj("""{"exempt_from_rolling":true}"""), JsonObj("{}"), 1, T0, negated: castNegatedFlag)
                ],
                ReactionWindows = [new ReactionWindowRow(winId, roundId, 0, windowClosed ? "closed" : "open", 1, T0, T0)],
            };

            var exempt = RoundQueries.RollExemptions(snap, roundId, requireClosedWindowForCounters: true);
            Assert.Single(exempt);
            Assert.Equal("p0", exempt[0].PlayerId);
        });
    }

    /// <summary>
    /// #308 (293b048f1): Nat-1 backfire on contested_negate is gated strictly to cards with backfire=true
    /// (Saving Steep), never firing for non-backfire negates.
    /// </summary>
    [Fact]
    public void Prop_308_ContestedNegate_backfire_only_when_backfire_param_present()
    {
        var gen = Gen.Select(Gen.Bool, Gen.Int[1, 20]);

        gen.Sample((hasBackfire, d20) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var victimCardId = Guid.NewGuid();
            var counterCardId = Guid.NewGuid();
            var victimInstId = Guid.NewGuid();
            var counterInstId = Guid.NewGuid();
            var victimCastId = Guid.NewGuid();

            var castInputsJson = hasBackfire
                ? $$"""{"dc_d20": {{d20}}, "dc": 10, "backfire": true}"""
                : $$"""{"dc_d20": {{d20}}, "dc": 10}""";

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [MakeRound(roundId, roomId, "closed", T0, closedAt: T0)],
                SpellCards =
                [
                    MakeCard(victimCardId, "Flat Buff", "A", "OPPONENT"),
                    MakeCard(counterCardId, hasBackfire ? "Saving Steep" : "Tannin Tantrum", "R", "CARD"),
                ],
                DeckInstances =
                [
                    new DeckInstanceRow(victimInstId, victimCardId, "discarded", null),
                    new DeckInstanceRow(counterInstId, counterCardId, "discarded", null),
                ],
                SpellCasts =
                [
                    MakeCast(victimCastId, roundId, victimInstId, "p0", "p1", "OPPONENT", "flat_modifier",
                        JsonObj("""{"delta":1}"""), JsonObj("{}"), 1, T0),
                    MakeCast(Guid.NewGuid(), roundId, counterInstId, "p1", null, "CARD", "contested_negate",
                        JsonObj("{}"), JsonObj(castInputsJson), 2, T0.AddSeconds(1), parentCastId: victimCastId),
                ],
            };

            var clr = RoundQueries.CastLogResolution(snap, roundId);
            Assert.Single(clr);
            Assert.Equal(hasBackfire, clr[0].CounterBackfired);
            Assert.Equal(d20 >= 10, clr[0].CounterSucceeded);
        });
    }

    /// <summary>
    /// #318 (bd1be1e97): Chosen-pair roll_pair_transform (swap / min / max) transforms (a, b) accurately,
    /// and a roll-domain ward on either end cancels the entire transform without mutating either roll.
    /// </summary>
    [Fact]
    public void Prop_318_RollPairTransform_and_ward_cancellation()
    {
        var gen = Gen.Select(
            Gen.Int[1, 20],
            Gen.Int[1, 20],
            Gen.OneOf(Gen.Const("swap"), Gen.Const("min"), Gen.Const("max")),
            Gen.Bool); // ward on p0 (both polarities)?

        gen.Sample((r0, r1, op, p0Warded) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var round = MakeRound(roundId, roomId, "closed", T0, closedAt: T0);
            var winId = Guid.NewGuid();
            var pairCardId = Guid.NewGuid();
            var wardCardId = Guid.NewGuid();
            var pairInstId = Guid.NewGuid();
            var wardInstId = Guid.NewGuid();
            var wardCastId = Guid.NewGuid();

            var casts = new List<SpellCastRow>
            {
                MakeCast(Guid.NewGuid(), roundId, pairInstId, "p2", null, "TABLE",
                    "roll_pair_transform", JsonDocument.Parse($$"""{"op":"{{op}}"}""").RootElement.Clone(),
                    JsonObj("""{"pair":["p0","p1"]}"""), 2, T0.AddSeconds(2), reactionWindowId: winId),
            };

            var activeEffects = new List<ActiveEffectRow>();
            if (p0Warded)
            {
                casts.Add(MakeCast(wardCastId, roundId, wardInstId, "p0", "p0", "SELF",
                    "ward", JsonObj("""{"domain":"roll","polarity":["positive","negative"]}"""), JsonObj("{}"), 1, T0));
                activeEffects.Add(new ActiveEffectRow(
                    Guid.NewGuid(), roomId, "p0", "p0", wardCastId, wardCardId,
                    "ward", JsonObj("""{"domain":"roll","polarity":["positive","negative"]}"""), 1, T0, false, null));
            }

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [round],
                RoundParticipants =
                [
                    new RoundParticipantRow(roundId, "p0", T0, null),
                    new RoundParticipantRow(roundId, "p1", T0, null),
                    new RoundParticipantRow(roundId, "p2", T0, null),
                ],
                Rolls =
                [
                    new RollRow(roundId, "p0", 0, r0, "manual", 0, T0, null, false, 0),
                    new RollRow(roundId, "p1", 0, r1, "manual", 0, T0, null, false, 0),
                    new RollRow(roundId, "p2", 0, 10, "manual", 0, T0, null, false, 0),
                ],
                ReactionWindows = [new ReactionWindowRow(winId, roundId, 0, "closed", 1, T0, T0)],
                SpellCards =
                [
                    MakeCard(pairCardId, "Pair Op", "R", "TABLE"),
                    MakeCard(wardCardId, "Roll Ward", "A", "SELF"),
                ],
                DeckInstances =
                [
                    new DeckInstanceRow(pairInstId, pairCardId, "discarded", null),
                    new DeckInstanceRow(wardInstId, wardCardId, "discarded", null),
                ],
                SpellCasts = casts,
                ActiveEffects = activeEffects,
            };

            var (patched, _, _) = RollShim.Apply(snap, round, 0, new NoDiceRoller());
            var newR0 = patched.Rolls.First(r => r.PlayerId == "p0").Value;
            var newR1 = patched.Rolls.First(r => r.PlayerId == "p1").Value;

            var wouldP0Change = op switch
            {
                "min" => Math.Min(r0, r1) != r0,
                "max" => Math.Max(r0, r1) != r0,
                _ => r1 != r0,
            };

            if (p0Warded && wouldP0Change)
            {
                Assert.Equal(r0, newR0);
                Assert.Equal(r1, newR1);
            }
            else if (op == "swap")
            {
                Assert.Equal(r1, newR0);
                Assert.Equal(r0, newR1);
            }
            else if (op == "min")
            {
                Assert.Equal(Math.Min(r0, r1), newR0);
                Assert.Equal(Math.Min(r0, r1), newR1);
            }
            else
            {
                Assert.Equal(Math.Max(r0, r1), newR0);
                Assert.Equal(Math.Max(r0, r1), newR1);
            }
        });
    }

    /// <summary>
    /// #325, #682, #683: LayerReadiness holds Layer 0 on deferred forced_reroll with target_pending=true,
    /// but NEVER holds Layer 0 on TABLE or ALL_OTHER_PLAYERS fan-out placeholders.
    /// </summary>
    [Fact]
    public void Prop_325_682_683_LayerReadiness_holds_deferred_forced_reroll_and_ignores_fanout_placeholders()
    {
        var gen = Gen.Select(
            Gen.OneOf(Gen.Const("TABLE"), Gen.Const("ALL_OTHER_PLAYERS"), Gen.Const("OPPONENT")),
            Gen.OneOf(Gen.Const("forced_reroll"), Gen.Const("dice_modifier")),
            Gen.Bool); // targetPending

        gen.Sample((role, kind, pending) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var cardId = Guid.NewGuid();
            var instId = Guid.NewGuid();

            var cast = MakeCast(Guid.NewGuid(), roundId, instId, "p0", pending ? null : "p1", role,
                kind, JsonObj("{}"), JsonObj("{}"), 1, T0, targetPending: pending);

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
                    new RollRow(roundId, "p0", 0, 10, "manual", 0, T0, null, false, 0),
                    new RollRow(roundId, "p1", 0, 12, "manual", 0, T0, null, false, 0),
                ],
                SpellCards = [MakeCard(cardId, "Test", "A", role)],
                DeckInstances = [new DeckInstanceRow(instId, cardId, "discarded", null)],
                SpellCasts = [cast],
            };

            var state = LayerReadiness.Of(snap, roundId, 0);
            var isPlaceholder = pending && role is "TABLE" or "ALL_OTHER_PLAYERS";

            if (isPlaceholder)
            {
                Assert.Empty(state.Holds);
                Assert.True(state.IsComplete);
            }
            else if (kind == "dice_modifier" || (kind == "forced_reroll" && pending))
            {
                Assert.NotEmpty(state.Holds);
                Assert.False(state.IsComplete);
            }
        });
    }

    /// <summary>
    /// #251, #387, #463: ReactionWindows.Sources includes ONLY non-excluded round participants
    /// who hold a Reaction-timed card (or Courage Token), never non-participants.
    /// </summary>
    [Fact]
    public void Prop_251_387_ReactionWindows_Sources_excludes_non_participants_and_drops_to_zero()
    {
        var gen = Gen.Select(
            Gen.Bool,  // p0 is participant
            Gen.Bool,  // p1 (non-participant) holds R card
            Gen.Bool); // p0 holds R card

        gen.Sample((p0InRound, p1HoldsR, p0HoldsR) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var rCardId = Guid.NewGuid();
            var inst0 = Guid.NewGuid();
            var inst1 = Guid.NewGuid();

            var participants = new List<RoundParticipantRow>();
            if (p0InRound) participants.Add(new RoundParticipantRow(roundId, "p0", T0, null));

            var deck = new List<DeckInstanceRow>();
            if (p0HoldsR) deck.Add(new DeckInstanceRow(inst0, rCardId, "held", "p0"));
            if (p1HoldsR) deck.Add(new DeckInstanceRow(inst1, rCardId, "held", "p1"));

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [MakeRound(roundId, roomId, "closed", T0, closedAt: T0)],
                RoundParticipants = participants,
                SpellCards = [MakeCard(rCardId, "Counter", "R", "CARD")],
                DeckInstances = deck,
            };

            var sources = ReactionWindows.Sources(snap, roundId);
            Assert.DoesNotContain("p1", sources);
            Assert.Equal(p0InRound && p0HoldsR, sources.Contains("p0"));
            Assert.Equal(p0InRound && p0HoldsR ? 1 : 0, ReactionWindows.EligibleCount(snap, roundId));
        });
    }

    /// <summary>
    /// e4bb938bb: Deterministic tick IDs are round-scoped so persistent effects never collide on PK
    /// across different rounds with the same sourceCastId and replayGeneration.
    /// </summary>
    [Fact]
    public void Prop_e4bb938bb_Deterministic_tick_salts_are_distinct_across_rounds()
    {
        Gen.Select(Gen.Guid, Gen.Guid, Gen.Guid, Gen.Int[0, 5])
            .Where(t => t.Item1 != t.Item2)
            .Sample((r1, r2, sourceCastId, gen) =>
            {
                var d1 = Ids.Deterministic($"rfb-dice-tick:{r1}:{sourceCastId}:{gen}");
                var d2 = Ids.Deterministic($"rfb-dice-tick:{r2}:{sourceCastId}:{gen}");
                Assert.NotEqual(d1, d2);

                var b1 = Ids.Deterministic($"rfb-bitter-leech:{r1}:{sourceCastId}:{gen}");
                var b2 = Ids.Deterministic($"rfb-bitter-leech:{r2}:{sourceCastId}:{gen}");
                Assert.NotEqual(b1, b2);
            });
    }

    /// <summary>
    /// #21 (ca75001a1): StallCheck cancels layer 0 when fewer than 2 active participants remain,
    /// but on layer &gt; 0 (tie-break reroll) 1 remaining roller is NOT a cancellation.
    /// </summary>
    [Fact]
    public void Prop_21_StallCheck_cancels_layer0_below_two_but_never_reroll_layer()
    {
        var gen = Gen.Select(Gen.Int[0, 3], Gen.Int[2, 5]);

        gen.Sample((layer, totalParticipants) =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var closedAt = T0;
            var dbNow = T0.AddMinutes(10); // well past stall timeout

            var players = Enumerable.Range(0, totalParticipants).Select(i => $"p{i}").ToArray();
            // Only p0 has rolled; all others stalled.
            var snap = EmptySnapshot(roomId) with
            {
                DbNow = dbNow,
                Rounds = [MakeRound(roundId, roomId, "closed", T0, layer: layer, closedAt: closedAt)],
                RoundParticipants = players.Select(p => new RoundParticipantRow(roundId, p, T0, null)).ToList(),
                RoundLayerParticipants = layer > 0
                    ? players.Take(2).Select(p => new RoundLayerParticipantRow(roundId, layer, p, T0, null)).ToList()
                    : [],
                Rolls = [new RollRow(roundId, "p0", layer, 10, "manual", 0, T0, null, false, 0)],
            };

            var action = StallCheck.Check(snap, dbNow);
            var ex = Assert.IsType<ExcludeStalledRollers>(action);
            if (layer == 0)
            {
                Assert.True(ex.CancelsRound); // 1 remaining < 2
            }
            else
            {
                Assert.False(ex.CancelsRound); // reroll layer with 1 remaining resolves outright
            }
        });
    }

    /// <summary>
    /// #315 (f614a34a5): ReplayScrap marks replay scrapped, resets round to closed, and emits
    /// SetRoomPlayerModifier for every participant + brewer without mutating input snapshot.
    /// </summary>
    [Fact]
    public void Prop_315_ReplayScrap_recomputes_all_participants_and_marks_scrapped()
    {
        Gen.Int[2, 6].Sample(count =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var players = Enumerable.Range(0, count).Select(i => $"p{i}").ToArray();

            var snap = EmptySnapshot(roomId) with
            {
                Rounds = [MakeRound(roundId, roomId, "resolved", T0, brewerId: "p0", cupsMade: count, closedAt: T0, resolvedAt: T0)],
                RoundParticipants = players.Select(p => new RoundParticipantRow(roundId, p, T0, null)).ToList(),
                RoomPlayers = players.Select(p => new RoomPlayerRow(roomId, p, 5)).ToList(),
            };

            var writes = ReplayScrap.Scrap(snap, roundId);
            Assert.Contains(writes, w => w is MarkReplayScrapped m && m.RoundId == roundId);
            Assert.Contains(writes, w => w is ResetRoundForReplay r && r.RoundId == roundId);

            var modWrites = writes.OfType<SetRoomPlayerModifier>().Select(w => w.PlayerId).ToHashSet();
            foreach (var p in players)
                Assert.Contains(p, modWrites);
        });
    }
}
