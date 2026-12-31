using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 5b (#556): rolling or entering a Pending Spell Die, the Tea Party
/// Revolt pick and a Courage Token spend over HTTP, against real Postgres, so the reaction-poll
/// bridge runs for real and the SQL reads that stay (the Revolt hold, the unspent-token read)
/// see what C# wrote. Every test owns a room.</summary>
public class SpellDiceHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, TestUser Starter, TestUser Guest, Guid Round);

    private async Task<TestUser> User(string tag) => await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}");

    /// <summary>A room with a round the starter and guest declared into.</summary>
    private async Task<Table> Round(string status = "closed")
    {
        var starter = await User("starter");
        var guest = await User("guest");
        var room = Guid.NewGuid();
        var day = new DateOnly(2034, 1, 1).AddDays(Interlocked.Increment(ref _seq));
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

    private Task Rolled(Table t, int starter, int guest) => api.Db.Execute($"""
        insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
          ('{t.Round}', '{t.Starter.PlayerId}', 0, {starter}, 'in_app', 0), ('{t.Round}', '{t.Guest.PlayerId}', 0, {guest}, 'in_app', 0);
        """);

    /// <summary>A cast row of <paramref name="card"/> by <paramref name="caster"/>, on a fresh deck instance.</summary>
    private async Task<Guid> CastRow(Table t, string card, TestUser caster, string? target, string kind, string ep, string inputs = "{}", string role = "TARGET")
    {
        var instance = Guid.NewGuid();
        var cast = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location) select '{instance}', id, 'in_deck' from public.spell_cards where name = '{card}';
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params, cast_inputs, target_role)
              values ('{cast}', '{t.Round}', '{caster.PlayerId}', '{instance}', {(target is null ? "null" : $"'{target}'")}, false, '{kind}', '{ep}', '{inputs}', '{role}');
            """);
        return cast;
    }

    private HttpClient As(TestUser who) => api.Client(api.Token(who));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string)> Refusal(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    private Task<int?> DiceRoll(Guid cast) =>
        api.Db.Scalar<int?>($"select (cast_inputs ->> 'dice_roll')::int from public.spell_casts where id = '{cast}'");

    [Fact]
    public async Task Requires_a_token()
    {
        var res = await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/courage-tokens/spend", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // ---- Pending Spell Dice

    [Fact]
    public async Task The_affected_player_rolls_their_pending_die_in_app_and_it_is_announced()
    {
        var t = await Round();
        var die = await CastRow(t, "Six Sugars", t.Starter, t.Guest.PlayerId, "dice_modifier", """{"dice": "2d4", "sign": 1}""");

        var other = await As(t.Starter).PostAsync($"/rounds/{t.Round}/casts/{die}/die/roll", null);
        Assert.Equal((HttpStatusCode.Forbidden, "not_die_target"), await Refusal(other));

        var res = await As(t.Guest).PostAsync($"/rounds/{t.Round}/casts/{die}/die/roll", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        var value = body.GetProperty("value").GetInt32();
        Assert.InRange(value, 2, 8);
        Assert.Equal(value, await DiceRoll(die));
        Assert.Equal(new[] { body.GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(t.Room));

        var again = await As(t.Guest).PostAsync($"/rounds/{t.Round}/casts/{die}/die/roll", null);
        Assert.Equal((HttpStatusCode.Conflict, "no_pending_spell_die"), await Refusal(again));
    }

    [Fact]
    public async Task A_manual_die_total_must_be_one_the_dice_can_show()
    {
        var t = await Round();
        var die = await CastRow(t, "Six Sugars", t.Starter, t.Guest.PlayerId, "dice_modifier", """{"dice": "1d6", "sign": -1}""");

        Task<HttpResponseMessage> Put(int? value, Guid? round = null) =>
            As(t.Guest).PutAsync($"/rounds/{round ?? t.Round}/casts/{die}/die", JsonContent.Create(new { value }));

        var low = await Put(0);
        var lowBody = await Json(low);
        Assert.Equal((HttpStatusCode.BadRequest, "die_value_out_of_range"), (low.StatusCode, lowBody.GetProperty("code").GetString()));
        Assert.Equal("resolve_pending_spell_die_manual: value must be between 1 and 6", lowBody.GetProperty("detail").GetString());
        Assert.Equal((HttpStatusCode.BadRequest, "die_value_out_of_range"), await Refusal(await Put(7)));
        Assert.Equal((HttpStatusCode.NotFound, "cast_not_found"), await Refusal(await Put(3, Guid.NewGuid())));
        Assert.Null(await DiceRoll(die));

        var ok = await Put(6);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(6, await DiceRoll(die));
    }

    [Fact]
    public async Task Layer_0_stays_incomplete_until_the_pending_die_is_rolled()
    {
        // spell-cards-compound.test.ts (parity audit row for #556).
        var t = await Round();
        await Rolled(t, 10, 12);
        var die = await CastRow(t, "Six Sugars", t.Starter, t.Guest.PlayerId, "dice_modifier", """{"dice": "1d4", "sign": 1}""");
        var held = await Json(await Advance(t));
        Assert.Equal(("noop", "layer_incomplete"), (held.GetProperty("outcome").GetString(), held.GetProperty("reason").GetString()));

        Assert.Equal(HttpStatusCode.OK, (await As(t.Guest).PutAsync($"/rounds/{t.Round}/casts/{die}/die", JsonContent.Create(new { value = 3 }))).StatusCode);

        Assert.Equal("windowOpened", (await Json(await Advance(t))).GetProperty("outcome").GetString());
    }

    private Task<HttpResponseMessage> Advance(Table t) => As(t.Starter).PostAsync($"/rounds/{t.Round}/advance", null);

    // ---- Tea Party Revolt pick

    /// <summary>What _revolt_pick_outstanding read (dropped at #665).</summary>
    private static string RevoltPickOutstanding(Table t) =>
        $"exists (select 1 from public.spell_casts where round_id = '{t.Round}' and effect_kind = 'tea_maker_override'"
        + " and effect_params ->> 'picker' = 'lowest_roller' and not negated and target_player_id is null"
        + " and not (cast_inputs ? 'revolt_pick_abandoned'))";

    private Task<Guid> Revolt(Table t, TestUser caster) =>
        CastRow(t, "Tea Party Revolt", caster, null, "tea_maker_override", """{"mode": "chosen", "picker": "lowest_roller"}""", role: "TABLE");

    [Fact]
    public async Task The_lowest_roller_picks_who_brews_once_the_dice_are_final()
    {
        var t = await Round();
        await Rolled(t, 15, 3);
        var revolt = await Revolt(t, t.Starter);
        Assert.True(await api.Db.Scalar<bool>($"select {RevoltPickOutstanding(t)}"));
        // Nobody holds a Reaction card, so the window opens and closes at once and the round waits on the pick.
        var held = (await Json(await Advance(t))).GetProperty("finalization");
        Assert.Equal(("noop", "revolt_pick_pending"), (held.GetProperty("outcome").GetString(), held.GetProperty("reason").GetString()));
        var broadcasts = (await api.Db.RoomChangedVersions(t.Room)).Length;

        Task<HttpResponseMessage> Pick(TestUser who, string target) =>
            As(who).PutAsync($"/rounds/{t.Round}/revolt-pick", JsonContent.Create(new { targetPlayerId = target }));

        Assert.Equal((HttpStatusCode.Forbidden, "not_revolt_picker"), await Refusal(await Pick(t.Starter, t.Guest.PlayerId)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "invalid_cast_target"), await Refusal(await Pick(t.Guest, "nobody")));

        var res = await Pick(t.Guest, t.Starter.PlayerId);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(1, await api.Db.Scalar<long>(
                $"select count(*) from public.spell_casts where id = '{revolt}' and target_player_id = '{t.Starter.PlayerId}' and cast_inputs ->> 'revolt_picked_by' = '{t.Guest.PlayerId}'"));
        Assert.False(await api.Db.Scalar<bool>($"select {RevoltPickOutstanding(t)}"));
        Assert.Equal(new[] { (await Json(res)).GetProperty("version").GetInt64() }, (await api.Db.RoomChangedVersions(t.Room)).Skip(broadcasts));

        Assert.Equal((HttpStatusCode.Conflict, "no_revolt_pick_outstanding"), await Refusal(await Pick(t.Guest, t.Starter.PlayerId)));

        var done = await Json(await Advance(t));
        Assert.Equal(("brewer", t.Starter.PlayerId), (done.GetProperty("outcome").GetString(), done.GetProperty("brewerId").GetString()));
    }

    [Fact]
    public async Task The_pick_waits_for_every_roll_and_a_closed_round()
    {
        var open = await Round("open");
        await Revolt(open, open.Starter);
        var early = await As(open.Guest).PutAsync($"/rounds/{open.Round}/revolt-pick", JsonContent.Create(new { targetPlayerId = open.Starter.PlayerId }));
        Assert.Equal((HttpStatusCode.Conflict, "round_not_open_for_casting"), await Refusal(early));

        var t = await Round();
        await Revolt(t, t.Starter);
        await api.Db.Execute($"insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values ('{t.Round}', '{t.Guest.PlayerId}', 0, 2, 'in_app', 0)");
        var res = await As(t.Guest).PutAsync($"/rounds/{t.Round}/revolt-pick", JsonContent.Create(new { targetPlayerId = t.Starter.PlayerId }));
        Assert.Equal((HttpStatusCode.Conflict, "revolt_picker_not_ready"), await Refusal(res));
    }

    // ---- Courage Token spend

    /// <summary>A Liquid Courage gift to <paramref name="recipient"/> in this round: the cast and its token effect.</summary>
    private async Task<Guid> Gift(Table t, TestUser giver, TestUser recipient)
    {
        var gift = await CastRow(t, "Liquid Courage", giver, recipient.PlayerId, "courage_token", """{"dice": "1d6"}""");
        await api.Db.Execute($$"""
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params)
            select '{{t.Room}}', '{{recipient.PlayerId}}', '{{giver.PlayerId}}', '{{gift}}', id, 'courage_token', '{"dice": "1d6"}'
              from public.spell_cards where name = 'Liquid Courage';
            """);
        return gift;
    }

    private async Task<Guid> OpenWindow(Table t, int layer = 0)
    {
        var window = Guid.NewGuid();
        await api.Db.Execute($"insert into public.spell_reaction_windows (id, round_id, layer) values ('{window}', '{t.Round}', {layer})");
        return window;
    }

    private Task<HttpResponseMessage> Spend(TestUser who, Guid round) => As(who).PostAsync($"/rounds/{round}/courage-tokens/spend", null);

    [Fact]
    public async Task A_spend_writes_a_pending_die_on_the_gift_and_bumps_or_closes_the_poll()
    {
        var t = await Round();
        await Rolled(t, 8, 11);
        var gift = await Gift(t, t.Starter, t.Guest);
        var window = await OpenWindow(t);
        var poll = await api.Db.Scalar<int>($"select poll_round from public.spell_reaction_windows where id = '{window}'");

        var res = await Spend(t.Guest, t.Round);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        var cast = body.GetProperty("castId").GetGuid();
        Assert.Equal(1, await api.Db.Scalar<long>($"""
            select count(*) from public.spell_casts
             where id = '{cast}' and caster_id = '{t.Guest.PlayerId}' and target_player_id = '{t.Guest.PlayerId}'
               and effect_kind = 'dice_modifier' and effect_params ->> 'dice' = '1d6' and target_role = 'CASTER'
               and reaction_window_id = '{window}' and cast_inputs ->> 'courage_token_cast_id' = '{gift}'
               and not (cast_inputs ? 'dice_roll')
               and card_instance_id = (select card_instance_id from public.spell_casts where id = '{gift}')
            """));
        // The poll moved on (C# since #558), and with nobody left holding a Reaction the window closed.
        Assert.Equal(poll + 1, await api.Db.Scalar<int>($"select poll_round from public.spell_reaction_windows where id = '{window}'"));
        Assert.Equal("closed", await api.Db.Scalar<string>($"select status from public.spell_reaction_windows where id = '{window}'"));
        // The gift is spent: no live token is left (_unspent_courage_tokens, dropped at #665).
        Assert.Equal(0, await api.Db.Scalar<long>($"""
            select count(*) from public.spell_active_effects e
             where e.effect_kind = 'courage_token' and e.target_player_id = '{t.Guest.PlayerId}'
               and not exists (select 1 from public.spell_casts sp
                                where sp.cast_inputs ->> 'courage_token_cast_id' = e.source_cast_id::text and not sp.negated)
            """));
        Assert.Equal(body.GetProperty("version").GetInt64(), (await api.Db.RoomChangedVersions(t.Room))[^1]);

        // The spend is a Pending Spell Die the spender rolls through the same endpoint.
        var roll = await As(t.Guest).PostAsync($"/rounds/{t.Round}/casts/{cast}/die/roll", null);
        Assert.Equal(HttpStatusCode.OK, roll.StatusCode);
        Assert.InRange((int)(await DiceRoll(cast))!, 1, 6);
    }

    [Fact]
    public async Task A_spend_refuses_outside_a_Layer_0_window_or_without_a_token()
    {
        var t = await Round();
        await Gift(t, t.Starter, t.Guest);
        Assert.Equal((HttpStatusCode.Conflict, "no_open_reaction_window"), await Refusal(await Spend(t.Guest, t.Round)));

        await OpenWindow(t);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "no_courage_token_play"), await Refusal(await Spend(t.Guest, t.Round)));
        await Rolled(t, 8, 11);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "no_courage_token_play"), await Refusal(await Spend(t.Starter, t.Round)));

        var tie = await Round();
        await Gift(tie, tie.Starter, tie.Guest);
        await OpenWindow(tie, layer: 1);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "no_courage_token_play"), await Refusal(await Spend(tie.Guest, tie.Round)));
        Assert.Equal((HttpStatusCode.NotFound, "round_not_found"), await Refusal(await Spend(tie.Guest, Guid.NewGuid())));
    }
}
