using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Liveness;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 6b (#559): Reaction casts and the keep-or-swap decision over HTTP,
/// against real Postgres, so the compelled-cast bridge runs for real and the round then advances
/// through the C# resolver on what C# wrote. Every test owns a room.</summary>
public class ReactionCastHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, TestUser Starter, TestUser Guest, TestUser Third, Guid Round, Guid Window);

    private async Task<TestUser> User(string tag) => await api.Db.AddUser($"rc-{tag}-{Interlocked.Increment(ref _seq)}");

    private static DateOnly Day() => new DateOnly(2038, 1, 1).AddDays(Interlocked.Increment(ref _seq));

    /// <summary>A closed round of three with Layer-0 rolls 4, 12 and 17 and an open Layer-0 window.</summary>
    private async Task<Table> Window(bool isTest = false)
    {
        var (starter, guest, third) = (await User("starter"), await User("guest"), await User("third"));
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var window = Guid.NewGuid();
        var all = $"'{starter.PlayerId}', '{guest.PlayerId}', '{third.PlayerId}'";
        await api.Db.Execute($"""
            insert into public.rooms (id, date, is_test) values ('{room}', '{Day():yyyy-MM-dd}', {isTest});
            insert into public.room_players (room_id, player_id) select '{room}', unnest(array[{all}]);
            insert into public.rounds (id, room_id, started_by, status, closed_at) values ('{round}', '{room}', '{starter.PlayerId}', 'closed', now());
            insert into public.round_participants (round_id, player_id) select '{round}', unnest(array[{all}]);
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{starter.PlayerId}', 0, 4, 'in_app', 0), ('{round}', '{guest.PlayerId}', 0, 12, 'in_app', 0), ('{round}', '{third.PlayerId}', 0, 17, 'in_app', 0);
            """);
        await OpenWindow(round, window);
        return new Table(room, starter, guest, third, round, window);
    }

    private Task OpenWindow(Guid round, Guid window) => api.Db.Execute($"""
        insert into public.spell_reaction_windows (id, round_id, layer, poll_round, opened_at, poll_round_started_at)
          values ('{window}', '{round}', 0, 1, now() - interval '61 seconds', now() - interval '60 seconds');
        """);

    /// <summary>A fresh instance of the named card at <paramref name="location"/> for <paramref name="who"/>.</summary>
    private async Task<Guid> Give(string card, TestUser who, string location = "held")
    {
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              select '{instance}', id, '{location}', '{who.PlayerId}' from public.spell_cards where name = '{card.Replace("'", "''")}';
            """);
        return instance;
    }

    private HttpClient As(TestUser who) => api.Client(api.Token(who));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string)> Refusal(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    private Task<HttpResponseMessage> React(TestUser who, Guid round, object body) =>
        As(who).PostAsync($"/rounds/{round}/reaction-casts", JsonContent.Create(body));

    private Task<HttpResponseMessage> Swap(TestUser who, Guid room, bool keepNew) =>
        As(who).PostAsync($"/rooms/{room}/card-swap", JsonContent.Create(new { keepNew }));

    private Task<string?> WindowStatus(Guid window) =>
        api.Db.Scalar<string>($"select status from public.spell_reaction_windows where id = '{window}'");

    private Task<string?> Location(Guid instance) =>
        api.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'");

    private async Task<string> Advance(TestUser who, Guid round) =>
        (await Json(await As(who).PostAsync($"/rounds/{round}/advance", null))).GetProperty("outcome").GetString()!;

    private Task<string?> Brewer(Guid round) => api.Db.Scalar<string>($"select brewer_id from public.rounds where id = '{round}'");

    /// <summary>Rewrites a counter as if its d20 had been a natural 20: the recorded d20, and the
    /// provisional negation the cast writes on a hit (the active-effect projection reads that flag;
    /// resolve_round Phase 1 recomputes from the d20). A natural 1 at cast time would have recorded
    /// a backfire, whose presence is the resolver's backfire signal, so that goes too.</summary>
    private Task ForceCounterHit(Guid counterCastId, Guid targetCastId) => api.Db.Execute($$"""
        update public.spell_casts set cast_inputs = (cast_inputs - 'backfire') || '{"dc_d20": 20}'::jsonb where id = '{{counterCastId}}';
        update public.spell_casts set negated = true where id = '{{targetCastId}}';
        """);

    [Fact]
    public async Task Requires_a_token()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/reaction-casts", JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Client().PostAsync($"/rooms/{Guid.NewGuid()}/card-swap", JsonContent.Create(new { keepNew = true }))).StatusCode);
    }

    // ---- cast_reaction_spell_card

    [Fact]
    public async Task Brew_tal_Swap_emits_a_swap_over_caster_and_target_and_the_round_resolves_on_the_swapped_rolls()
    {
        var t = await Window();
        var card = await Give("Brew-tal Swap", t.Starter);

        var res = await React(t.Starter, t.Round, new { targetPlayerId = t.Guest.PlayerId });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        var castId = body.GetProperty("castId").GetGuid();

        Assert.Equal("in_deck", await Location(card));
        Assert.Equal($"roll_pair_transform|swap|{t.Guest.PlayerId}|TARGET|{t.Window}|[\"{t.Starter.PlayerId}\", \"{t.Guest.PlayerId}\"]",
            await api.Db.Scalar<string>($"""
                select effect_kind || '|' || (effect_params ->> 'op') || '|' || target_player_id || '|' || target_role || '|'
                       || reaction_window_id || '|' || (cast_inputs -> 'pair')::text
                  from public.spell_casts where id = '{castId}'
                """));
        // The caster was the only Reaction Source: the cast closes the window, and announces it once.
        Assert.Equal("closed", await WindowStatus(t.Window));
        Assert.Equal(new[] { body.GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(t.Room));

        // The starter rolled 4 and the guest 12; swapped, the guest has the lowest roll and brews.
        Assert.Equal("brewer", await Advance(t.Starter, t.Round));
        Assert.Equal(t.Guest.PlayerId, await Brewer(t.Round));
    }

    [Fact]
    public async Task A_chained_cast_with_another_Reaction_Source_left_opens_a_new_poll_round()
    {
        var t = await Window();
        await Give("Brew-tal Swap", t.Starter);
        await Give("Six Sugars", t.Third);

        Assert.Equal(HttpStatusCode.OK, (await React(t.Starter, t.Round, new { targetPlayerId = t.Guest.PlayerId })).StatusCode);

        Assert.Equal("open", await WindowStatus(t.Window));
        Assert.Equal(2, await api.Db.Scalar<int>($"select poll_round from public.spell_reaction_windows where id = '{t.Window}'"));
    }

    [Fact]
    public async Task The_entry_checks_refuse_with_their_codes()
    {
        var t = await Window();
        Assert.Equal((HttpStatusCode.NotFound, "round_not_found"), await Refusal(await React(t.Starter, Guid.NewGuid(), new { })));
        Assert.Equal((HttpStatusCode.Conflict, "no_held_card"), await Refusal(await React(t.Starter, t.Round, new { })));

        var action = await Give("Yorkshire Terror", t.Starter);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "not_a_reaction_card"), await Refusal(await React(t.Starter, t.Round, new { })));
        await api.Db.Execute($"delete from public.spell_deck_instances where id = '{action}'");

        await Give("Brew-tal Swap", t.Starter);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "invalid_cast_target"),
            await Refusal(await React(t.Starter, t.Round, new { targetPlayerId = t.Starter.PlayerId })));

        var outsider = await User("outsider");
        await Give("Six Sugars", outsider);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "not_round_participant"), await Refusal(await React(outsider, t.Round, new { })));

        await api.Db.Execute($"update public.spell_reaction_windows set status = 'closed' where id = '{t.Window}'");
        Assert.Equal((HttpStatusCode.Conflict, "no_open_reaction_window"),
            await Refusal(await React(t.Starter, t.Round, new { targetPlayerId = t.Guest.PlayerId })));
    }

    [Fact]
    public async Task A_spend_is_invisible_to_card_targeting_Reactions()
    {
        var t = await Window();
        var gift = await Give("Liquid Courage", t.Guest, "in_deck");
        var spend = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, reaction_window_id, target_role, cast_inputs)
              values ('{{spend}}', '{{t.Round}}', '{{t.Guest.PlayerId}}', '{{gift}}', '{{t.Guest.PlayerId}}', 'dice_modifier', '{"dice": "1d6"}',
                      '{{t.Window}}', 'CASTER', jsonb_build_object('courage_token_cast_id', gen_random_uuid()));
            """);
        var counter = await Give("Tannin Tantrum", t.Third);

        Assert.Equal((HttpStatusCode.NotFound, "target_cast_not_found"),
            await Refusal(await React(t.Third, t.Round, new { targetCastId = spend })));
        Assert.Equal("held", await Location(counter));
    }

    [Fact]
    public async Task A_compelled_Reaction_holders_cast_counts_toward_Brewmageddon()
    {
        var t = await Window();
        var card = await Give("Zariel's Fall", t.Guest);
        var bm = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params, target_role, cast_inputs)
            select '{{bm}}', '{{t.Round}}', '{{t.Starter.PlayerId}}', sdi.id, 'compel_cast', '{}', 'TABLE',
                   jsonb_build_object('compelled', jsonb_build_array(jsonb_build_object(
                     'player_id', '{{t.Guest.PlayerId}}', 'card_instance_id', '{{card}}', 'casting_time', 'R')))
              from public.spell_deck_instances sdi join public.spell_cards sc on sc.id = sdi.card_id
             where sc.name = 'Brewmageddon' limit 1;
            """);

        var res = await React(t.Guest, t.Round, new { });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        // The bridge tags every row of the compelled cast.
        Assert.Equal(bm.ToString(), await api.Db.Scalar<string>($"""
            select string_agg(distinct cast_inputs ->> 'compelled_by', ',') from public.spell_casts
             where round_id = '{t.Round}' and card_instance_id = '{card}'
            """));
        Assert.Equal("closed", await WindowStatus(t.Window));
        Assert.Equal("brewer", await Advance(t.Starter, t.Round));
    }

    [Fact]
    public async Task A_Saving_Steep_records_its_d20_and_DC_on_the_counter()
    {
        var t = await Window();
        var victim = await Give("Yorkshire Terror", t.Starter, "in_deck");
        var target = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, target_role)
              values ('{target}', '{t.Round}', '{t.Starter.PlayerId}', '{victim}', '{t.Guest.PlayerId}', 'forced_reroll', '{"{}"}', 'TARGET');
            """);
        await Give("Saving Steep", t.Guest);

        var castId = (await Json(await React(t.Guest, t.Round, new { targetCastId = target }))).GetProperty("castId").GetGuid();

        var (d20, dc, parent) = (
            await api.Db.Scalar<int>($"select (cast_inputs ->> 'dc_d20')::int from public.spell_casts where id = '{castId}'"),
            await api.Db.Scalar<int>($"select (cast_inputs ->> 'dc')::int from public.spell_casts where id = '{castId}'"),
            await api.Db.Scalar<Guid>($"select parent_cast_id from public.spell_casts where id = '{castId}'"));
        Assert.InRange(d20, 1, 20);
        Assert.Equal(10, dc);
        Assert.Equal(target, parent);
        // The provisional negation follows the roll.
        Assert.Equal(d20 >= dc, await api.Db.Scalar<bool>($"select negated from public.spell_casts where id = '{target}'"));
    }

    [Fact]
    public async Task A_Last_Cuppa_countered_in_the_layer_0_Reaction_Window_grants_no_immunity()
    {
        var (holder, other) = (await User("cuppa"), await User("counter"));
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var window = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', '{Day():yyyy-MM-dd}');
            insert into public.room_players (room_id, player_id) values ('{room}', '{holder.PlayerId}'), ('{room}', '{other.PlayerId}');
            insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{holder.PlayerId}', 'open');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{holder.PlayerId}'), ('{round}', '{other.PlayerId}');
            """);
        await Give("The Last Cuppa", holder);
        var cuppa = (await Json(await As(holder).PostAsync($"/rounds/{round}/casts", JsonContent.Create(new { })))).GetProperty("castId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await As(holder).PostAsync($"/rounds/{round}/close", null)).StatusCode);
        await api.Db.Execute($"""
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{holder.PlayerId}', 0, 2, 'in_app', 0), ('{round}', '{other.PlayerId}', 0, 17, 'in_app', 0);
            """);
        await OpenWindow(round, window);
        await Give("Saving Steep", other);

        var counter = (await Json(await React(other, round, new { targetCastId = cuppa }))).GetProperty("castId").GetGuid();
        await ForceCounterHit(counter, cuppa);
        Assert.Equal("closed", await WindowStatus(window));

        // Countered, the Last Cuppa protects nobody: its caster rolled lowest and brews.
        Assert.Equal("brewer", await Advance(holder, round));
        Assert.Equal(holder.PlayerId, await Brewer(round));
    }

    [Fact]
    public async Task A_countered_Earl_cast_takes_nothing_from_the_sitting_Earl()
    {
        var (oldEarl, caster, other) = (await User("old-earl"), await User("earl"), await User("counter"));
        var room = Guid.NewGuid();
        var prev = Guid.NewGuid();
        var round = Guid.NewGuid();
        var window = Guid.NewGuid();
        var titleCast = Guid.NewGuid();
        var all = $"'{oldEarl.PlayerId}', '{caster.PlayerId}', '{other.PlayerId}'";
        var titleCard = await Give("Earl of Earl Grey", oldEarl, "in_deck");
        await api.Db.Execute($$"""
            insert into public.rooms (id, date) values ('{{room}}', '{{Day():yyyy-MM-dd}}');
            insert into public.room_players (room_id, player_id) select '{{room}}', unnest(array[{{all}}]);
            insert into public.rounds (id, room_id, started_by, status, closed_at, resolved_at, started_at)
              values ('{{prev}}', '{{room}}', '{{oldEarl.PlayerId}}', 'cancelled', now() - interval '2 hours', null, now() - interval '3 hours');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, target_role)
              values ('{{titleCast}}', '{{prev}}', '{{oldEarl.PlayerId}}', '{{titleCard}}', '{{oldEarl.PlayerId}}', 'brewer_immunity',
                      '{"mode": "earl", "persist": true}', 'CASTER');
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, created_at)
              select '{{room}}', '{{oldEarl.PlayerId}}', '{{oldEarl.PlayerId}}', '{{titleCast}}', id, 'brewer_immunity',
                     '{"mode": "earl", "persist": true}', now() - interval '2 hours'
                from public.spell_cards where name = 'Earl of Earl Grey';
            insert into public.rounds (id, room_id, started_by, status) values ('{{round}}', '{{room}}', '{{oldEarl.PlayerId}}', 'open');
            insert into public.round_participants (round_id, player_id) select '{{round}}', unnest(array[{{all}}]);
            """);
        await Give("Earl of Earl Grey", caster);
        var earl = (await Json(await As(caster).PostAsync($"/rounds/{round}/casts", JsonContent.Create(new { })))).GetProperty("castId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await As(oldEarl).PostAsync($"/rounds/{round}/close", null)).StatusCode);
        await api.Db.Execute($"""
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{oldEarl.PlayerId}', 0, 1, 'in_app', 0), ('{round}', '{caster.PlayerId}', 0, 3, 'in_app', 0), ('{round}', '{other.PlayerId}', 0, 18, 'in_app', 0);
            """);
        await OpenWindow(round, window);
        await Give("Saving Steep", other);

        var counter = (await Json(await React(other, round, new { targetCastId = earl }))).GetProperty("castId").GetGuid();
        await ForceCounterHit(counter, earl);

        // The sitting Earl is immune; the countered caster rolled next lowest and brews.
        Assert.Equal("brewer", await Advance(oldEarl, round));
        Assert.Equal(caster.PlayerId, await Brewer(round));
        // The countered cast's title row is inert: as of the next round, the live Earl is still the old one.
        var next = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rounds (id, room_id, started_by, status) values ('{next}', '{room}', '{oldEarl.PlayerId}', 'open');");
        var snap = await new RoomStore(RoomStore.BuildDataSource(api.Db.ApiConnectionString)).Read(oldEarl.Caller, s => s.Load(room));
        Assert.Equal([oldEarl.PlayerId], ActiveEffects.AsOf(snap, room, next)
            .Where(e => e.EffectKind == "brewer_immunity" && e.EffectParams.TryGetProperty("mode", out var m) && m.GetString() == "earl")
            .Select(e => e.TargetPlayerId));
    }

    [Fact]
    public async Task Brewmageddon_does_not_re_fire_on_a_Time_for_Brew_replay()
    {
        var (caster, holder) = (await User("bm-caster"), await User("bm-holder"));
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', '{Day():yyyy-MM-dd}');
            insert into public.room_players (room_id, player_id) values ('{room}', '{caster.PlayerId}'), ('{room}', '{holder.PlayerId}');
            insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{caster.PlayerId}', 'open');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{caster.PlayerId}'), ('{round}', '{holder.PlayerId}');
            """);
        await Give("Sugar Rush", holder);
        await Give("Brewmageddon", caster);
        Assert.Equal(HttpStatusCode.OK, (await As(caster).PostAsync($"/rounds/{round}/casts", JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As(caster).PostAsync($"/rounds/{round}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As(holder).PostAsync($"/rounds/{round}/casts", JsonContent.Create(new { }))).StatusCode);
        var tfb = await Give("Time for Brew", caster, "in_deck");
        await api.Db.Execute($"""
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{caster.PlayerId}', 0, 5, 'in_app', 0), ('{round}', '{holder.PlayerId}', 0, 15, 'in_app', 0);
            insert into public.spell_casts (round_id, caster_id, card_instance_id, effect_kind, effect_params)
              values ('{round}', '{caster.PlayerId}', '{tfb}', 'round_replay', '{"{}"}');
            """);

        // The Layer-0 window opens and, with no Reaction Source, closes at once; advancing again resolves.
        for (var i = 0; i < 3 && await api.Db.Scalar<string>($"select status from public.rounds where id = '{round}'") != "resolved"; i++)
            await Advance(caster, round);
        Assert.Equal("resolved", await api.Db.Scalar<string>($"select status from public.rounds where id = '{round}'"));
        Assert.Equal(HttpStatusCode.OK, (await As(caster).PostAsync($"/rounds/{round}/replay/confirm", null)).StatusCode);

        // Generation 1: no compulsion is left to answer, and the compelled card stays spent.
        Assert.Equal("closed", await api.Db.Scalar<string>($"select status from public.rounds where id = '{round}'"));
        Assert.Equal(0, await api.Db.Scalar<long>($"""
            select count(*) from public.spell_casts where round_id = '{round}' and effect_kind in ('compel_cast', 'forfeit')
            """));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.spell_deck_instances where held_by_player = '{holder.PlayerId}'"));
    }

    // ---- resolve_card_swap

    [Fact]
    public async Task Swapping_away_the_last_Reaction_card_closes_the_window_and_names_the_round()
    {
        var t = await Window();
        var reaction = await Give("Six Sugars", t.Guest);
        var drawn = await Give("Yorkshire Terror", t.Guest, "pending_swap");

        var res = await Swap(t.Guest, t.Room, keepNew: true);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);

        Assert.Equal(t.Round, body.GetProperty("closedRoundId").GetGuid());
        Assert.Equal(("in_deck", "held"), (await Location(reaction), await Location(drawn)));
        Assert.Equal("closed", await WindowStatus(t.Window));
        Assert.Equal(new[] { body.GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(t.Room));
    }

    [Fact]
    public async Task Keeping_the_Reaction_card_leaves_the_window_open()
    {
        var t = await Window();
        var reaction = await Give("Six Sugars", t.Guest);
        var drawn = await Give("Yorkshire Terror", t.Guest, "pending_swap");

        var body = await Json(await Swap(t.Guest, t.Room, keepNew: false));

        Assert.Equal(JsonValueKind.Null, body.GetProperty("closedRoundId").ValueKind);
        Assert.Equal(("held", "in_deck"), (await Location(reaction), await Location(drawn)));
        Assert.Equal("open", await WindowStatus(t.Window));
    }

    [Fact]
    public async Task A_swap_with_no_live_round_only_changes_the_hand()
    {
        var who = await User("solo");
        var room = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', '{Day():yyyy-MM-dd}');");
        var held = await Give("Six Sugars", who);
        var drawn = await Give("Yorkshire Terror", who, "pending_swap");

        var body = await Json(await Swap(who, room, keepNew: true));

        Assert.Equal(JsonValueKind.Null, body.GetProperty("closedRoundId").ValueKind);
        Assert.Equal(("in_deck", "held"), (await Location(held), await Location(drawn)));
        Assert.Equal(new[] { body.GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(room));
    }

    [Fact]
    public async Task A_swap_with_no_pending_decision_or_no_room_is_refused()
    {
        var t = await Window();
        Assert.Equal((HttpStatusCode.Conflict, "no_pending_swap_decision"), await Refusal(await Swap(t.Guest, t.Room, true)));
        Assert.Equal((HttpStatusCode.NotFound, "room_not_found"), await Refusal(await Swap(t.Guest, Guid.NewGuid(), true)));
    }

    [Fact]
    public async Task A_swap_succeeds_cleanly_when_the_live_round_is_deleted_between_lookup_and_lock()
    {
        var t = await Window();
        var reaction = await Give("Six Sugars", t.Guest);
        var drawn = await Give("Yorkshire Terror", t.Guest, "pending_swap");

        // Delete the live round in an uncommitted transaction: under READ COMMITTED, ResolveCardSwap's
        // initial Filler lookup still sees the live round, then RoomStore.Command's FOR UPDATE blocks
        // until we commit the delete and LockRound returns null.
        await using var deleterConn = new NpgsqlConnection(api.Db.AdminConnectionString);
        await deleterConn.OpenAsync();
        await using var deleterTx = await deleterConn.BeginTransactionAsync();
        await using (var delCmd = new NpgsqlCommand($"delete from public.rounds where id = '{t.Round}'", deleterConn, deleterTx))
            await delCmd.ExecuteNonQueryAsync();

        var swapTask = Swap(t.Guest, t.Room, keepNew: true);

        var blocked = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await api.Db.Scalar<long>("""
                select count(*)
                  from pg_locks l
                  join pg_stat_activity a on a.pid = l.pid
                 where a.datname = current_database()
                   and not l.granted
                   and a.query ilike '%for update of r%'
                """);
            if (waiting > 0) { blocked = true; break; }
            await Task.Delay(25);
        }
        Assert.True(blocked, "Expected ResolveCardSwap's Command to block on LockRound");

        await deleterTx.CommitAsync();

        var res = await swapTask;
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("closedRoundId").ValueKind);
        Assert.Equal(("in_deck", "held"), (await Location(reaction), await Location(drawn)));
    }
}
