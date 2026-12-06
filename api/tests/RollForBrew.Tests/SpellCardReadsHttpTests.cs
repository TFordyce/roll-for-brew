using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#663: the spell card catalog, the Test Room's in-deck cards and a Spell Collection.</summary>
public class SpellCardReadsHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"scr-{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<HttpResponseMessage> Send(TestUser u, string path) => await api.Client(api.Token(u)).GetAsync(path);

    private async Task<JsonElement> Get(TestUser u, string path)
    {
        var res = await Send(u, path);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private Task<Guid> Card(int nth) => api.Db.Scalar<Guid>($"select id from public.spell_cards order by name offset {nth} limit 1");

    private Task<Guid> TestRoom() => api.Db.Scalar<Guid>("select id from public.rooms where is_test");

    /// <summary>A draw of <paramref name="card"/> by <paramref name="player"/>, and optionally a cast
    /// of it in a resolved round of a real (or test) room.</summary>
    private async Task Drew(TestUser player, Guid card, bool cast = false, bool negated = false, bool testRoom = false)
    {
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location) values ('{instance}', '{card}', 'benched');
            insert into public.spell_draws (player_id, card_instance_id, trigger) values ('{player.PlayerId}', '{instance}', 'nat20');
            """);
        if (!cast) return;
        var room = testRoom ? await TestRoom() : Guid.NewGuid();
        var round = Guid.NewGuid();
        if (!testRoom)
            await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', date '2042-01-01' + {Interlocked.Increment(ref _seq)})");
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at)
              values ('{round}', '{room}', '{player.PlayerId}', 'resolved', now() - interval '2 hours', now() - interval '2 hours', now() - interval '1 hour');
            insert into public.spell_casts (round_id, caster_id, card_instance_id, effect_kind, effect_params, negated)
              values ('{round}', '{player.PlayerId}', '{instance}', 'dice_modifier', '{"{}"}', {(negated ? "true" : "false")});
            """);
    }

    private static JsonElement Entry(JsonElement list, Guid card) =>
        list.EnumerateArray().Single(e => e.GetProperty("cardId").GetGuid() == card);

    [Fact]
    public async Task Catalog_is_every_card_by_tier_then_name()
    {
        var u = await User("catalog");
        var cards = await Get(u, "/spell-cards");

        Assert.Equal(await api.Db.Scalar<long>("select count(*) from public.spell_cards"), cards.GetArrayLength());
        var order = await api.Db.Scalar<string>("select string_agg(id::text, ',' order by tier, name) from public.spell_cards");
        Assert.Equal(order, string.Join(',', cards.EnumerateArray().Select(c => c.GetProperty("cardId").GetGuid().ToString())));
        Assert.Equal("4th", cards[0].GetProperty("edition").GetString());
    }

    [Fact]
    public async Task In_deck_cards_are_admin_and_test_room_only()
    {
        var admin = await User("admin", admin: true);
        var plain = await User("plain");
        var testRoom = await TestRoom();

        var refused = await Send(plain, $"/rooms/{testRoom}/in-deck-spell-cards");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("admin_required_in_deck_cards", await Code(refused));

        var realRoom = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{realRoom}', date '2043-01-01')");
        var notTest = await Send(admin, $"/rooms/{realRoom}/in-deck-spell-cards");
        Assert.Equal(HttpStatusCode.Conflict, notTest.StatusCode);
        Assert.Equal("in_deck_cards_test_room_only", await Code(notTest));

        var cards = await Get(admin, $"/rooms/{testRoom}/in-deck-spell-cards");
        Assert.Equal(await api.Db.Scalar<long>("select count(*) from public.spell_deck_instances where location = 'in_deck'"), cards.GetArrayLength());
    }

    [Fact]
    public async Task Collection_hides_undrawn_details_and_skips_test_players()
    {
        var owner = await User("owner");
        var viewer = await User("viewer");
        var biscuit = await Card(0);
        await Drew(owner, biscuit);
        await Drew(owner, biscuit);

        var seen = await Get(viewer, $"/players/{owner.PlayerId}/spell-collection");

        Assert.Equal(await api.Db.Scalar<long>("select count(*) from public.spell_cards"), seen.GetArrayLength());
        var drawn = Entry(seen, biscuit);
        Assert.Equal(2, drawn.GetProperty("drawCount").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, drawn.GetProperty("effectText").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, drawn.GetProperty("castingTime").ValueKind);
        var undrawn = seen.EnumerateArray().First(e => e.GetProperty("cardId").GetGuid() != biscuit);
        Assert.Equal(0, undrawn.GetProperty("drawCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, undrawn.GetProperty("effectText").ValueKind);
        Assert.Equal(JsonValueKind.Null, undrawn.GetProperty("target").ValueKind);

        var testPlayer = await api.Db.Scalar<string>("select id from public.players where is_test limit 1");
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location) values ('{instance}', '{biscuit}', 'benched');
            insert into public.spell_draws (player_id, card_instance_id, trigger) values ('{testPlayer}', '{instance}', 'nat20');
            """);
        Assert.Equal(0, Entry(await Get(viewer, $"/players/{testPlayer}/spell-collection"), biscuit).GetProperty("drawCount").GetInt32());
    }

    [Fact]
    public async Task Rating_and_eligibility_are_the_viewers_own()
    {
        var owner = await User("rater");
        var other = await User("browser");
        var cast = await Card(1);
        var negated = await Card(2);
        var inTest = await Card(3);
        await Drew(owner, cast, cast: true);
        await Drew(owner, negated, cast: true, negated: true);
        await Drew(owner, inTest, cast: true, testRoom: true);
        await api.Db.Execute($"insert into public.spell_card_ratings (card_id, rater_player_id, score) values ('{cast}', '{owner.PlayerId}', 4)");

        var mine = await Get(owner, $"/players/{owner.PlayerId}/spell-collection");
        Assert.True(Entry(mine, cast).GetProperty("isCastEligible").GetBoolean());
        Assert.Equal(4, Entry(mine, cast).GetProperty("myRating").GetInt32());
        Assert.False(Entry(mine, negated).GetProperty("isCastEligible").GetBoolean());
        Assert.False(Entry(mine, inTest).GetProperty("isCastEligible").GetBoolean());

        var theirs = await Get(other, $"/players/{owner.PlayerId}/spell-collection");
        Assert.False(Entry(theirs, cast).GetProperty("isCastEligible").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Entry(theirs, cast).GetProperty("myRating").ValueKind);
    }

    [Fact]
    public async Task A_rating_outlives_its_casts_round_but_eligibility_goes()
    {
        var rater = await User("orphan");
        var card = await Card(4);
        await Drew(rater, card, cast: true);
        await api.Db.Execute($"insert into public.spell_card_ratings (card_id, rater_player_id, score) values ('{card}', '{rater.PlayerId}', 4)");
        Assert.True(Entry(await Get(rater, $"/players/{rater.PlayerId}/spell-collection"), card).GetProperty("isCastEligible").GetBoolean());

        await api.Db.Execute($"delete from public.rounds where id in (select round_id from public.spell_casts where caster_id = '{rater.PlayerId}')");

        var after = Entry(await Get(rater, $"/players/{rater.PlayerId}/spell-collection"), card);
        Assert.Equal(4, after.GetProperty("myRating").GetInt32());
        Assert.False(after.GetProperty("isCastEligible").GetBoolean());
    }
}
