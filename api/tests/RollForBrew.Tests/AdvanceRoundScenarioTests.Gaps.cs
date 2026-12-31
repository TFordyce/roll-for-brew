using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// The slice 2b parity audit's open gaps (docs/port/slice-2b-parity-audit.md): TS integration
/// tests with no C# equivalent, each seeded the way the TS test seeds it and run through the
/// C# advance by <c>Run</c>.
/// </summary>
public partial class AdvanceRoundScenarioTests
{
    private static string Id(int prefix, int n) => $"{prefix}0000000-0000-4000-8000-{n:D12}";

    /// <summary>A card instance and its cast in this round, on the closed window.</summary>
    private static Task SeedCast(TestDatabase db, int n, string card, string caster, string? target, string kind,
        string effectParams = "{}", string? castInputs = null, int? parent = null, string? role = null) =>
        db.Execute($$"""
            insert into public.spell_deck_instances (id, card_id, location)
              select '{{Id(4, n)}}', id, 'in_deck' from public.spell_cards where name = '{{card.Replace("'", "''")}}';
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, cast_inputs, parent_cast_id, target_role, reaction_window_id)
              values ('{{Id(5, n)}}', '{{Round}}', '{{caster}}', '{{Id(4, n)}}', {{Sql(target)}}, {{Sql(kind)}}, '{{effectParams}}', {{Sql(castInputs)}},
                      {{Sql(parent is null ? null : Id(5, parent.Value))}}, {{Sql(role)}}, '{{Window}}');
            """);

    private static string Sql(string? value) => value is null ? "null" : $"'{value}'";

    /// <summary>A Room Effect from a resolved earlier round, as <c>seedActiveEffect</c> seeds it.</summary>
    private static Task SeedRoomEffect(TestDatabase db, int n, string card, string holder, string kind, string effectParams) =>
        db.Execute($$"""
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at)
              values ('{{Id(2, n)}}', '{{Room}}', '{{holder}}', 'resolved', '2026-01-01 07:00+00', '2026-01-01 07:00+00');
            insert into public.spell_deck_instances (id, card_id, location)
              select '{{Id(4, n)}}', id, 'in_deck' from public.spell_cards where name = '{{card.Replace("'", "''")}}';
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{{Id(5, n)}}', '{{Id(2, n)}}', '{{holder}}', '{{Id(4, n)}}', '{{holder}}', '{{kind}}', '{{effectParams}}');
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params)
              values ('{{Id(6, n)}}', '{{Room}}', '{{holder}}', '{{holder}}', '{{Id(5, n)}}',
                      (select id from public.spell_cards where name = '{{card}}'), '{{kind}}', '{{effectParams}}');
            """);

    /// <summary>One value off the first stored Trace step matching <paramref name="where"/>.</summary>
    private static Task<string?> TraceStep(TestDatabase db, string where, string value) =>
        db.Scalar<string>($"""
            select {value} from public.rounds r, jsonb_array_elements(r.resolution_trace) s
             where r.id = '{Round}' and {where} limit 1
            """);

    // ------------------------------------------------------------------
    // brew-iou.test.ts
    // ------------------------------------------------------------------

    private static async Task SeedIouIntoLooseLeaf(TestDatabase db)
    {
        // p-a names p-b with Brew IOU; p-b then names themself for a Loose Leaf roll-off.
        await SeedThree(db, a: 2, b: 19, c: 10);
        await SeedCast(db, 1, "Brew IOU", "p-a", "p-b", "tea_maker_override", """{"mode": "chosen"}""");
        await SeedCast(db, 2, "Loose Leaf", "p-b", "p-b", "named_tea_maker_rolloff");
    }

    [Fact]
    public async Task Brew_IOU_whose_target_goes_to_a_Loose_Leaf_roll_off_ties_without_a_debt()
    {
        var csharp = await Run(SeedIouIntoLooseLeaf, Round, AdvanceRound.Entry.Finalize,
            payload => Assert.Equal("tie", payload.Outcome));
        Assert.Null(await csharp.Scalar<string>($"select brewer_source from public.rounds where id = '{Round}'"));
    }

    [Fact]
    public async Task Brew_IOU_target_who_loses_the_Loose_Leaf_roll_off_brews_with_no_debt()
    {
        var csharp = await Run(async db =>
        {
            await SeedIouIntoLooseLeaf(db);
            await RunCSharp(db, Round, AdvanceRound.Entry.Finalize, new NoDiceRoller());
            await db.Execute($"""
                insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
                  ('{Round}', 'p-b', 1, 3, 'manual', 0), ('{Round}', 'p-c', 1, 15, 'manual', 0);
                """);
        }, Round, AdvanceRound.Entry.Advance, payload => Assert.Equal("brewer", payload.Outcome));
        Assert.Equal("p-b", await csharp.Scalar<string>($"select brewer_id from public.rounds where id = '{Round}'"));
        Assert.Null(await csharp.Scalar<string>($"select brewer_source from public.rounds where id = '{Round}'"));
        Assert.Equal(0, await csharp.Scalar<long>($"""
            select count(*) from public.rounds r, jsonb_array_elements(r.resolution_trace) s
             where r.id = '{Round}' and s ? 'brew_debt'
            """));
    }

    [Fact]
    public async Task A_brew_debt_from_a_real_room_is_not_paid_in_the_Test_Room()
    {
        var yesterday = Guid.Parse("10000000-0000-4000-8000-000000000002");
        var iouRound = Guid.Parse("20000000-0000-4000-8000-000000000002");
        var csharp = await Run(async db =>
        {
            // p-b brewed for p-a's Brew IOU yesterday, so p-a owes. Today's room is the Test Room.
            await SeedThree(db, window: false);
            await db.Execute($$"""
                update public.rooms set is_test = true where id = '{{Room}}';
                insert into public.rooms (id, date) values ('{{yesterday}}', '2025-12-31');
                insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at, brewer_id, cups_made) values
                  ('{{iouRound}}', '{{yesterday}}', 'p-a', 'resolved', '2025-12-31 09:00+00', '2025-12-31 09:01+00', '2025-12-31 09:02+00', 'p-b', 2);
                insert into public.round_participants (round_id, player_id) values ('{{iouRound}}', 'p-a'), ('{{iouRound}}', 'p-b');
                insert into public.spell_deck_instances (id, card_id, location)
                  select '40000000-0000-4000-8000-000000000001', id, 'in_deck' from public.spell_cards where name = 'Brew IOU';
                insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
                  values ('50000000-0000-4000-8000-000000000001', '{{iouRound}}', 'p-a', '40000000-0000-4000-8000-000000000001', 'p-b', 'tea_maker_override', '{"mode": "chosen"}');
                update public.rounds set brewer_source = 'brew_iou', brewer_source_cast_id = '50000000-0000-4000-8000-000000000001' where id = '{{iouRound}}';
                """);
        }, Round, AdvanceRound.Entry.Advance);
        // The round is played: the lowest roller brews, and the debt is still owed.
        Assert.Equal("p-b", await csharp.Scalar<string>($"select brewer_id from public.rounds where id = '{Round}'"));
        Assert.Null(await csharp.Scalar<string>($"select brewer_source from public.rounds where id = '{Round}'"));
    }

    // ------------------------------------------------------------------
    // effect-invocation.test.ts
    // ------------------------------------------------------------------

    [Fact]
    public async Task A_block_copy_ward_blocks_a_seize_and_the_source_resolves_on_its_target()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 10, b: 10, c: 10);
            await SeedRoomEffect(db, 3, "Bag for Life", "p-a", "ward",
                """{"polarity": ["positive", "negative"], "domain": ["modifier"], "block_copy": true}""");
            await SeedCast(db, 1, "Brewer's Blessing", "p-a", "p-b", "flat_modifier", """{"delta": 5}""", role: "TARGET");
            await SeedCast(db, 2, "Brew-merang", "p-c", null, null,
                castInputs: $$"""{"seized_cast_id": "{{Id(5, 1)}}"}""", parent: 1, role: "CARD");
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("blocked", await TraceStep(csharp, "s ->> 'display_kind' = 'warded' and s ->> 'invocation_kind' = 'seize'", "s ->> 'outcome'"));
        Assert.Equal("5", await TraceStep(csharp, "s ->> 'display_kind' = 'flat_modifier' and s ->> 'target_player' = 'p-b'", "s -> 'after' ->> 'value'"));
        Assert.Null(await csharp.Scalar<string>($"select seized_by_cast_id::text from public.spell_casts where id = '{Id(5, 1)}'"));
    }

    [Fact]
    public async Task A_Brew_merang_seizing_a_Brew_merang_terminates_with_the_inner_one_seized()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 10, b: 10, c: 10);
            await SeedCast(db, 1, "Brewer's Blessing", "p-a", "p-b", "flat_modifier", """{"delta": 5}""", role: "TARGET");
            await SeedCast(db, 2, "Brew-merang", "p-b", null, null,
                castInputs: $$"""{"seized_cast_id": "{{Id(5, 1)}}"}""", parent: 1, role: "CARD");
            // The deck has one Brew-merang, so the outer seize rides a donor instance.
            await SeedCast(db, 3, "Lucky Sip", "p-c", null, null,
                castInputs: $$"""{"seized_cast_id": "{{Id(5, 2)}}"}""", parent: 2, role: "CARD");
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal(Id(5, 3), await csharp.Scalar<string>($"select seized_by_cast_id::text from public.spell_casts where id = '{Id(5, 2)}'"));
    }

    // ------------------------------------------------------------------
    // Cards turned back and copied (#722), and Kettle Crash (#723), as Postgres stores them.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Turned_back_and_copied_cards_are_stored_on_whoever_they_end_up_on()
    {
        var db = await Run(async db =>
        {
            await SeedThree(db, a: 12, b: 1, c: 9);
            await SeedCast(db, 1, "Sleeping Camomile", "p-a", "p-b", "fixed_roll", """{"value": 1}""",
                """{"roll_transform": {"kind": "fixed_roll", "order": 0, "players": [{"player_id": "p-b", "before": 14, "after": 1}]}}""", role: "TARGET");
            await SeedCast(db, 2, "Mug Mirror", "p-b", null, "redirect", parent: 1, role: "CARD");
            await SeedCast(db, 3, "Caffeine Crash", "p-a", "p-c", "set_modifier", """{"value": -1}""", role: "TARGET");
            await db.Execute($$"""
                insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining)
                  values ('{{Id(6, 3)}}', '{{Room}}', 'p-c', 'p-a', '{{Id(5, 3)}}', (select id from public.spell_cards where name = 'Caffeine Crash'), 'set_modifier', '{"value": -1}', 2);
                """);
            await SeedCast(db, 4, "Brew-merang", "p-c", null, null, castInputs: $$"""{"seized_cast_id": "{{Id(5, 3)}}"}""", parent: 3, role: "CARD");
            await SeedCast(db, 5, "The Last Cuppa", "p-a", "p-a", "brewer_immunity",
                """{"mode": "last_cuppa", "persist": true, "undispellable": true, "override_proof": true}""", role: "CASTER");
            await SeedCast(db, 6, "Saucerer's Apprentice", "p-c", null, null,
                castInputs: $$"""{"copied_cast_id": "{{Id(5, 5)}}", "copy_inputs": {"by_cast": {} } }""", parent: 5, role: "CARD");
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));

        Assert.Equal("p-a:1,p-b:14,p-c:9", await db.Scalar<string>(
            $"select string_agg(player_id || ':' || value, ',' order by player_id) from public.rolls where round_id = '{Round}' and layer = 0"));
        Assert.Equal("p-a", await db.Scalar<string>($"select target_player_id from public.spell_active_effects where id = '{Id(6, 3)}'"));
        Assert.Equal("p-c", await db.Scalar<string>("select target_player_id from public.spell_active_effects where effect_kind = 'brewer_immunity'"));
    }

    [Fact]
    public async Task Kettle_Crash_stores_everyones_modifier_at_0_and_it_stays_there()
    {
        var db = await Run(async db =>
        {
            await SeedTwo(db, (12, 5), (9, 3));
            await SeedCast(db, 1, "Kettle Crash", "p-a", null, "reset_persistent_modifier", role: "TABLE");
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("p-b", payload.BrewerId));

        // p-b gains 2 for making tea.
        Assert.Equal("p-a:0,p-b:2", await db.Scalar<string>(
            $"select string_agg(player_id || ':' || modifier, ',' order by player_id) from public.room_players where room_id = '{Room}'"));
        Assert.Equal("p-a:-5,p-b:-3", await db.Scalar<string>(
            "select string_agg(target_player_id || ':' || (effect_params ->> 'delta'), ',' order by target_player_id) from public.spell_casts where effect_kind = 'persistent_modifier_transfer'"));
    }

    // ------------------------------------------------------------------
    // last-drip.test.ts
    // ------------------------------------------------------------------

    private const string LastDripParams = """{"mode": "prev_round_highest", "modifier_gain": 0}""";

    /// <summary>An earlier round in this room, as <c>seedPastRound</c> seeds it. Rolls are
    /// (player, value, modifier snapshot).</summary>
    private static Task SeedPastRound(TestDatabase db, int n, string startedAt, string status, string? teaMaker, params (string Player, int Value, int Snapshot)[] rolls) =>
        db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at, brewer_id)
              values ('{Id(2, n)}', '{Room}', '{rolls[0].Player}', '{status}', '{startedAt}', {(status == "resolved" ? $"'{startedAt}'" : "null")}, {(teaMaker is null ? "null" : $"'{teaMaker}'")});
            insert into public.round_participants (round_id, player_id) values
              {string.Join(", ", rolls.Select(r => $"('{Id(2, n)}', '{r.Player}')"))};
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              {string.Join(", ", rolls.Select(r => $"('{Id(2, n)}', '{r.Player}', 0, {r.Value}, 'manual', {r.Snapshot})"))};
            """);

    private static async Task<string?> Brewer(TestDatabase db) =>
        await db.Scalar<string>($"select brewer_id from public.rounds where id = '{Round}'");

    [Fact]
    public async Task Last_Drip_reads_the_most_recent_resolved_round_ignoring_older_and_cancelled_ones()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 2, b: 11, c: 12);
            await SeedPastRound(db, 3, "2026-01-01 07:30+00", "resolved", "p-b", ("p-a", 5, 0), ("p-b", 19, 0), ("p-c", 4, 0));
            await SeedPastRound(db, 4, "2026-01-01 08:00+00", "resolved", "p-c", ("p-a", 5, 0), ("p-b", 6, 0), ("p-c", 17, 0));
            await SeedPastRound(db, 5, "2026-01-01 08:30+00", "cancelled", null, ("p-a", 5, 0), ("p-b", 20, 0));
            await SeedCast(db, 1, "Last Drip", "p-a", null, "tea_maker_override", LastDripParams);
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("p-c", await Brewer(csharp));
    }

    [Fact]
    public async Task Last_Drip_names_whoever_made_tea_last_round_not_the_highest_roller()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 11, b: 2, c: 12);
            await SeedPastRound(db, 3, "2026-01-01 08:00+00", "resolved", "p-a", ("p-a", 4, 0), ("p-b", 15, 0), ("p-c", 14, 5));
            await SeedCast(db, 1, "Last Drip", "p-b", null, "tea_maker_override", LastDripParams);
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("p-a", await Brewer(csharp));
        Assert.Equal(0, await csharp.Scalar<int>($"select brewer_modifier_gain from public.rounds where id = '{Round}'"));
    }

    [Fact]
    public async Task Last_Drip_does_nothing_when_last_rounds_tea_maker_left_after_it_was_played()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 15, b: 14, c: 4);
            await db.Execute($"""
                insert into public.players (id, email) values ('p-d', 'd@x.test');
                insert into public.room_players (room_id, player_id, modifier) values ('{Room}', 'p-d', 0);
                """);
            await SeedPastRound(db, 3, "2026-01-01 08:00+00", "resolved", "p-d", ("p-d", 3, 0), ("p-b", 19, 0), ("p-a", 5, 0));
            await SeedCast(db, 1, "Last Drip", "p-a", null, "tea_maker_override", LastDripParams);
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("p-c", await Brewer(csharp));
        Assert.Equal("target_absent", await TraceStep(csharp, "s ->> 'display_kind' = 'tea_maker_override'", "s ->> 'override_reason'"));
    }

    [Fact]
    public async Task Last_Drip_naming_an_immune_player_leaves_the_default_pick()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 15, b: 14, c: 4);
            await SeedRoomEffect(db, 6, "The Last Cuppa", "p-b", "brewer_immunity",
                """{"mode": "last_cuppa", "persist": true, "override_proof": true}""");
            await SeedPastRound(db, 3, "2026-01-01 08:00+00", "resolved", "p-b", ("p-b", 2, 0), ("p-a", 5, 0));
            await SeedCast(db, 1, "Last Drip", "p-a", null, "tea_maker_override", LastDripParams);
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("p-c", await Brewer(csharp));
        Assert.Null(await TraceStep(csharp, "s ->> 'display_kind' = 'tea_maker_override' and s ->> 'outcome' = 'applied'", "s ->> 'target_player'"));
        Assert.Equal("p-b", await TraceStep(csharp, "s ->> 'display_kind' = 'brewer_immunity'", "s ->> 'target_player'"));
    }

    [Fact]
    public async Task Genie_invoking_Last_Drip_makes_the_last_tea_maker_brew_with_no_gain()
    {
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 10, b: 15, c: 3);
            await SeedPastRound(db, 3, "2026-01-01 08:00+00", "resolved", "p-b", ("p-a", 9, 0), ("p-b", 1, 0), ("p-c", 2, 0));
            await SeedCast(db, 1, "Genie in the Teapot", "p-a", null, "tea_maker_override", LastDripParams,
                castInputs: """{"invoked_card": "Last Drip"}""");
        }, Round, AdvanceRound.Entry.Finalize);
        Assert.Equal("p-b", await Brewer(csharp));
        Assert.Equal("p-b", await TraceStep(csharp, "s ->> 'display_kind' = 'tea_maker_override' and s ->> 'outcome' = 'applied'", "s ->> 'target_player'"));
        Assert.Equal(0, await csharp.Scalar<int>($"select brewer_modifier_gain from public.rounds where id = '{Round}'"));
    }

    // ------------------------------------------------------------------
    // tea-heist.test.ts
    // ------------------------------------------------------------------

    [Fact]
    public async Task A_heist_lands_as_keep_or_swap_when_the_thief_picked_up_a_card_mid_round()
    {
        var loot = Id(4, 2);
        var drawn = Id(4, 3);
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 5, b: 6, c: 12);
            // The thief's crit draw refilled their hand after they cast Tea Heist.
            await db.Execute($"""
                insert into public.spell_deck_instances (id, card_id, location, held_by_player)
                  select '{loot}', id, 'held', 'p-b' from public.spell_cards where name = 'Lucky Sip';
                insert into public.spell_deck_instances (id, card_id, location, held_by_player)
                  select '{drawn}', id, 'held', 'p-a' from public.spell_cards where name = 'Tannin Tantrum';
                """);
            await SeedCast(db, 1, "Tea Heist", "p-a", "p-b", "card_heist", castInputs: $$"""{"stolen_instance_id": "{{loot}}"}""");
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        async Task<string?> At(string id) =>
            await csharp.Scalar<string>($"select location || ':' || coalesce(held_by_player, '') from public.spell_deck_instances where id = '{id}'");
        Assert.Equal("held:p-a", await At(drawn));
        Assert.Equal("pending_swap:p-a", await At(loot));
    }

    // ------------------------------------------------------------------
    // tea-maker-override-modifier-gain.test.ts
    // ------------------------------------------------------------------

    [Fact]
    public async Task A_prev_round_highest_override_with_no_previous_round_stays_out_of_the_contest()
    {
        // The TS test calls this mode reserved; Last Drip has since shipped it. With no earlier
        // round it is inert, so the default pick stands and the round does not fail.
        var csharp = await Run(async db =>
        {
            await SeedThree(db, a: 3, b: 15, c: 12);
            await SeedCast(db, 1, "Drip Tray", "p-a", null, "tea_maker_override", LastDripParams);
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        Assert.Equal("p-a", await Brewer(csharp));
        Assert.Null(await TraceStep(csharp, "s ->> 'display_kind' = 'tea_maker_override' and s ->> 'outcome' = 'applied'", "s ->> 'target_player'"));
    }

    // ------------------------------------------------------------------
    // ward-transfer-interaction.test.ts. The transfer cards write their rows at cast time,
    // a ward's block included, so each seed is what cast_spell_card wrote for that cast.
    // ------------------------------------------------------------------

    /// <summary>Two players with logged base modifiers, rolled into a closed round.</summary>
    private static Task SeedTwo(TestDatabase db, (int Roll, int Mod) a, (int Roll, int Mod) b) =>
        db.Execute($"""
            insert into public.players (id, email) values ('p-a', 'a@x.test'), ('p-b', 'b@x.test');
            insert into public.rooms (id, date) values ('{Room}', '2026-01-01');
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at) values
              ('{Round}', '{Room}', 'p-a', 'closed', '2026-01-01 09:00+00', '2026-01-01 09:01+00');
            insert into public.round_participants (round_id, player_id) values ('{Round}', 'p-a'), ('{Round}', 'p-b');
            insert into public.room_players (room_id, player_id, modifier) values ('{Room}', 'p-a', {a.Mod}), ('{Room}', 'p-b', {b.Mod});
            insert into public.modifier_adjustments (room_id, target_player_id, actor_player_id, delta, reason, created_at)
              select '{Room}', p, p, d, 'test baseline', '2026-01-01 08:30+00' from (values ('p-a', {a.Mod}), ('p-b', {b.Mod})) v(p, d) where d <> 0;
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{Round}', 'p-a', 0, {a.Roll}, 'manual', {a.Mod}), ('{Round}', 'p-b', 0, {b.Roll}, 'manual', {b.Mod});
            insert into public.spell_reaction_windows (id, round_id, layer, status, poll_round, opened_at, closed_at)
              values ('{Window}', '{Round}', 0, 'closed', 1, now(), now());
            """);

    private sealed record Emitted(string Target, string Kind, string? Role, string Params, string Inputs, bool Negated, bool FromFirst = false);

    /// <summary>One card's emitted rows, cast by p-a on the closed window.</summary>
    private static Task SeedEmitted(TestDatabase db, string card, params Emitted[] rows) =>
        db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location)
              select '{Id(4, 1)}', id, 'in_deck' from public.spell_cards where name = '{card}';
            """ + string.Concat(rows.Select((r, i) => $"""

            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, target_role, effect_params, cast_inputs, negated, source_cast_id, reaction_window_id)
              values ('{Id(5, i + 1)}', '{Round}', 'p-a', '{Id(4, 1)}', '{r.Target}', '{r.Kind}', {Sql(r.Role)}, '{r.Params}', '{r.Inputs}', {r.Negated}, {Sql(r.FromFirst ? Id(5, 1) : null)}, '{Window}');
            """)));

    /// <summary>The block a ward from <see cref="SeedRoomEffect"/> n = 6 records on the row at cast time.</summary>
    private static string WardBlock(string target, string card, int before, int after) =>
        $"\"ward_target\": \"{target}\", \"ward_card_name\": \"{card}\", \"ward_blocked_by\": \"{Id(5, 6)}\", \"would_be_before\": {before}, \"would_be_after\": {after}";

    private static Task<long> Steps(TestDatabase db, string where) =>
        db.Scalar<long>($"select count(*) from public.rounds r, jsonb_array_elements(r.resolution_trace) s where r.id = '{Round}' and {where}");

    [Fact]
    public async Task A_ward_on_the_losing_side_blocks_both_sides_of_a_Chai_nge_swap()
    {
        var csharp = await Run(async db =>
        {
            await SeedTwo(db, (10, 8), (11, 2));
            await SeedRoomEffect(db, 6, "Cast-Iron Kettle", "p-a", "ward", """{"polarity": ["negative"], "domain": ["modifier", "roll"]}""");
            await SeedEmitted(db, "Chai-nge of Heart",
                new("p-a", "persistent_modifier_transfer", null, """{"delta": -6}""",
                    "{\"caster_modifier\": 8, \"target_modifier\": 2, " + WardBlock("p-a", "Cast-Iron Kettle", 8, 2) + "}", true),
                new("p-b", "persistent_modifier_transfer", null, """{"delta": 6}""", """{"caster_modifier": 8, "target_modifier": 2}""", true, FromFirst: true));
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        Assert.Equal(8, await csharp.Scalar<int>("select modifier from public.room_players where player_id = 'p-a'"));
        // p-b brews, so their cache moves only by the brewer's own gain.
        Assert.Equal(2, await csharp.Scalar<int>($"select rp.modifier - r.brewer_modifier_gain from public.room_players rp, public.rounds r where rp.player_id = 'p-b' and r.id = '{Round}' and r.brewer_id = 'p-b'"));
        Assert.Equal(1, await Steps(csharp, "s ->> 'display_kind' = 'warded'"));
        Assert.Equal(1, await Steps(csharp, $"""
            s ->> 'display_kind' = 'warded' and s ->> 'target_player' = 'p-a' and s ->> 'outcome' = 'blocked'
              and s ->> 'ward_cast_id' = '{Id(5, 6)}' and s ->> 'ward_card_name' = 'Cast-Iron Kettle'
            """));
    }

    [Fact]
    public async Task A_warded_Tea_Leaf_target_keeps_their_modifier_and_the_caster_gets_no_bonus()
    {
        var csharp = await Run(async db =>
        {
            await SeedTwo(db, (10, 0), (2, 6));
            await SeedRoomEffect(db, 6, "Eternal Steep", "p-b", "ward", """{"polarity": ["positive", "negative"], "domain": ["modifier"]}""");
            await SeedEmitted(db, "Tea Leaf",
                new("p-b", "set_modifier", "TARGET", """{"value": 0}""", "{\"stolen_amount\": 6, " + WardBlock("p-b", "Eternal Steep", 6, 0) + "}", true),
                new("p-a", "flat_modifier", "CASTER", """{"delta": 6}""", """{"stolen_amount": 6}""", true));
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        // p-b keeps 2 + 6 = 8 and p-a keeps 10 + 0, so p-b brews.
        Assert.Equal("p-b", await Brewer(csharp));
        Assert.Equal(0, await Steps(csharp, "s ->> 'display_kind' in ('set_modifier', 'flat_modifier')"));
        Assert.Equal(1, await Steps(csharp, "s ->> 'display_kind' = 'warded'"));
        Assert.Equal(1, await Steps(csharp, """
            s ->> 'display_kind' = 'warded' and s ->> 'target_player' = 'p-b' and s ->> 'outcome' = 'blocked'
              and s ->> 'ward_card_name' = 'Eternal Steep' and (s ->> 'would_be_before')::int = 6 and (s ->> 'would_be_after')::int = 0
            """));
    }

    [Fact]
    public async Task A_warded_Spillage_target_keeps_their_modifier()
    {
        var csharp = await Run(async db =>
        {
            await SeedTwo(db, (12, 0), (3, 8));
            await SeedRoomEffect(db, 6, "Jinxed Biscuit", "p-b", "ward", """{"polarity": ["negative"], "domain": ["modifier"]}""");
            await SeedEmitted(db, "Spillage",
                new("p-b", "flat_modifier", "TARGET", """{"delta": -4}""", "{\"stolen_amount\": 4, " + WardBlock("p-b", "Jinxed Biscuit", 8, 4) + "}", true),
                new("p-a", "flat_modifier", "CASTER", """{"delta": 4}""", """{"stolen_amount": 4}""", true));
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        // Kept: 3 + 8 = 11 is under 12 + 0.
        Assert.Equal("p-b", await Brewer(csharp));
        Assert.Equal(1, await Steps(csharp, "s ->> 'display_kind' = 'warded'"));
        Assert.Equal(0, await Steps(csharp, "s ->> 'display_kind' = 'flat_modifier'"));
    }

    [Fact]
    public async Task An_unwarded_Spillage_still_moves_half_the_targets_modifier()
    {
        var csharp = await Run(async db =>
        {
            await SeedTwo(db, (10, 0), (3, 8));
            await SeedEmitted(db, "Spillage",
                new("p-b", "flat_modifier", "TARGET", """{"delta": -4}""", """{"stolen_amount": 4}""", false),
                new("p-a", "flat_modifier", "CASTER", """{"delta": 4}""", """{"stolen_amount": 4}""", false));
        }, Round, AdvanceRound.Entry.Finalize, payload => Assert.Equal("brewer", payload.Outcome));
        // floor(8 / 2) = 4 moves: p-b 3 + 4 = 7 and p-a 10 + 4 = 14.
        Assert.Equal("p-b", await Brewer(csharp));
        Assert.Equal(0, await Steps(csharp, "s ->> 'display_kind' = 'warded'"));
        Assert.Equal(2, await Steps(csharp, "s ->> 'display_kind' = 'flat_modifier'"));
    }
}
