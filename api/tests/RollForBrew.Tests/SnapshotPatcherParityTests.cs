using System.Text.Encodings.Web;
using System.Text.Json;
using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using RollForBrew.Tests.Harness;
using Xunit;

namespace RollForBrew.Tests;

/// <summary>
/// Verifies that <see cref="SnapshotPatcher.Apply"/> produces the same <see cref="RoundSnapshot"/>
/// state as persisting those <see cref="Write"/>s via <see cref="WritePersister.Apply"/> and
/// reloading via <see cref="RoundSnapshotLoader.Load"/>.
/// </summary>
public sealed class SnapshotPatcherParityTests
{
    private static readonly Guid Room = Guid.Parse("70000000-0000-4000-8000-000000000001");
    private static readonly Guid Round = Guid.Parse("70000000-0000-4000-8000-000000000002");

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly JsonSerializerOptions RelaxedJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string? CanonicalJson(JsonElement? el)
    {
        if (el is null) return null;
        return Canonicalize(el.Value);

        static string Canonicalize(JsonElement node) => node.ValueKind switch
        {
            JsonValueKind.Object => "{" + string.Join(",",
                node.EnumerateObject()
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => $"{JsonSerializer.Serialize(p.Name, RelaxedJson)}:{Canonicalize(p.Value)}")) + "}",
            JsonValueKind.Array => "[" + string.Join(",", node.EnumerateArray().Select(Canonicalize)) + "]",
            JsonValueKind.String => JsonSerializer.Serialize(node.GetString(), RelaxedJson),
            _ => node.GetRawText(),
        };
    }

    private static async Task<TestDatabase> Seed()
    {
        var db = await TestPostgres.CreateDatabase();
        await db.Execute($$"""
            insert into public.players (id, email, display_name)
            values ('p-a', 'a@test.local', 'Alice'), ('p-b', 'b@test.local', 'Bob'), ('p-c', 'c@test.local', 'Charlie');
            insert into public.rooms (id, date) values ('{{Room}}', '2026-10-08');
            insert into public.room_players (room_id, player_id, modifier)
            values ('{{Room}}', 'p-a', 2), ('{{Room}}', 'p-b', 4), ('{{Room}}', 'p-c', 0);
            insert into public.rounds (id, room_id, started_by, status, current_layer) values ('{{Round}}', '{{Room}}', 'p-a', 'closed', 0);
            insert into public.round_participants (round_id, player_id) values ('{{Round}}', 'p-a'), ('{{Round}}', 'p-b');
            insert into public.round_layer_participants (round_id, layer, player_id) values ('{{Round}}', 0, 'p-a'), ('{{Round}}', 0, 'p-b');
            """);
        return db;
    }

    private static async Task AssertParity(
        TestDatabase db,
        IReadOnlyList<Write> writes,
        Action<RoundSnapshot, RoundSnapshot> assert)
    {
        await using var conn = new NpgsqlConnection(db.AdminConnectionString);
        await conn.OpenAsync();

        await using var readInitialTx = await conn.BeginTransactionAsync();
        var initial = await new StoreSession(conn, readInitialTx, new Caller("p-a", null)).Load(Room, CancellationToken.None);
        await readInitialTx.CommitAsync();

        await using var writeTx = await conn.BeginTransactionAsync();
        var writeSession = new StoreSession(conn, writeTx, new Caller("p-a", null));
        foreach (var w in writes)
            await WritePersister.Apply(writeSession, w, CancellationToken.None);
        await writeTx.CommitAsync();

        await using var readFinalTx = await conn.BeginTransactionAsync();
        var reloaded = await new StoreSession(conn, readFinalTx, new Caller("p-a", null)).Load(Room, CancellationToken.None);
        var patched = SnapshotPatcher.Apply(initial, writes);

        assert(reloaded, patched);
    }

    [Fact]
    public async Task RoomPlayerModifier_writes_match_between_patcher_and_persister()
    {
        var db = await Seed();
        var writes = new Write[]
        {
            new SetRoomPlayerModifier(Room, "p-a", 7),
            new IncrementRoomPlayerModifier(Room, "p-b", 3),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.RoomPlayers.Select(p => (p.PlayerId, p.Modifier)).OrderBy(x => x),
                patched.RoomPlayers.Select(p => (p.PlayerId, p.Modifier)).OrderBy(x => x));
        });
    }

    [Fact]
    public async Task RoundParticipant_and_TieLayer_writes_match_between_patcher_and_persister()
    {
        var db = await Seed();
        var writes = new Write[]
        {
            new InsertRoundParticipant(Round, "p-c"),
            new DeleteRoundParticipant(Round, "p-b"),
            new AdvanceTieLayer(Round, ["p-a", "p-c"]),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.RoundParticipants.Select(p => p.PlayerId).OrderBy(x => x),
                patched.RoundParticipants.Select(p => p.PlayerId).OrderBy(x => x));
            Assert.Equal(
                reloaded.Rounds.Single(r => r.Id == Round).CurrentLayer,
                patched.Rounds.Single(r => r.Id == Round).CurrentLayer);
            Assert.Equal(
                reloaded.RoundLayerParticipants.Where(p => p.Layer == 1).Select(p => p.PlayerId).OrderBy(x => x),
                patched.RoundLayerParticipants.Where(p => p.Layer == 1).Select(p => p.PlayerId).OrderBy(x => x));
        });
    }

    [Fact]
    public async Task ForfeitCompelledCard_matches_for_normal_and_test_copy_instances()
    {
        var db = await Seed();
        var normalCard = Guid.Parse("70000000-0000-4000-8000-000000000010");
        var testCard = Guid.Parse("70000000-0000-4000-8000-000000000011");
        var compelCard = Guid.Parse("70000000-0000-4000-8000-000000000012");
        var normalInst = Guid.Parse("70000000-0000-4000-8000-000000000020");
        var testInst = Guid.Parse("70000000-0000-4000-8000-000000000021");
        var compelInst = Guid.Parse("70000000-0000-4000-8000-000000000022");
        var compelCast = Guid.Parse("70000000-0000-4000-8000-000000000030");
        var normalForfeitCast = Guid.Parse("70000000-0000-4000-8000-000000000031");
        var testForfeitCast = Guid.Parse("70000000-0000-4000-8000-000000000032");

        await db.Execute($$"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
            values ('{{normalCard}}', 'Parity Normal Card', 'A', 'OPPONENT', 'common', ''),
                   ('{{testCard}}', 'Parity Test Copy Card', 'R', 'CARD', 'common', ''),
                   ('{{compelCard}}', 'Parity Compel Card', 'A', 'TABLE', 'epic', '');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            values ('{{normalInst}}', '{{normalCard}}', 'held', 'p-a', false),
                   ('{{testInst}}', '{{testCard}}', 'held', 'p-b', true),
                   ('{{compelInst}}', '{{compelCard}}', 'in_deck', null, false);
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params)
            values ('{{compelCast}}', '{{Round}}', 'p-a', '{{compelInst}}', 'compel_cast', '{}'::jsonb);
            """);

        var writes = new Write[]
        {
            new ForfeitCompelledCard(normalForfeitCast, Round, "p-a", normalInst, "A", compelCast, "stall"),
            new ForfeitCompelledCard(testForfeitCast, Round, "p-b", testInst, "R", compelCast, "no_legal_target"),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            foreach (var (instId, expectedLoc) in new[] { (normalInst, "in_deck"), (testInst, "test_spent") })
            {
                var rInst = reloaded.DeckInstances.Single(d => d.Id == instId);
                var pInst = patched.DeckInstances.Single(d => d.Id == instId);
                Assert.Equal(expectedLoc, rInst.Location);
                Assert.Equal(rInst, pInst);
            }

            Assert.Contains(normalCard, reloaded.InDeck);
            Assert.Contains(normalCard, patched.InDeck);
            Assert.DoesNotContain(testCard, reloaded.InDeck);
            Assert.DoesNotContain(testCard, patched.InDeck);

            foreach (var castId in new[] { normalForfeitCast, testForfeitCast })
            {
                var rCast = reloaded.SpellCasts.Single(c => c.Id == castId);
                var pCast = patched.SpellCasts.Single(c => c.Id == castId);
                Assert.Equal(
                    (rCast.RoundId, rCast.CasterId, rCast.CardInstanceId, rCast.TargetPlayerId, rCast.TargetPending,
                     rCast.EffectKind, CanonicalJson(rCast.EffectParams), rCast.Negated, CanonicalJson(rCast.CastInputs), rCast.Generation),
                    (pCast.RoundId, pCast.CasterId, pCast.CardInstanceId, pCast.TargetPlayerId, pCast.TargetPending,
                     pCast.EffectKind, CanonicalJson(pCast.EffectParams), pCast.Negated, CanonicalJson(pCast.CastInputs), pCast.Generation));
            }
        });
    }

    [Fact]
    public async Task ReturnCardToDeck_matches_for_normal_and_test_copy_instances()
    {
        var db = await Seed();
        var normalCard = Guid.Parse("70000000-0000-4000-8000-000000000040");
        var testCard = Guid.Parse("70000000-0000-4000-8000-000000000041");
        var normalInst = Guid.Parse("70000000-0000-4000-8000-000000000050");
        var testInst = Guid.Parse("70000000-0000-4000-8000-000000000051");
        var normalCast = Guid.Parse("70000000-0000-4000-8000-000000000060");
        var testCast = Guid.Parse("70000000-0000-4000-8000-000000000061");

        // Reference both instances from casts so RoundSnapshotLoader keeps them in DeckInstances after release.
        await db.Execute($$"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
            values ('{{normalCard}}', 'Return Normal Card', 'A', 'OPPONENT', 'common', ''),
                   ('{{testCard}}', 'Return Test Copy Card', 'A', 'OPPONENT', 'common', '');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            values ('{{normalInst}}', '{{normalCard}}', 'held', 'p-a', false),
                   ('{{testInst}}', '{{testCard}}', 'held', 'p-b', true);
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params)
            values ('{{normalCast}}', '{{Round}}', 'p-a', '{{normalInst}}', 'flat_modifier', '{}'::jsonb),
                   ('{{testCast}}', '{{Round}}', 'p-b', '{{testInst}}', 'flat_modifier', '{}'::jsonb);
            """);

        var writes = new Write[]
        {
            new ReturnCardToDeck(normalInst),
            new ReturnCardToDeck(testInst),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            foreach (var (instId, expectedLoc) in new[] { (normalInst, "in_deck"), (testInst, "test_spent") })
            {
                var rInst = reloaded.DeckInstances.Single(d => d.Id == instId);
                var pInst = patched.DeckInstances.Single(d => d.Id == instId);
                Assert.Equal(expectedLoc, rInst.Location);
                Assert.Null(rInst.HeldByPlayer);
                Assert.Equal(rInst, pInst);
            }

            Assert.Contains(normalCard, reloaded.InDeck);
            Assert.Contains(normalCard, patched.InDeck);
            Assert.DoesNotContain(testCard, reloaded.InDeck);
            Assert.DoesNotContain(testCard, patched.InDeck);
        });
    }

    [Fact]
    public async Task InsertSpellCast_and_UpdateCastFlags_match_including_SeizedKept()
    {
        var db = await Seed();
        var card = Guid.Parse("70000000-0000-4000-8000-000000000070");
        var inst1 = Guid.Parse("70000000-0000-4000-8000-000000000071");
        var inst2 = Guid.Parse("70000000-0000-4000-8000-000000000072");
        var inst3 = Guid.Parse("70000000-0000-4000-8000-000000000073");
        var existingCast = Guid.Parse("70000000-0000-4000-8000-000000000080");
        var insertedSeizeCast = Guid.Parse("70000000-0000-4000-8000-000000000081");
        var insertedCopyCast = Guid.Parse("70000000-0000-4000-8000-000000000082");
        var castAt = new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

        await db.Execute($$"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
            values ('{{card}}', 'Cast Flags Parity Card', 'A', 'OPPONENT', 'common', '');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            values ('{{inst1}}', '{{card}}', 'in_deck', null, false),
                   ('{{inst2}}', '{{card}}', 'in_deck', null, false),
                   ('{{inst3}}', '{{card}}', 'in_deck', null, false);
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params, target_role, cast_inputs)
            values ('{{existingCast}}', '{{Round}}', 'p-a', '{{inst1}}', 'p-b', true, 'flat_modifier', '{"delta": 2}'::jsonb, 'TARGET', '{"seed": 1}'::jsonb);
            """);

        var seizeRow = new SpellCastRow(
            insertedSeizeCast, Round, "p-b", inst2, "p-a", false, "redirect",
            J("""{"keep": true}"""), existingCast, castAt, null, false, 0, "TARGET",
            null, null, null, null, 0, existingCast);
        var copyRow = new SpellCastRow(
            insertedCopyCast, Round, "p-a", inst3, "p-b", false, "flat_modifier",
            J("""{"delta": 2}"""), null, castAt.AddSeconds(1), null, false, 0, "CASTER",
            J("""{"origin": "copy"}"""), null, null, existingCast, 0, null);

        var writes = new Write[]
        {
            new InsertSpellCast(seizeRow),
            new InsertSpellCast(copyRow),
            new UpdateCastFlags(new CastFlags(
                existingCast,
                Negated: true,
                RedirectedToCastId: insertedCopyCast,
                SeizedByCastId: insertedSeizeCast,
                CopiedCastId: insertedCopyCast,
                TargetPlayerId: "p-a",
                TargetRole: "CASTER",
                TargetPending: false,
                SeizedKept: true)),
            new UpdateCastFlags(new CastFlags(
                insertedSeizeCast,
                Negated: false,
                RedirectedToCastId: null,
                SeizedByCastId: null,
                CopiedCastId: null,
                TargetPlayerId: "p-b",
                TargetRole: "TARGET",
                TargetPending: false,
                SeizedKept: true)),
            new UpdateCastFlags(new CastFlags(
                insertedCopyCast,
                Negated: true,
                RedirectedToCastId: null,
                SeizedByCastId: null,
                CopiedCastId: existingCast,
                TargetPlayerId: "p-b",
                TargetRole: "CASTER",
                TargetPending: false,
                SeizedKept: false)),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.SpellCasts.OrderBy(c => c.Seq).Select(c => c.Id),
                patched.SpellCasts.OrderBy(c => c.Seq).Select(c => c.Id));

            foreach (var castId in new[] { existingCast, insertedSeizeCast, insertedCopyCast })
            {
                var r = reloaded.SpellCasts.Single(c => c.Id == castId);
                var p = patched.SpellCasts.Single(c => c.Id == castId);
                Assert.Equal(
                    (r.RoundId, r.CasterId, r.CardInstanceId, r.TargetPlayerId, r.TargetPending, r.EffectKind,
                     CanonicalJson(r.EffectParams), r.ParentCastId, r.ReactionWindowId, r.Negated, r.TargetRole,
                     CanonicalJson(r.CastInputs), r.RedirectedToCastId, r.SeizedByCastId, r.CopiedCastId, r.Generation, r.SourceCastId),
                    (p.RoundId, p.CasterId, p.CardInstanceId, p.TargetPlayerId, p.TargetPending, p.EffectKind,
                     CanonicalJson(p.EffectParams), p.ParentCastId, p.ReactionWindowId, p.Negated, p.TargetRole,
                     CanonicalJson(p.CastInputs), p.RedirectedToCastId, p.SeizedByCastId, p.CopiedCastId, p.Generation, p.SourceCastId));
            }

            Assert.True(reloaded.SpellCasts.Single(c => c.Id == existingCast).CastInputs!.Value.GetProperty("seized_kept").GetBoolean());
            Assert.True(reloaded.SpellCasts.Single(c => c.Id == insertedSeizeCast).CastInputs!.Value.GetProperty("seized_kept").GetBoolean());
            Assert.False(reloaded.SpellCasts.Single(c => c.Id == insertedCopyCast).CastInputs!.Value.TryGetProperty("seized_kept", out _));
        });
    }

    [Fact]
    public async Task InsertActiveEffect_and_LandCardInstance_match_between_patcher_and_persister()
    {
        var db = await Seed();
        var card = Guid.Parse("70000000-0000-4000-8000-000000000090");
        var instInDeck = Guid.Parse("70000000-0000-4000-8000-000000000091");
        var instHeld = Guid.Parse("70000000-0000-4000-8000-000000000092");
        var srcCast1 = Guid.Parse("70000000-0000-4000-8000-000000000093");
        var srcCast2 = Guid.Parse("70000000-0000-4000-8000-000000000094");

        // Reference instInDeck from srcCast1 so RoundSnapshotLoader includes it in initial.DeckInstances.
        await db.Execute($$"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
            values ('{{card}}', 'Effect And Land Card', 'A', 'OPPONENT', 'common', '');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            values ('{{instInDeck}}', '{{card}}', 'in_deck', null, false),
                   ('{{instHeld}}', '{{card}}', 'held', 'p-a', false);
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params)
            values ('{{srcCast1}}', '{{Round}}', 'p-a', '{{instInDeck}}', 'flat_modifier', '{}'::jsonb),
                   ('{{srcCast2}}', '{{Round}}', 'p-b', '{{instHeld}}', 'brewer_immunity', '{}'::jsonb);
            """);

        var writes = new Write[]
        {
            new InsertActiveEffect(Room, "p-b", "p-a", srcCast1, card, "flat_modifier", """{"delta": -2, "persist": true}""", 3, IsUndispellable: false),
            new InsertActiveEffect(Room, "p-a", "p-b", srcCast2, card, "brewer_immunity", """{"mode": "earl", "persist": true}""", null, IsUndispellable: true),
            new LandCardInstance(instInDeck, "held", "p-b"),
            new LandCardInstance(instHeld, "pending_swap", "p-a"),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.ActiveEffects
                    .Select(e => (e.RoomId, e.TargetPlayerId, e.CasterId, e.SourceCastId, e.CardId, e.EffectKind,
                        CanonicalJson(e.EffectParams), e.RoundsRemaining, e.IsUndispellable, e.EndedInRoundId))
                    .OrderBy(x => x.SourceCastId),
                patched.ActiveEffects
                    .Select(e => (e.RoomId, e.TargetPlayerId, e.CasterId, e.SourceCastId, e.CardId, e.EffectKind,
                        CanonicalJson(e.EffectParams), e.RoundsRemaining, e.IsUndispellable, e.EndedInRoundId))
                    .OrderBy(x => x.SourceCastId));

            foreach (var instId in new[] { instInDeck, instHeld })
            {
                Assert.Equal(
                    reloaded.DeckInstances.Single(d => d.Id == instId),
                    patched.DeckInstances.Single(d => d.Id == instId));
            }
        });
    }

    [Fact]
    public async Task AppendScrappedGeneration_matches_between_patcher_and_persister()
    {
        var db = await Seed();
        var resolvedAt = new DateTimeOffset(2026, 10, 8, 12, 34, 56, TimeSpan.Zero);
        var priorScrapped = """[{"generation": 0, "brewer_id": "p-a", "cups_made": 2, "brewer_modifier_gain": 2, "resolved_at": "2026-10-08T12:00:00+00:00", "resolution_trace": [], "players": null, "rolls": [], "layer_participants": []}]""";

        await db.Execute($$"""
            update public.rounds
               set status = 'resolved',
                   replay_generation = 1,
                   brewer_id = 'p-b',
                   cups_made = 3,
                   brewer_modifier_gain = 4,
                   resolved_at = '{{resolvedAt:O}}',
                   scrapped_generations = '{{priorScrapped}}'::jsonb
             where id = '{{Round}}';
            insert into public.round_layer_participants (round_id, layer, player_id)
            values ('{{Round}}', 1, 'p-b'), ('{{Round}}', 1, 'p-a');
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot, discarded_value, entered_by_admin)
            values ('{{Round}}', 'p-b', 1, 7, 'in_app', 4, null, false),
                   ('{{Round}}', 'p-a', 0, 12, 'manual', 2, 18, true),
                   ('{{Round}}', 'p-b', 0, 5, 'in_app', 4, null, false);
            """);

        var traceJson = """[{"index": 0, "display_kind": "modifier", "outcome": "applied"}]""";
        var summaryJson = """[{"player_id": "p-a", "roll": 12, "total": 14}, {"player_id": "p-b", "roll": 5, "total": 9}]""";
        var writes = new Write[]
        {
            new SetRoundTraceAndSummary(Round, traceJson, summaryJson),
            new AppendScrappedGeneration(Round),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            var rScrapped = reloaded.Rounds.Single(r => r.Id == Round).ScrappedGenerations;
            var pScrapped = patched.Rounds.Single(r => r.Id == Round).ScrappedGenerations;

            Assert.NotNull(rScrapped);
            Assert.NotNull(pScrapped);
            Assert.Equal(2, rScrapped!.Value.GetArrayLength());
            Assert.Equal(CanonicalJson(rScrapped), CanonicalJson(pScrapped));
        });
    }

    [Fact]
    public async Task AppendScrappedGeneration_standalone_defaults_trace_and_players_and_matches_persister()
    {
        var db = await Seed();
        var resolvedAt = new DateTimeOffset(2026, 10, 8, 14, 0, 0, TimeSpan.Zero);

        await db.Execute($$"""
            update public.rounds
               set status = 'resolved',
                   replay_generation = 0,
                   brewer_id = 'p-a',
                   cups_made = 2,
                   brewer_modifier_gain = 2,
                   resolved_at = '{{resolvedAt:O}}'
             where id = '{{Round}}';
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot, discarded_value, entered_by_admin)
            values ('{{Round}}', 'p-a', 0, 3, 'in_app', 2, null, false),
                   ('{{Round}}', 'p-b', 0, 15, 'in_app', 4, null, false);
            """);

        var writes = new Write[] { new AppendScrappedGeneration(Round) };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            var rScrapped = reloaded.Rounds.Single(r => r.Id == Round).ScrappedGenerations;
            var pScrapped = patched.Rounds.Single(r => r.Id == Round).ScrappedGenerations;

            Assert.NotNull(rScrapped);
            Assert.NotNull(pScrapped);
            Assert.Equal(1, rScrapped!.Value.GetArrayLength());
            Assert.Equal(CanonicalJson(rScrapped), CanonicalJson(pScrapped));
        });
    }
}
