using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Api.Draws;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// #672 parity: each write bridge's C# port against the SQL function it replaces. Every case seeds one
/// database, clones it twice, runs the SQL on one clone and the C# on the other, and compares every row
/// of the tables the bridges write. Ids and timestamps a run created are masked, because each engine mints
/// its own. This file goes with the SQL in the drop PR; the unit tests in <c>WriteBridgePortTests</c> and
/// the HTTP suites pin the same behaviour after that.
/// </summary>
public class WriteBridgesSqlParityTests
{
    private static readonly string[] Tables =
    [
        "rounds", "round_participants", "round_layer_participants", "rolls", "spell_casts", "spell_active_effects",
        "spell_deck_instances", "spell_draws", "pending_spell_draws", "spell_reaction_windows", "spell_reaction_passes",
        "brew_ratings", "room_players", "pending_round_replay",
    ];

    // ---- close: fan-out, persistence and the compelled set

    [Fact]
    public async Task Close_fans_out_placeholders_records_their_effects_and_fixes_the_compelled_set()
    {
        var w = await World.Create();
        var (a, b, c, d, e) = (await w.User("pa"), await w.User("pb"), await w.User("pc"), await w.User("pd"), await w.User("pe"));
        var room = await w.Room();
        var round = await w.Round(room, a, "open", minutesAgo: 10, a, b, c, d, e);
        await w.Db.Execute($"update public.round_participants set excluded_at = now() where round_id = '{round}' and player_id = '{d.PlayerId}'");

        // A common TABLE die that lasts two rounds: its fan-out rows leave active effects a Lesser Detox can end.
        var drizzle = await w.Card("Parity Drizzle", "TABLE", "common", duration: 2, ("TABLE", "dice_modifier", """{"dice": "1d1"}"""));
        await w.Cast(round, a, await w.Instance("Scalding Pour"), null, "flat_modifier", """{"delta": -3}""", role: "ALL_OTHER_PLAYERS", pending: true);
        await w.Cast(round, b, await w.Instance(drizzle), null, "dice_modifier", """{"dice": "1d1"}""", role: "TABLE", pending: true);
        await w.Cast(round, c, await w.Instance("Brewmageddon"), null, "compel_cast", "{}", role: "TABLE");
        await w.Instance("Greater Detox", "held", a);   // nothing rare or epic is live: forfeited
        await w.Instance("Lesser Detox", "held", b);    // legal only once the fan-out's common effects exist
        await w.Instance("Stir the Pot", "held", c);
        await w.Instance("Genie in the Teapot", "held", e);
        await w.Instance("Yorkshire Terror", "held", d); // excluded: not compelled

        await Compare(w,
            sql: "update public.rounds set status = 'closed', closed_at = now() where id = @round; select public._fan_out_table_placeholder_casts(@round, null); select public._fix_compelled_set(@round);",
            args: [("round", round)],
            cs: (store, ct) => Close(store, a, round, ct));
    }

    [Fact]
    public async Task The_compelled_set_forfeits_in_turn_so_an_earlier_forfeit_can_leave_a_later_card_with_no_target()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var round = await w.Round(room, a, "closed", minutesAgo: 10, a, b, c);
        await w.Cast(round, b, await w.Instance("Brewmageddon"), null, "compel_cast", "{}", role: "TABLE");
        await w.Instance("Greater Detox", "held", a);        // nothing rare or epic is live: forfeited, back to the deck
        await w.Instance("Genie in the Teapot", "held", b);  // nothing it could name: forfeited
        await w.Instance("Tea Heist", "held", c);            // then nobody else holds a card: forfeited too
        // No Action card Genie could name is left in the deck.
        await w.Db.Execute("update public.spell_deck_instances set location = 'benched' where location = 'in_deck'");

        await Compare(w, "select public._fix_compelled_set(@round)", [("round", round)],
            (store, ct) => Run(store, a, round, s => Compelled.FixSet(s, round), ct));
    }

    [Fact]
    public async Task Untargetable_compelled_reactions_are_forfeited_and_a_direct_forfeit_needs_an_owed_card()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var round = await w.Round(room, a, "closed", minutesAgo: 10, a, b, c);
        var tantrum = await w.Instance("Tannin Tantrum", "held", a); // CARD, and only A has cast: no target
        var sugars = await w.Instance("Six Sugars", "held", b);
        var heist = await w.Instance("Tea Heist", "held", c);
        await w.Cast(round, a, await w.Instance("Brewmageddon"), null, "compel_cast", "{}", role: "TABLE",
            inputs: $$"""{"compelled": [{"player_id": "{{a.PlayerId}}", "card_instance_id": "{{tantrum}}", "casting_time": "R"}, {"player_id": "{{b.PlayerId}}", "card_instance_id": "{{sugars}}", "casting_time": "R"}, {"player_id": "{{c.PlayerId}}", "card_instance_id": "{{heist}}", "casting_time": "A"}]}""");

        await Compare(w,
            sql: "select public._forfeit_untargetable_compelled_reactions(@round); select public._forfeit_compelled_card(@round, @c, 'excluded'); select public._forfeit_compelled_card(@round, @c, 'excluded');",
            args: [("round", round), ("c", c.PlayerId)],
            cs: async (store, ct) =>
            {
                await Run(store, a, round, s => Compelled.ForfeitUntargetableReactions(s, round), ct);
                await Run(store, a, round, s => Compelled.Forfeit(s, round, c.PlayerId, "excluded"), ct);
                await Run(store, a, round, s => Compelled.Forfeit(s, round, c.PlayerId, "excluded"), ct);
            });
    }

    // ---- record_active_effect_if_persistent

    [Fact]
    public async Task Persistence_records_durations_persist_rows_and_blocks_a_ward_an_earlier_ward_overlaps()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var earlierRoom = await w.Room(daysAgo: 2);
        var old = await w.Round(earlierRoom, a, "resolved", minutesAgo: 3000, a, b, c);
        var room = await w.Room();
        var prev = await w.Round(room, a, "resolved", minutesAgo: 60, a, b, c);
        var round = await w.Round(room, a, "open", minutesAgo: 10, a, b, c);

        // A Cast-Iron Kettle on A from the earlier room, still live here (Carried Effects, #475).
        var kettle = await w.Cast(old, a, await w.Instance("Cast-Iron Kettle"), a.PlayerId, "ward", """{"domain": ["modifier", "roll"], "polarity": ["negative"]}""", role: "CASTER");
        await w.Effect(earlierRoom, a, a, kettle, "Cast-Iron Kettle", "ward", """{"domain": ["modifier", "roll"], "polarity": ["negative"]}""", 5);
        // A Jinxed Biscuit on B from the previous round of this room.
        var jinx = await w.Cast(prev, a, await w.Instance("Jinxed Biscuit"), b.PlayerId, "ward", """{"domain": ["modifier", "roll"], "polarity": ["positive"]}""", role: "TARGET");
        await w.Effect(room, b, a, jinx, "Jinxed Biscuit", "ward", """{"domain": ["modifier", "roll"], "polarity": ["positive"]}""", 3);

        var calls = new List<(string Card, string Caster, string Target, string Kind, string Params)>
        {
            ("Bag for Life", a.PlayerId, a.PlayerId, "ward", """{"domain": ["modifier"], "polarity": ["positive", "negative"], "block_copy": true}"""),     // blocked by the carried Kettle
            ("Cast-Iron Kettle", b.PlayerId, b.PlayerId, "ward", """{"domain": ["modifier", "roll"], "polarity": ["negative"]}"""),                         // polarity misses the Jinx: recorded
            ("Eternal Steep", a.PlayerId, c.PlayerId, "ward", """{"domain": ["modifier"], "polarity": ["positive", "negative"], "block_earned_modifier": true}"""), // recorded
            ("Bag for Life", c.PlayerId, c.PlayerId, "ward", """{"domain": ["modifier"], "polarity": ["positive", "negative"], "block_copy": true}"""),     // same round, earlier seq: blocked
            ("Yorkshire Terror", a.PlayerId, b.PlayerId, "forced_reroll", "{}"),                                                                       // no duration: nothing
            ("Prophe-Tea", a.PlayerId, a.PlayerId, "advantage", """{"persist": true}"""),                                                               // unbounded
            ("The Last Cuppa", b.PlayerId, b.PlayerId, "brewer_immunity", """{"mode": "last_cuppa", "persist": true, "undispellable": true, "override_proof": true}"""),
            ("Bitter Leech", a.PlayerId, c.PlayerId, "persistent_modifier_transfer", """{"per_round_delta": 1, "direction": "caster_gains"}"""),         // three rounds
        };

        var sqlCalls = new List<string>();
        var csCalls = new List<Func<RoomStore, CancellationToken, Task>>();
        var args = new List<(string, object)> { ("round", round), ("room", room) };
        for (var i = 0; i < calls.Count; i++)
        {
            var (card, caster, target, kind, ep) = calls[i];
            var cardId = await w.CardId(card);
            var instance = await w.Instance(card);
            var castId = Guid.NewGuid();
            args.AddRange([($"cast{i}", castId), ($"card{i}", cardId), ($"inst{i}", instance), ($"caster{i}", caster), ($"target{i}", target), ($"kind{i}", kind), ($"ep{i}", ep)]);
            sqlCalls.Add($"""
                insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
                values (@cast{i}, @round, @caster{i}, @inst{i}, @target{i}, @kind{i}, @ep{i}::jsonb);
                select public.record_active_effect_if_persistent(@room, @caster{i}, @target{i}, @card{i}, @kind{i}, @ep{i}::jsonb, @cast{i});
                """);
            var row = new SpellCastRow(castId, round, caster, instance, target, false, kind, J(ep), null, default, null, false, 0,
                null, null, null, null, null, 0, null);
            csCalls.Add((store, ct) => Run(store, a, round, s =>
            {
                List<Write> writes = [new InsertSpellCast(row with { CastAt = s.DbNow })];
                if (ActiveEffectPersistence.Record(s, writes, room, caster, target, cardId, kind, J(ep), castId) is { } effect) writes.Add(effect);
                return writes;
            }, ct));
        }

        await Compare(w, string.Join("\n", sqlCalls), [.. args], async (store, ct) =>
        {
            foreach (var call in csCalls) await call(store, ct);
        });
    }

    // ---- _rr_scrap_round

    [Fact]
    public async Task Replay_scrap_snapshots_the_generation_and_backs_the_round_out_with_the_cache_recomputed()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var prev = await w.Round(room, a, "resolved", minutesAgo: 60, a, b, c);
        await w.Db.Execute($"update public.rounds set brewer_id = '{a.PlayerId}', cups_made = 3, brewer_modifier_gain = 1 where id = '{prev}'");
        var round = await w.Round(room, a, "resolved", minutesAgo: 10, a, b, c);
        await w.Db.Execute($$"""
            update public.rounds
               set brewer_id = '{{b.PlayerId}}', cups_made = 3, brewer_modifier_gain = 2, current_layer = 1,
                   resolution_trace = '[{"kind": "brewer", "player": "{{b.PlayerId}}"}]', resolution_summary = '{"rows": []}',
                   brewer_source = 'brew_iou'
             where id = '{{round}}';
            update public.room_players set modifier = 9 where room_id = '{{room}}';
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot)
            values ('{{round}}', '{{a.PlayerId}}', 0, 12, 'in_app', 1), ('{{round}}', '{{b.PlayerId}}', 0, 4, 'in_app', 0),
                   ('{{round}}', '{{c.PlayerId}}', 0, 4, 'manual', 0), ('{{round}}', '{{b.PlayerId}}', 1, 3, 'in_app', 0),
                   ('{{round}}', '{{c.PlayerId}}', 1, 9, 'in_app', 0);
            insert into public.round_layer_participants (round_id, layer, player_id)
            values ('{{round}}', 1, '{{b.PlayerId}}'), ('{{round}}', 1, '{{c.PlayerId}}');
            insert into public.brew_ratings (round_id, brewer_id, rater_player_id, score)
            values ('{{round}}', '{{b.PlayerId}}', '{{a.PlayerId}}', 4);
            insert into public.pending_round_replay (round_id, room_id, caster_id) values ('{{round}}', '{{room}}', '{{c.PlayerId}}');
            """);
        var window = await w.Db.Scalar<Guid>($"insert into public.spell_reaction_windows (round_id, layer, status, closed_at) values ('{round}', 0, 'closed', now()) returning id");
        await w.Db.Execute($"insert into public.spell_reaction_passes (window_id, poll_round, player_id) values ('{window}', 1, '{a.PlayerId}')");

        // Time for Brew (kept), a Chai-nge pair (moved both caches), a Tea Heist the attempt carried out,
        // a Cast-Iron Kettle on C (keeps C's Layer-0 roll), and an Earl title the attempt ended.
        var replay = await w.Cast(round, c, await w.Instance("Time for Brew"), null, "round_replay", "{}", role: "TABLE", window: window);
        var chainge = await w.Instance("Chai-nge of Heart");
        var first = await w.Cast(round, a, chainge, a.PlayerId, "persistent_modifier_transfer", """{"delta": 2}""");
        await w.Cast(round, a, chainge, b.PlayerId, "persistent_modifier_transfer", """{"delta": -2}""", source: first);
        var loot = await w.Instance("Yorkshire Terror", "held", a);
        await w.Cast(round, a, await w.Instance("Tea Heist"), b.PlayerId, "card_heist", "{}", role: "TARGET",
            inputs: $$"""{"stolen_instance_id": "{{loot}}", "heist_moved": true}""");
        var kettle = await w.Cast(round, c, await w.Instance("Cast-Iron Kettle"), c.PlayerId, "ward", """{"domain": ["modifier", "roll"], "polarity": ["negative"]}""", role: "CASTER");
        await w.Effect(room, c, c, kettle, "Cast-Iron Kettle", "ward", """{"domain": ["modifier", "roll"], "polarity": ["negative"]}""", 5);
        var earl = await w.Cast(prev, b, await w.Instance("Earl of Earl Grey"), b.PlayerId, "brewer_immunity", """{"mode": "earl", "persist": true}""", role: "CASTER");
        var title = await w.Effect(room, b, b, earl, "Earl of Earl Grey", "brewer_immunity", """{"mode": "earl", "persist": true}""", null);
        await w.Db.Execute($"update public.spell_active_effects set ended_in_round_id = '{round}' where id = '{title}'");
        _ = replay;

        await Compare(w, "select public._rr_scrap_round(@round)", [("round", round)],
            (store, ct) => Run(store, c, round, s => ReplayScrap.Scrap(s, round), ct));
    }

    // ---- the Draw Redirect bridges

    [Fact]
    public async Task Crit_redirect_spends_a_mark_once_fizzles_onto_a_full_slot_and_answers_a_retry_the_same()
    {
        var w = await World.Create();
        var (a, b, c, d, e) = (await w.User("pa"), await w.User("pb"), await w.User("pc"), await w.User("pd"), await w.User("pe"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c, d, e);
        var round = await w.Round(room, b, "closed", minutesAgo: 10, a, b, c, d, e);
        await w.Mark(room, prev, b, a, "next_crit");
        await w.Mark(room, prev, d, c, "next_crit");
        await w.Db.Execute($"insert into public.pending_spell_draws (round_id, player_id, trigger) values ('{round}', '{d.PlayerId}', 'nat20')");

        var players = new[] { a, a, c, e };
        await Compare(w,
            sql: string.Join("\n", players.Select((p, i) =>
                $"insert into pending_spell_draws (round_id, player_id, trigger) select @round, public._apply_crit_redirect(@round, @p{i}), 'nat1' on conflict do nothing;")),
            args: [("round", round), .. players.Select((p, i) => ($"p{i}", (object)p.PlayerId))],
            cs: async (store, ct) =>
            {
                foreach (var p in players)
                    await store.Advance(p.Caller, round, async (_, s) =>
                    {
                        await DrawRedirects.RecordCritDraw(s, round, p.PlayerId, "nat1", ct);
                        return true;
                    }, ct);
            });
    }

    [Fact]
    public async Task A_landed_card_follows_a_stale_biscuit_mark_fizzles_on_a_full_hand_and_otherwise_lands_with_the_drawer()
    {
        var w = await World.Create();
        var (a, b, c, d, e, f) = (await w.User("pa"), await w.User("pb"), await w.User("pc"), await w.User("pd"), await w.User("pe"), await w.User("pf"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c, d, e, f);
        await w.Round(room, b, "closed", minutesAgo: 10, a, b, c, d, e, f);
        await w.Mark(room, prev, b, a, "next_draw");      // B's hand is empty: redirected
        await w.Mark(room, prev, d, c, "next_draw");      // D's hand is full: fizzled, C keeps the card
        await w.Instance("Lucky Sip", "held", d);
        await w.Instance("Sugar Rush", "pending_swap", d);
        await w.Instance("Steady Hand", "held", e);        // nat1 with a card held: swapped in
        await w.Instance("Double Shot", "held", f);        // nat20 with a card held: keep-or-swap

        var draws = new (TestUser P, Guid I, string T)[]
        {
            (a, await w.Instance("Caffeinated Focus"), "nat20"),
            (c, await w.Instance("Sugar Rush"), "nat20"),
            (e, await w.Instance("Fortune's Flavour"), "nat1"),
            (f, await w.Instance("Milky Brew"), "nat20"),
            (a, await w.Instance("Boil Over"), "nat20"),   // the mark is spent, and the first card went to B: A holds this one
        };
        var sqlResults = new List<bool>();
        var csResults = new List<bool>();
        await Compare(w,
            sql: string.Join("\n", draws.Select((x, i) => $"select public._land_drawn_instance(@p{i}, @i{i}, @t{i});")),
            args: [.. draws.SelectMany((x, i) => new (string, object)[] { ($"p{i}", x.P.PlayerId), ($"i{i}", x.I), ($"t{i}", x.T) })],
            cs: async (store, ct) =>
            {
                foreach (var x in draws)
                    csResults.Add(await store.Filler(x.P.Caller, s => DrawRedirects.LandDrawnInstance(s, x.P.PlayerId, x.I, x.T, ct), ct));
            },
            sqlResults: async db =>
            {
                foreach (var (x, i) in draws.Select((x, i) => (x, i)))
                    sqlResults.Add(await db.Scalar<bool>($"select public._land_drawn_instance('{x.P.PlayerId}', '{x.I}', '{x.T}')"));
            });
        Assert.Equal(sqlResults, csResults);
        Assert.Equal([false, false, false, true, false], csResults);
    }

    [Fact]
    public async Task The_next_draw_mark_read_matches_sql_including_marks_that_have_not_resolved_yet()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c);
        var round = await w.Round(room, b, "closed", minutesAgo: 10, a, b, c);
        await w.Mark(room, round, c, a, "next_draw");   // cast this round, not resolved yet: not live
        var live = await w.Mark(room, prev, b, a, "next_draw");

        await using var sqlConn = new NpgsqlConnection(w.Db.AdminConnectionString);
        await sqlConn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"select beneficiary_id, source_cast_id from public._lock_next_draw_mark('{a.PlayerId}')", sqlConn);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        var sql = new LiveDrawMark(r.GetString(0), r.GetGuid(1));

        var store = new RoomStore(RoomStore.BuildDataSource(w.Db.ApiConnectionString));
        var cs = await store.Filler(a.Caller, s => DrawRedirects.LockNextDrawMark(s, a.PlayerId, default));
        Assert.Equal(sql, cs);
        Assert.Equal(live, cs!.SourceCastId);
        Assert.Null(await store.Filler(c.Caller, s => DrawRedirects.LockNextDrawMark(s, c.PlayerId, default)));
    }

    // ---- harness

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task<bool> Close(RoomStore store, TestUser starter, Guid round, CancellationToken ct)
    {
        var closed = false;
        var outcome = await store.Command(round, starter.Caller, s =>
        {
            if (closed) return RoundLifecycle.FixCompelledSet(s, round);
            closed = true;
            return RoundLifecycle.Close(s, round, starter.PlayerId, new ScriptedDieRoller(1, 1, 1, 1, 1, 1, 1, 1));
        }, ct);
        return outcome.Result;
    }

    private static Task Run(RoomStore store, TestUser caller, Guid round, Func<RoundSnapshot, IReadOnlyList<Write>> writes, CancellationToken ct) =>
        store.Command(round, caller.Caller, s => new Decision<bool>(writes(s!), [], true), ct);

    /// <summary>Clones the seeded database twice, runs <paramref name="sql"/> on one and <paramref name="cs"/> on
    /// the other, and asserts the two leave the same rows.</summary>
    private static async Task Compare(
        World w, string sql, (string Name, object Value)[] args, Func<RoomStore, CancellationToken, Task> cs,
        Func<TestDatabase, Task>? sqlResults = null)
    {
        var before = await Dump(w.Db);
        var known = Tokens(before);
        var sqlDb = await w.Db.Clone();
        var csDb = await w.Db.Clone();

        if (sqlResults is not null) await sqlResults(sqlDb);
        else
        {
            await using var conn = new NpgsqlConnection(sqlDb.AdminConnectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }

        await cs(new RoomStore(RoomStore.BuildDataSource(csDb.ApiConnectionString)), default);

        var expected = Mask(await Dump(sqlDb), known);
        var actual = Mask(await Dump(csDb), known);
        Assert.NotEqual(Mask(before, known), expected);
        Assert.Equal(expected, actual);
    }

    private static async Task<string> Dump(TestDatabase db)
    {
        var lines = new List<string>();
        await using var conn = new NpgsqlConnection(db.AdminConnectionString);
        await conn.OpenAsync();
        foreach (var table in Tables)
        {
            await using var cmd = new NpgsqlCommand($"select (to_jsonb(t) - 'seq')::text from public.{table} t", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await r.ReadAsync()) rows.Add(r.GetString(0));
            lines.Add($"## {table}");
            lines.AddRange(rows.Order(StringComparer.Ordinal));
        }
        return string.Join("\n", lines);
    }

    private static readonly Regex Token = new(
        @"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?([+-]\d{2}:\d{2}|Z)?",
        RegexOptions.Compiled);

    private static HashSet<string> Tokens(string dump) => [.. Token.Matches(dump).Select(m => m.Value)];

    /// <summary>Masks the ids and timestamps a run minted, then re-sorts each table's rows.</summary>
    private static string Mask(string dump, HashSet<string> known)
    {
        var masked = Token.Replace(dump, m => known.Contains(m.Value) ? m.Value : m.Value.Contains('T') ? "<now>" : "<new>");
        var lines = new List<string>();
        foreach (var block in masked.Split("## ", StringSplitOptions.RemoveEmptyEntries))
        {
            var rows = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            lines.Add("## " + rows[0]);
            lines.AddRange(rows.Skip(1).Order(StringComparer.Ordinal));
        }
        return string.Join("\n", lines);
    }
}
