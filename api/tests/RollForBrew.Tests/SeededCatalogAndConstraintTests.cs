using Npgsql;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// #666: the seeded spell catalog and the data-shape constraints, ported from the TS integration suite when it was
/// cut to the smoke set. Those tests read and wrote through PostgREST as the service role. Here they run on the
/// Testcontainers database the migrations build. The parity audit lists each one under "Retired at #666".
/// </summary>
public class SeededCatalogAndConstraintTests : IAsyncLifetime
{
    private TestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await TestPostgres.CreateDatabase();
    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private Task<string?> Text(string sql) => _db.Scalar<string>(sql);

    /// <summary>The effect rows of one card, as canonical jsonb text ordered by role and kind.</summary>
    private Task<string?> Effects(string card) => Text($"""
        select jsonb_agg(jsonb_build_object('target_role', e.target_role, 'effect_kind', e.effect_kind, 'effect_params', e.effect_params)
                         order by e.target_role, e.effect_kind)::text
          from public.spell_card_effects e join public.spell_cards c on c.id = e.card_id
         where c.name = '{card.Replace("'", "''")}'
        """);

    private async Task<string?> Json(string json) => await Text($"select '{json}'::jsonb::text");

    private async Task<PostgresException> Rejects(string sql)
    {
        var e = await Assert.ThrowsAsync<PostgresException>(() => _db.Execute(sql));
        return e;
    }

    [Fact]
    public async Task The_catalog_is_71_cards_in_the_documented_tier_split_with_one_deck_instance_each()
    {
        Assert.Equal("common=22,epic=14,rare=35", await Text(
            "select string_agg(tier || '=' || n, ',' order by tier) from (select tier::text, count(*) n from public.spell_cards group by tier) t"));
        Assert.Equal(71L, await _db.Scalar<long>("select count(*) from public.spell_deck_instances"));
        Assert.Equal(0L, await _db.Scalar<long>(
            "select count(*) from (select card_id from public.spell_deck_instances group by card_id having count(*) <> 1) d"));
        Assert.Equal(0L, await _db.Scalar<long>(
            "select count(*) from public.spell_cards c where not exists (select 1 from public.spell_deck_instances i where i.card_id = c.id)"));
    }

    [Fact]
    public async Task Yorkshire_Terror_is_the_only_benched_card() =>
        Assert.Equal("Yorkshire Terror", await Text("""
            select string_agg(c.name, ',') from public.spell_deck_instances i join public.spell_cards c on c.id = i.card_id
             where i.location = 'benched'
            """));

    [Theory]
    [InlineData("Bes-Tea")]
    [InlineData("Tea Leaf")]
    [InlineData("Spillage")]
    public async Task The_card_is_drawable_in_the_deck_and_unheld(string card)
    {
        Assert.Equal("in_deck|", await Text($"""
            select i.location || '|' || coalesce(i.held_by_player, '')
              from public.spell_deck_instances i join public.spell_cards c on c.id = i.card_id where c.name = '{card}'
            """));
    }

    [Theory]
    [InlineData("Brew IOU", """[{"target_role":"TARGET","effect_kind":"tea_maker_override","effect_params":{"mode":"chosen","creates_brew_debt":true}}]""")]
    [InlineData("Last Drip", """[{"target_role":"TABLE","effect_kind":"tea_maker_override","effect_params":{"mode":"prev_round_highest","modifier_gain":0}}]""")]
    [InlineData("Loaf of Lipton", """[{"target_role":"CASTER","effect_kind":"tea_maker_override","effect_params":{"mode":"chosen","modifier_gain_multiplier":2,"exempt_from_rolling":true}}]""")]
    [InlineData("PG Tipped", """[{"target_role":"TARGET","effect_kind":"tea_maker_override","effect_params":{"mode":"conditional_chosen","condition":"target_below_caster","modifier_gain":0}}]""")]
    [InlineData("Tea Cosy", """[{"target_role":"CASTER","effect_kind":"brewer_immunity","effect_params":{"mode":"tea_cosy","exempt_from_rolling":true}}]""")]
    [InlineData("Cloud of Cream", """[{"target_role":"CASTER","effect_kind":"targeting_skip","effect_params":{}}]""")]
    [InlineData("Yorkshire Terror", """[{"target_role":"TARGET","effect_kind":"forced_reroll","effect_params":{}}]""")]
    public async Task The_card_carries_exactly_its_catalog_effect_rows(string card, string expected)
    {
        Assert.Equal(await Json(expected), await Effects(card));
    }

    [Fact]
    public async Task Saving_Steep_is_one_contested_negate_with_a_backfire()
    {
        Assert.Equal(await Json("""[{"effect_kind":"contested_negate","effect_params":{"dc":10,"backfire":true}}]"""), await Text("""
            select jsonb_agg(jsonb_build_object('effect_kind', e.effect_kind, 'effect_params', e.effect_params))::text
              from public.spell_card_effects e join public.spell_cards c on c.id = e.card_id where c.name = 'Saving Steep'
            """));
    }

    [Theory]
    [InlineData("Cloud of Cream", 2)]
    [InlineData("Tea Cosy", 1)]
    [InlineData("Jinxed Biscuit", 3)]
    [InlineData("Cast-Iron Kettle", 5)]
    [InlineData("Bag for Life", null)]
    [InlineData("Eternal Steep", null)]
    public async Task The_card_lasts_its_catalog_duration(string card, int? rounds)
    {
        Assert.Equal(rounds?.ToString() ?? "null", await Text(
            $"select coalesce(duration_rounds::text, 'null') from public.spell_cards where name = '{card}'"));
    }

    [Theory]
    [InlineData("Jinxed Biscuit", """{"polarity":["positive"],"domain":["modifier","roll"]}""")]
    [InlineData("Cast-Iron Kettle", """{"polarity":["negative"],"domain":["modifier","roll"]}""")]
    [InlineData("Bag for Life", """{"polarity":["positive","negative"],"domain":["modifier"],"block_copy":true}""")]
    [InlineData("Eternal Steep", """{"polarity":["positive","negative"],"domain":["modifier"],"block_earned_modifier":true}""")]
    public async Task The_ward_card_carries_its_polarity_and_domain(string card, string expectedParams)
    {
        // The TS test matched a subset of the params; this checks the listed keys only, the same way.
        Assert.True(await _db.Scalar<bool>($"""
            select e.effect_kind = 'ward' and e.effect_params @> '{expectedParams}'::jsonb
              from public.spell_card_effects e join public.spell_cards c on c.id = e.card_id where c.name = '{card}'
            """), card);
    }

    [Fact]
    public async Task A_deck_instance_location_outside_the_set_is_a_check_violation()
    {
        var e = await Rejects("update public.spell_deck_instances set location = 'shelf' where id = (select id from public.spell_deck_instances limit 1)");
        Assert.Equal("23514", e.SqlState);
    }

    [Fact]
    public async Task A_tea_maker_override_mode_must_be_in_the_closed_set_on_a_cast_and_in_the_catalog()
    {
        var p = await _db.AddUser("override-mode");
        var room = await _db.Scalar<Guid>("insert into public.rooms (date) values ('2020-03-03') returning id");
        var round = await _db.Scalar<Guid>($"insert into public.rounds (room_id, started_by, status) values ('{room}', '{p.PlayerId}', 'closed') returning id");
        var instance = await _db.Scalar<Guid>("""
            select i.id from public.spell_deck_instances i join public.spell_cards c on c.id = i.card_id where c.name = 'Drip Tray'
            """);
        string Cast(string pars) => $"""
            insert into public.spell_casts (round_id, caster_id, card_instance_id, target_pending, effect_kind, effect_params)
            values ('{round}', '{p.PlayerId}', '{instance}', false, 'tea_maker_override', '{pars}')
            """;

        Assert.Equal("23514", (await Rejects(Cast("""{"mode":"lowest_modifier"}"""))).SqlState);
        Assert.Equal("23514", (await Rejects(Cast("""{"no_modifier_gain":true}"""))).SqlState);
        foreach (var mode in new[] { "highest_modifier", "highest_roll", "chosen", "prev_round_highest", "conditional_chosen" })
            await _db.Execute(Cast($$"""{"mode":"{{mode}}"}"""));

        Assert.Equal("23514", (await Rejects("""
            insert into public.spell_card_effects (card_id, target_role, effect_kind, effect_params)
            select id, 'TABLE', 'tea_maker_override', '{"mode":"lowest_modifier"}' from public.spell_cards where name = 'Drip Tray'
            """)).SqlState);
    }

    [Fact]
    public async Task Rooms_are_one_per_date_and_a_room_keeps_its_own_modifiers()
    {
        var p = await _db.AddUser("room-isolation");
        var a = await _db.Scalar<Guid>("insert into public.rooms (date) values ('2020-01-01') returning id");
        var b = await _db.Scalar<Guid>("insert into public.rooms (date) values ('2020-01-02') returning id");
        await _db.Execute($"insert into public.room_players (room_id, player_id, modifier) values ('{a}', '{p.PlayerId}', 5), ('{b}', '{p.PlayerId}', 0)");
        Assert.Equal("5,0", await Text($"""
            select string_agg(modifier::text, ',' order by r.date) from public.room_players rp join public.rooms r on r.id = rp.room_id
             where rp.player_id = '{p.PlayerId}'
            """));
        Assert.Equal("23505", (await Rejects("insert into public.rooms (date) values ('2020-01-01')")).SqlState);
    }

    [Fact]
    public async Task A_room_has_at_most_one_open_or_closed_round()
    {
        var p = await _db.AddUser("one-active-round");
        var room = await _db.Scalar<Guid>("insert into public.rooms (date) values ('2020-06-15') returning id");
        string Open() => $"insert into public.rounds (room_id, started_by, status) values ('{room}', '{p.PlayerId}', 'open') returning id";
        var first = await _db.Scalar<Guid>(Open());
        Assert.Equal("23505", (await Rejects(Open())).SqlState);
        await _db.Execute($"update public.rounds set status = 'resolved' where id = '{first}'");
        await _db.Scalar<Guid>(Open());
    }

    [Fact]
    public async Task Player_settings_and_usual_drinks_reject_values_outside_their_sets()
    {
        var p = await _db.AddUser("value-sets");
        await Rejects($"insert into public.player_settings (player_id, roll_input_mode) values ('{p.PlayerId}', 'bogus')");
        await Rejects($"insert into public.usual_drinks (player_id, drink_type, milk, sugar) values ('{p.PlayerId}', 'tea', 'Almond', 'None')");
        await Rejects($"insert into public.usual_drinks (player_id, drink_type, milk, sugar) values ('{p.PlayerId}', 'tea', 'Dairy', 'Extra Sweet')");
        await Rejects($"insert into public.usual_drinks (player_id, drink_type, milk, sugar) values ('{p.PlayerId}', 'juice', 'Dairy', 'None')");
    }
}
