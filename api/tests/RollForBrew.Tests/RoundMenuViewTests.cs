using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// #666: <c>round_menu</c> and <c>usual_drinks</c>, ported from <c>usual-order-menu.test.ts</c> when the TS
/// integration suite was cut to the smoke set. The view stays in SQL (ADR 0009) and <c>RoomViewLoader</c> reads it as
/// <c>rfb_api</c>, so here it is read directly. Each test gets its own database.
/// </summary>
public class RoundMenuViewTests : IAsyncLifetime
{
    private TestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await TestPostgres.CreateDatabase();
    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private async Task<(Guid Round, string Starter)> OpenRound(string tag)
    {
        var starter = (await _db.AddUser($"menu-{tag}")).PlayerId;
        var room = await _db.Scalar<Guid>("insert into public.rooms (date) values ('2044-02-02') returning id");
        var round = await _db.Scalar<Guid>($"insert into public.rounds (room_id, started_by, status) values ('{room}', '{starter}', 'open') returning id");
        await Declare(round, starter);
        return (round, starter);
    }

    private Task Declare(Guid round, string player) =>
        _db.Execute($"insert into public.round_participants (round_id, player_id) values ('{round}', '{player}')");

    private Task Usual(string player, string drink, string milk, string sugar, bool decaf = false) =>
        _db.Execute($"insert into public.usual_drinks (player_id, drink_type, milk, sugar, decaf) values ('{player}', '{drink}', '{milk}', '{sugar}', {decaf})");

    private Task Order(Guid round, string player, string drink) =>
        _db.Execute($"insert into public.orders (round_id, player_id, drink_type) values ('{round}', '{player}', '{drink}')");

    private Task<string?> MenuRow(Guid round, string player) => _db.Scalar<string>($"""
        select concat_ws('|', drink_type, coalesce(milk::text, '-'), coalesce(sugar::text, '-'), decaf::text, no_preference_set::text)
          from public.round_menu where round_id = '{round}' and player_id = '{player}'
        """);

    [Fact]
    public async Task Tea_and_coffee_usuals_are_independent_rows_for_one_player()
    {
        var p = (await _db.AddUser("menu-usuals")).PlayerId;
        await Usual(p, "tea", "Dairy", "1 Tsp", decaf: true);
        await Usual(p, "coffee", "Soy", "None");
        Assert.Equal("coffee|Soy|None|false,tea|Dairy|1 Tsp|true", await _db.Scalar<string>($"""
            select string_agg(concat_ws('|', drink_type, milk, sugar, decaf::text), ',' order by drink_type) from public.usual_drinks where player_id = '{p}'
            """));
    }

    [Fact]
    public async Task Each_participants_order_carries_their_current_usual()
    {
        var (round, starter) = await OpenRound("happy");
        var other = (await _db.AddUser("menu-happy-other")).PlayerId;
        await Declare(round, other);
        await Usual(starter, "tea", "Dairy", "1 Tsp", decaf: true);
        await Usual(other, "coffee", "Oat", "None");
        await Order(round, starter, "tea");
        await Order(round, other, "coffee");
        Assert.Equal("tea|Dairy|1 Tsp|true|false", await MenuRow(round, starter));
        Assert.Equal("coffee|Oat|None|false|false", await MenuRow(round, other));
    }

    [Fact]
    public async Task Only_declared_participants_who_ordered_are_on_the_menu()
    {
        var (round, starter) = await OpenRound("members");
        var outsider = (await _db.AddUser("menu-outsider")).PlayerId;
        var silent = (await _db.AddUser("menu-silent")).PlayerId;
        await Declare(round, silent);
        await Order(round, starter, "tea");
        await Order(round, outsider, "tea"); // an Order needs no declare-in (ADR 0004)
        Assert.Equal(starter, await _db.Scalar<string>($"select string_agg(player_id, ',') from public.round_menu where round_id = '{round}'"));
    }

    [Fact]
    public async Task No_usual_for_the_ordered_drink_is_no_preference_set()
    {
        var (round, starter) = await OpenRound("no-usual");
        await Usual(starter, "tea", "Dairy", "1 Tsp");
        await Order(round, starter, "coffee");
        Assert.Equal("coffee|-|-|false|true", await MenuRow(round, starter));
    }

    [Fact]
    public async Task The_usual_is_a_live_join_so_editing_it_after_resolve_changes_the_menu()
    {
        var (round, starter) = await OpenRound("live");
        await Usual(starter, "tea", "Dairy", "1 Tsp");
        await Order(round, starter, "tea");
        await _db.Execute($"update public.rounds set status = 'resolved', closed_at = now(), resolved_at = now(), brewer_id = '{starter}', cups_made = 1 where id = '{round}'");
        Assert.Equal("tea|Dairy|1 Tsp|false|false", await MenuRow(round, starter));
        await _db.Execute($"update public.usual_drinks set milk = 'Soy', sugar = '2 Tsp' where player_id = '{starter}' and drink_type = 'tea'");
        Assert.Equal("tea|Soy|2 Tsp|false|false", await MenuRow(round, starter));
    }
}
