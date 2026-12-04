using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>The modifier reads the app made over PostgREST until #662: a room's adjustments (Settings), the recent
/// list (admin page) and the roster's modifier breakdown (SQL <c>get_modifier_breakdown</c>, dropped by 0184).</summary>
public class ModifierAdjustmentReadsHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"mar-{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<Guid> Room()
    {
        var room = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', date '2060-01-01' + {Interlocked.Increment(ref _seq)})");
        return room;
    }

    private async Task<Guid> Adjustment(Guid room, TestUser target, TestUser actor, int delta, string reason, int minutesAgo)
    {
        var id = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.modifier_adjustments (id, room_id, target_player_id, actor_player_id, delta, reason, created_at)
            values ('{id}', '{room}', '{target.PlayerId}', '{actor.PlayerId}', {delta}, '{reason}', now() - interval '{minutesAgo} minutes')
            """);
        return id;
    }

    private Task<string?> Email(TestUser u) => api.Db.Scalar<string>($"select email from public.players where id = '{u.PlayerId}'");

    private async Task<JsonElement> Get(TestUser u, string path)
    {
        var res = await api.Client(api.Token(u)).GetAsync(path);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Every_read_requires_a_token()
    {
        var room = Guid.NewGuid();
        foreach (var path in new[]
                 {
                     $"/rooms/{room}/modifier-adjustments", "/modifier-adjustments/recent",
                     $"/rooms/{room}/players/p/modifier-breakdown",
                 })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task A_rooms_adjustments_list_newest_first_with_both_players_and_only_that_room()
    {
        var target = await User("target");
        var actor = await User("actor");
        var reader = await User("reader");
        await api.Db.Execute($"update public.players set display_name = 'Tess' where id = '{target.PlayerId}'");
        await api.Db.Execute($"update public.players set display_name = null where id = '{actor.PlayerId}'");
        var room = await Room();
        var older = await Adjustment(room, target, actor, 2, "older", 10);
        var newer = await Adjustment(room, target, actor, -1, "newer", 1);
        await Adjustment(await Room(), target, actor, 5, "elsewhere", 0);

        var rows = (await Get(reader, $"/rooms/{room}/modifier-adjustments")).EnumerateArray().ToList();

        Assert.Equal([newer, older], rows.Select(r => r.GetProperty("id").GetGuid()));
        var first = rows[0];
        Assert.Equal(target.PlayerId, first.GetProperty("targetPlayerId").GetString());
        Assert.Equal("Tess", first.GetProperty("targetDisplayName").GetString());
        Assert.Equal(await Email(target), first.GetProperty("targetEmail").GetString());
        Assert.Equal(actor.PlayerId, first.GetProperty("actorPlayerId").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("actorDisplayName").ValueKind);
        Assert.Equal(await Email(actor), first.GetProperty("actorEmail").GetString());
        Assert.Equal(-1, first.GetProperty("delta").GetInt32());
        Assert.Equal("newer", first.GetProperty("reason").GetString());
        Assert.True(first.GetProperty("createdAt").GetDateTime() > rows[1].GetProperty("createdAt").GetDateTime());
    }

    [Fact]
    public async Task The_recent_list_is_newest_first_across_rooms_with_the_room_date_and_honours_the_limit()
    {
        var target = await User("target");
        var actor = await User("actor");
        var reader = await User("reader");
        var a = await Room();
        var b = await Room();
        // In the future, so they sort ahead of rows other tests write.
        var first = await Adjustment(a, target, actor, 1, "a", -10);
        var second = await Adjustment(b, target, actor, 2, "b", -20);

        var rows = (await Get(reader, "/modifier-adjustments/recent?limit=2")).EnumerateArray().ToList();

        Assert.Equal([second, first], rows.Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(b, rows[0].GetProperty("roomId").GetGuid());
        Assert.Equal(await api.Db.Scalar<string>($"select date::text from public.rooms where id = '{b}'"), rows[0].GetProperty("roomDate").GetString());
        Assert.Equal(await Email(actor), rows[0].GetProperty("actorEmail").GetString());
        Assert.Equal(2, rows[0].GetProperty("delta").GetInt32());
    }

    [Fact]
    public async Task The_recent_list_defaults_to_50_and_caps_the_limit()
    {
        var reader = await User("reader");
        Assert.True((await Get(reader, "/modifier-adjustments/recent")).GetArrayLength() <= 50);
        Assert.True((await Get(reader, "/modifier-adjustments/recent?limit=100000")).GetArrayLength() <= 200);
    }

    [Fact]
    public async Task The_breakdown_sums_applied_brewer_gain_adjustments_and_live_spell_deltas_for_one_room()
    {
        var player = await User("player");
        var other = await User("other");
        var reader = await User("reader");
        var room = await Room();
        var elsewhere = await Room();
        var card = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
              values ('{card}', 'card-{card}', 'A', 'SELF', 'common', 'x');
            insert into public.rounds (id, room_id, started_by, status, brewer_id, brewer_modifier_gain, resolved_at) values
              ('{Guid.NewGuid()}', '{room}', '{player.PlayerId}', 'resolved', '{player.PlayerId}', 2, now()),
              ('{Guid.NewGuid()}', '{room}', '{player.PlayerId}', 'resolved', '{player.PlayerId}', 1, now()),
              ('{Guid.NewGuid()}', '{room}', '{player.PlayerId}', 'cancelled', '{player.PlayerId}', 9, null),
              ('{Guid.NewGuid()}', '{room}', '{other.PlayerId}', 'resolved', '{other.PlayerId}', 4, now()),
              ('{Guid.NewGuid()}', '{elsewhere}', '{player.PlayerId}', 'resolved', '{player.PlayerId}', 7, now());
            """);
        await Adjustment(room, player, other, -1, "r", 1);
        await Adjustment(room, other, player, 6, "r", 1);
        await Adjustment(elsewhere, player, other, 8, "r", 1);

        var round = await api.Db.Scalar<Guid>($"select id from public.rounds where room_id = '{room}' and brewer_modifier_gain = 2");
        async Task Cast(string kind, int delta, bool negated = false, int generation = 0)
        {
            var inst = Guid.NewGuid();
            await api.Db.Execute($$"""
                insert into public.spell_deck_instances (id, card_id) values ('{{inst}}', '{{card}}');
                insert into public.spell_casts (round_id, caster_id, card_instance_id, negated, effect_kind, effect_params, target_player_id, generation)
                  values ('{{round}}', '{{other.PlayerId}}', '{{inst}}', {{negated}}, '{{kind}}', '{"delta": {{delta}}}', '{{player.PlayerId}}', {{generation}});
                """);
        }
        await Cast("persistent_modifier_transfer", 3);
        await Cast("persistent_modifier_spend", -1);
        await Cast("persistent_modifier_transfer", 10, negated: true);
        await Cast("persistent_modifier_transfer", 20, generation: 1);

        var b = await Get(reader, $"/rooms/{room}/players/{player.PlayerId}/modifier-breakdown");

        Assert.Equal(3, b.GetProperty("cupsMade").GetInt32());
        Assert.Equal(-1, b.GetProperty("adjustments").GetInt32());
        Assert.Equal(2, b.GetProperty("spellEffects").GetInt32());
        Assert.Equal(await api.Db.Scalar<int>($"select public._rr_spell_modifier_delta('{room}', '{player.PlayerId}', null)"),
            b.GetProperty("spellEffects").GetInt32());
    }

    [Fact]
    public async Task A_player_with_nothing_breaks_down_to_zeros()
    {
        var reader = await User("reader");
        var b = await Get(reader, $"/rooms/{await Room()}/players/{reader.PlayerId}/modifier-breakdown");
        Assert.Equal(0, b.GetProperty("cupsMade").GetInt32());
        Assert.Equal(0, b.GetProperty("adjustments").GetInt32());
        Assert.Equal(0, b.GetProperty("spellEffects").GetInt32());
    }
}
