using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 5a (#555): casting, naming a deferred target and dispelling over
/// HTTP, against real Postgres, so the three SQL bridges run for real. Every test owns a room
/// and the deck instances it casts.</summary>
public class SpellCastingHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, TestUser Starter, TestUser Guest, Guid Round);

    private async Task<TestUser> User(string tag) => await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}");

    /// <summary>A room with a round the starter and guest declared into.</summary>
    private async Task<Table> Round(string status = "open")
    {
        var starter = await User("starter");
        var guest = await User("guest");
        var room = Guid.NewGuid();
        var day = new DateOnly(2032, 1, 1).AddDays(Interlocked.Increment(ref _seq));
        var round = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', '{day:yyyy-MM-dd}');
            insert into public.room_players (room_id, player_id) values ('{room}', '{starter.PlayerId}'), ('{room}', '{guest.PlayerId}');
            insert into public.rounds (id, room_id, started_by, status, closed_at)
              values ('{round}', '{room}', '{starter.PlayerId}', '{status}', {(status == "open" ? "null" : "now()")});
            insert into public.round_participants (round_id, player_id) values ('{round}', '{starter.PlayerId}'), ('{round}', '{guest.PlayerId}');
            """);
        return new Table(room, starter, guest, round);
    }

    /// <summary>A fresh instance of the named card, held by <paramref name="holder"/> (or in the deck).</summary>
    private async Task<Guid> Give(string card, TestUser? holder)
    {
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
            select '{instance}', id, '{(holder is null ? "in_deck" : "held")}', {(holder is null ? "null" : $"'{holder.PlayerId}'")}
              from public.spell_cards where name = '{card}';
            """);
        return instance;
    }

    private Task<string?> Location(Guid instance) =>
        api.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'");

    private Task<HttpResponseMessage> Cast(TestUser who, Guid round, object body) =>
        api.Client(api.Token(who)).PostAsync($"/rounds/{round}/casts", JsonContent.Create(body));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string> Code(HttpResponseMessage res) => (await Json(res)).GetProperty("code").GetString()!;

    private static Guid CastIdOf(JsonElement body) => body.GetProperty("castId").GetGuid();

    [Fact]
    public async Task Requires_a_token()
    {
        var res = await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/casts", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // ---- cast_spell_card

    [Fact]
    public async Task Yorkshire_Terror_cast_pre_roll_at_a_declared_in_target_spends_the_card_and_announces_it()
    {
        var t = await Round();
        var instance = await Give("Yorkshire Terror", t.Guest);

        var res = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        var cast = CastIdOf(body);
        Assert.Equal("in_deck", await Location(instance));
        Assert.Equal(t.Starter.PlayerId, await api.Db.Scalar<string>($"select target_player_id from public.spell_casts where id = '{cast}'"));
        Assert.Equal("forced_reroll", await api.Db.Scalar<string>($"select effect_kind from public.spell_casts where id = '{cast}' and card_instance_id = '{instance}' and not target_pending"));
        Assert.Equal(new[] { body.GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(t.Room));
    }

    [Fact]
    public async Task A_deferred_target_named_after_the_layer_0_window_opens_is_still_attached()
    {
        var t = await Round();
        await Give("Yorkshire Terror", t.Guest);
        var cast = CastIdOf(await Json(await Cast(t.Guest, t.Round, new { })));
        Assert.True(await api.Db.Scalar<bool>($"select target_pending from public.spell_casts where id = '{cast}'"));

        var window = Guid.NewGuid();
        await api.Db.Execute($"""
            update public.rounds set status = 'closed', closed_at = now() where id = '{t.Round}';
            insert into public.spell_reaction_windows (id, round_id, layer) values ('{window}', '{t.Round}', 0);
            """);

        var res = await api.Client(api.Token(t.Guest)).PutAsync(
            $"/rounds/{t.Round}/casts/{cast}/target", JsonContent.Create(new { targetPlayerId = t.Starter.PlayerId }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(t.Starter.PlayerId, await api.Db.Scalar<string>($"select target_player_id from public.spell_casts where id = '{cast}' and not target_pending"));
        Assert.Equal(window, await api.Db.Scalar<Guid>($"select reaction_window_id from public.spell_casts where id = '{cast}'"));
        Assert.Equal((await Json(res)).GetProperty("version").GetInt64(), (await api.Db.RoomChangedVersions(t.Room))[^1]);
    }

    [Fact]
    public async Task Naming_a_target_refuses_another_caster_an_open_round_and_a_missing_cast()
    {
        var t = await Round();
        await Give("Yorkshire Terror", t.Guest);
        var cast = CastIdOf(await Json(await Cast(t.Guest, t.Round, new { })));

        async Task<HttpResponseMessage> Put(TestUser who, Guid round, Guid id) =>
            await api.Client(api.Token(who)).PutAsync($"/rounds/{round}/casts/{id}/target", JsonContent.Create(new { targetPlayerId = t.Starter.PlayerId }));

        var open = await Put(t.Guest, t.Round, cast);
        Assert.Equal((HttpStatusCode.Conflict, "round_not_open_for_casting"), (open.StatusCode, await Code(open)));
        await api.Db.Execute($"update public.rounds set status = 'closed', closed_at = now() where id = '{t.Round}'");
        var other = await Put(t.Starter, t.Round, cast);
        Assert.Equal((HttpStatusCode.Forbidden, "not_cast_caster"), (other.StatusCode, await Code(other)));
        var missing = await Put(t.Guest, Guid.NewGuid(), cast);
        Assert.Equal((HttpStatusCode.NotFound, "cast_not_found"), (missing.StatusCode, await Code(missing)));
        Assert.True(await api.Db.Scalar<bool>($"select target_pending from public.spell_casts where id = '{cast}'"));
    }

    [Fact]
    public async Task Steaming_Mug_Bond_needs_an_explicit_target_and_a_refusal_keeps_the_card()
    {
        var t = await Round();
        var instance = await Give("Steaming Mug Bond", t.Guest);

        var res = await Cast(t.Guest, t.Round, new { });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        var problem = await Json(res);
        Assert.Equal("invalid_cast_target", problem.GetProperty("code").GetString());
        Assert.Contains("requires an explicit target", problem.GetProperty("detail").GetString());
        Assert.Equal("held", await Location(instance));
        Assert.Empty(await api.Db.RoomChangedVersions(t.Room));

        var ok = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId });
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        var cast = CastIdOf(await Json(ok));
        Assert.Equal("min", await api.Db.Scalar<string>($"select effect_params ->> 'op' from public.spell_casts where id = '{cast}' and effect_kind = 'roll_pair_transform'"));
    }

    [Fact]
    public async Task Casting_refuses_a_closed_round_and_a_missing_one()
    {
        var t = await Round("closed");
        await Give("Yorkshire Terror", t.Guest);

        var closed = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId });
        var missing = await Cast(t.Guest, Guid.NewGuid(), new { });

        Assert.Equal((HttpStatusCode.Conflict, "round_not_open_for_casting"), (closed.StatusCode, await Code(closed)));
        Assert.Equal((HttpStatusCode.NotFound, "round_not_found"), (missing.StatusCode, await Code(missing)));
    }

    [Fact]
    public async Task Bitter_Leech_records_its_three_round_active_effect_through_the_bridge()
    {
        var t = await Round();
        await Give("Bitter Leech", t.Guest);

        var cast = CastIdOf(await Json(await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId })));

        Assert.Equal(3, await api.Db.Scalar<int>($"select rounds_remaining from public.spell_active_effects where source_cast_id = '{cast}' and target_player_id = '{t.Starter.PlayerId}'"));
    }

    [Fact]
    public async Task A_declared_number_writes_its_one_round_sentinel()
    {
        var t = await Round();
        await Give("Inscribed Saucer", t.Guest);

        var bad = await Cast(t.Guest, t.Round, new { declaredNumber = 0 });
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_declared_number"), (bad.StatusCode, await Code(bad)));

        var cast = CastIdOf(await Json(await Cast(t.Guest, t.Round, new { declaredNumber = 13 })));
        Assert.Equal(13, await api.Db.Scalar<int>($"select (effect_params ->> 'number')::int from public.spell_active_effects where source_cast_id = '{cast}' and rounds_remaining = 1"));
    }

    [Fact]
    public async Task Wild_Brew_Surge_logs_its_d6_branch()
    {
        var t = await Round();
        var instance = await Give("Wild Brew Surge", t.Guest);

        var res = await Cast(t.Guest, t.Round, new { });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var branch = await api.Db.Scalar<int>($"select (cast_inputs ->> 'branch')::int from public.spell_casts where card_instance_id = '{instance}' and effect_kind = 'wild_dispatch'");
        Assert.InRange(branch, 1, 6);
    }

    [Fact]
    public async Task Genie_tags_its_rows_with_the_card_it_invoked()
    {
        var t = await Round();
        var genie = await Give("Genie in the Teapot", t.Guest);
        await Give("Yorkshire Terror", null);

        var res = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId, invokedCardName = "Yorkshire Terror" });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Yorkshire Terror", await api.Db.Scalar<string>($"select cast_inputs ->> 'invoked_card' from public.spell_casts where card_instance_id = '{genie}' and effect_kind = 'forced_reroll'"));
    }

    [Fact]
    public async Task A_compelled_Action_cast_in_the_Compelled_Cast_step_counts_toward_Brewmageddon()
    {
        var t = await Round("closed");
        var instance = await Give("Yorkshire Terror", t.Guest);
        var bm = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params, target_role, cast_inputs)
            select '{{bm}}', '{{t.Round}}', '{{t.Starter.PlayerId}}', sdi.id, 'compel_cast', '{}', 'TABLE',
                   jsonb_build_object('compelled', jsonb_build_array(jsonb_build_object(
                     'player_id', '{{t.Guest.PlayerId}}', 'card_instance_id', '{{instance}}', 'casting_time', 'A')))
              from public.spell_deck_instances sdi join public.spell_cards sc on sc.id = sdi.card_id
             where sc.name = 'Brewmageddon' limit 1;
            """);

        var deferred = await Cast(t.Guest, t.Round, new { });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "compelled_cast_required"), (deferred.StatusCode, await Code(deferred)));

        var res = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(bm.ToString(), await api.Db.Scalar<string>($"select cast_inputs ->> 'compelled_by' from public.spell_casts where id = '{CastIdOf(await Json(res))}'"));
    }

    [Fact]
    public async Task A_negated_Brewmageddon_compels_nothing_so_the_cast_is_not_stamped()
    {
        // _rr_finish_compelled_cast (ported at #664) skips a negated Brewmageddon, as _compelled_outstanding did.
        var t = await Round();
        var instance = await Give("Yorkshire Terror", t.Guest);
        await api.Db.Execute($$"""
            insert into public.spell_casts (round_id, caster_id, card_instance_id, effect_kind, effect_params, target_role, negated, cast_inputs)
            select '{{t.Round}}', '{{t.Starter.PlayerId}}', sdi.id, 'compel_cast', '{}', 'TABLE', true,
                   jsonb_build_object('compelled', jsonb_build_array(jsonb_build_object(
                     'player_id', '{{t.Guest.PlayerId}}', 'card_instance_id', '{{instance}}', 'casting_time', 'A')))
              from public.spell_deck_instances sdi join public.spell_cards sc on sc.id = sdi.card_id
             where sc.name = 'Brewmageddon' limit 1;
            """);

        var res = await Cast(t.Guest, t.Round, new { targetPlayerId = t.Starter.PlayerId });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Null(await api.Db.Scalar<string>($"select cast_inputs ->> 'compelled_by' from public.spell_casts where id = '{CastIdOf(await Json(res))}'"));
    }

    // ---- end_active_effect

    /// <summary>A live active effect of <paramref name="card"/> on the starter, cast by the starter in this round's room.</summary>
    private async Task<Guid> EffectOn(Table t, string card, string ep, bool undispellable = false)
    {
        var cast = Guid.NewGuid();
        var effect = Guid.NewGuid();
        var instance = await Give(card, null);
        await api.Db.Execute($"""
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{cast}', '{t.Round}', '{t.Starter.PlayerId}', '{instance}', '{t.Starter.PlayerId}', 'brewer_immunity', '{ep}');
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, is_undispellable)
              select '{effect}', '{t.Room}', '{t.Starter.PlayerId}', '{t.Starter.PlayerId}', '{cast}', id, 'brewer_immunity', '{ep}', {(undispellable ? "true" : "false")}
                from public.spell_cards where name = '{card}';
            """);
        return effect;
    }

    private Task<HttpResponseMessage> End(TestUser who, Guid round, Guid effect) =>
        api.Client(api.Token(who)).PostAsync($"/rounds/{round}/active-effects/{effect}/end", null);

    [Fact]
    public async Task Greater_Detox_cannot_dispel_The_Last_Cuppa_and_keeps_the_card()
    {
        var t = await Round();
        var detox = await Give("Greater Detox", t.Guest);
        var effect = await EffectOn(t, "The Last Cuppa", """{"mode": "last_cuppa", "persist": true, "undispellable": true}""", undispellable: true);

        var res = await End(t.Guest, t.Round, effect);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "effect_undispellable"), (res.StatusCode, await Code(res)));
        Assert.Equal("held", await Location(detox));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.spell_casts where effect_kind = 'dispel' and effect_params ->> 'ended_effect_id' = '{effect}'"));
    }

    [Fact]
    public async Task Greater_Detox_ends_a_rare_effect_and_logs_the_dispel()
    {
        var t = await Round();
        var detox = await Give("Greater Detox", t.Guest);
        var effect = await EffectOn(t, "Earl of Earl Grey", """{"mode": "earl", "persist": true}""");

        var res = await End(t.Guest, t.Round, effect);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("in_deck", await Location(detox));
        Assert.Equal(t.Starter.PlayerId, await api.Db.Scalar<string>(
            $"select target_player_id from public.spell_casts where effect_kind = 'dispel' and card_instance_id = '{detox}' and effect_params ->> 'ended_effect_id' = '{effect}'"));
        Assert.Equal(new[] { (await Json(res)).GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(t.Room));
    }

    [Fact]
    public async Task A_dispel_refuses_a_missing_effect_and_a_card_that_is_not_a_dispel()
    {
        var t = await Round();
        await Give("Yorkshire Terror", t.Guest);

        var wrongCard = await End(t.Guest, t.Round, Guid.NewGuid());
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "held_card_cannot_dispel"), (wrongCard.StatusCode, await Code(wrongCard)));

        var other = await Round();
        await Give("Greater Detox", other.Guest);
        var missing = await End(other.Guest, other.Round, Guid.NewGuid());
        Assert.Equal((HttpStatusCode.NotFound, "active_effect_not_found"), (missing.StatusCode, await Code(missing)));
    }
}
