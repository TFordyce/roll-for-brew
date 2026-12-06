using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#663: room and round reads that were PostgREST calls. Every test owns a room.</summary>
public class RoomReadsHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, Guid Round, TestUser A, TestUser B, TestUser C);

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"rr-{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<Table> Round(string status, string? date = null)
    {
        var (a, b, c) = (await User("a"), await User("b"), await User("c"));
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var day = date is null ? $"date '2041-01-01' + {Interlocked.Increment(ref _seq)}" : date;
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', {day});
            insert into public.room_players (room_id, player_id, modifier) values
              ('{room}', '{a.PlayerId}', 1), ('{room}', '{b.PlayerId}', 3), ('{room}', '{c.PlayerId}', -2);
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at)
              values ('{round}', '{room}', '{a.PlayerId}', '{status}', now() - interval '1 minute',
                      case when '{status}' = 'open' then null else now() end);
            insert into public.round_participants (round_id, player_id) values
              ('{round}', '{a.PlayerId}'), ('{round}', '{b.PlayerId}'), ('{round}', '{c.PlayerId}');
            """);
        return new Table(room, round, a, b, c);
    }

    private Task Roll(Table t, TestUser u, int value) => api.Db.Execute($"""
        insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot)
        values ('{t.Round}', '{u.PlayerId}', 0, {value}, 'in_app', 0)
        """);

    private async Task<HttpResponseMessage> Send(TestUser u, string path) => await api.Client(api.Token(u)).GetAsync(path);

    private async Task<JsonElement> Get(TestUser u, string path)
    {
        var res = await Send(u, path);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static string[] Ids(JsonElement arr, string prop = "playerId") =>
        [.. arr.EnumerateArray().Select(e => e.GetProperty(prop).GetString()!)];

    [Theory]
    [InlineData("/rooms/test")]
    [InlineData("/rounds/recent")]
    [InlineData("/rooms/today/modifiers?ids=x")]
    public async Task Reads_require_a_token(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().GetAsync(path)).StatusCode);

    [Fact]
    public async Task Roster_is_ordered_by_modifier_and_readable_by_anyone()
    {
        var t = await Round("open");
        var outsider = await User("outsider");

        var roster = await Get(outsider, $"/rooms/{t.Room}/roster");

        Assert.Equal([t.B.PlayerId, t.A.PlayerId, t.C.PlayerId], Ids(roster));
        Assert.Equal(3, roster[0].GetProperty("modifier").GetInt32());
        Assert.False(roster[0].GetProperty("isTest").GetBoolean());
    }

    [Fact]
    public async Task Test_room_id_is_the_seeded_test_room()
    {
        var u = await User("tr");
        var expected = await api.Db.Scalar<Guid>("select id from public.rooms where is_test");
        Assert.Equal(expected, (await Get(u, "/rooms/test")).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task Active_round_is_the_open_or_closed_round_or_null()
    {
        var t = await Round("closed");
        var active = (await Get(t.A, $"/rooms/{t.Room}/active-round")).GetProperty("round");
        Assert.Equal(t.Round, active.GetProperty("id").GetGuid());
        Assert.Equal("closed", active.GetProperty("status").GetString());
        Assert.Equal(t.A.PlayerId, active.GetProperty("startedBy").GetString());

        await api.Db.Execute($"update public.rounds set status = 'resolved', resolved_at = now() where id = '{t.Round}'");
        Assert.Equal(JsonValueKind.Null, (await Get(t.A, $"/rooms/{t.Room}/active-round")).GetProperty("round").ValueKind);
    }

    [Fact]
    public async Task Round_summary_or_404()
    {
        var t = await Round("open");
        Assert.Equal(t.Room, (await Get(t.B, $"/rounds/{t.Round}")).GetProperty("roomId").GetGuid());

        var res = await Send(t.B, $"/rounds/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("round_not_found", await Code(res));
    }

    [Fact]
    public async Task Has_rolls_needs_the_caller_in_the_rounds_room()
    {
        var t = await Round("closed");
        Assert.False((await Get(t.A, $"/rounds/{t.Round}/has-rolls")).GetProperty("hasAnyRolls").GetBoolean());
        await Roll(t, t.B, 12);
        Assert.True((await Get(t.A, $"/rounds/{t.Round}/has-rolls")).GetProperty("hasAnyRolls").GetBoolean());

        var outsider = await User("absent", admin: true);
        var refused = await Send(outsider, $"/rounds/{t.Round}/has-rolls");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("not_present_in_round_room", await Code(refused));

        Assert.Equal(HttpStatusCode.NotFound, (await Send(t.A, $"/rounds/{Guid.NewGuid()}/has-rolls")).StatusCode);
    }

    [Fact]
    public async Task Layer_rollers_are_who_is_expected_and_who_has_rolled()
    {
        var t = await Round("closed");
        await Roll(t, t.C, 7);
        await api.Db.Execute($"update public.round_participants set excluded_at = now() where round_id = '{t.Round}' and player_id = '{t.B.PlayerId}'");

        var body = await Get(t.A, $"/rounds/{t.Round}/layers/0/rollers");

        Assert.Equal(0, body.GetProperty("layer").GetInt32());
        Assert.Equal(new[] { t.A.PlayerId, t.C.PlayerId }.Order(StringComparer.Ordinal),
            body.GetProperty("expectedRollerIds").EnumerateArray().Select(e => e.GetString()!));
        Assert.Equal([t.C.PlayerId], body.GetProperty("rolledIds").EnumerateArray().Select(e => e.GetString()!));
    }

    [Fact]
    public async Task Recent_rounds_list_newest_first_with_starter_brewer_and_room_date()
    {
        var t = await Round("open", "date '2049-06-30'");
        var u = await User("lister");
        await api.Db.Execute($"update public.players set display_name = 'Brewer B' where id = '{t.B.PlayerId}'");
        await api.Db.Execute($"update public.rounds set status = 'resolved', resolved_at = now(), started_at = now() + interval '1 day', brewer_id = '{t.B.PlayerId}', cups_made = 3 where id = '{t.Round}'");
        var t2 = await Round("open");
        await api.Db.Execute($"update public.rounds set started_at = now() + interval '2 days' where id = '{t2.Round}'");

        var rows = await Get(u, "/rounds/recent?limit=2");

        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(t2.Round, rows[0].GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("brewerEmail").ValueKind);
        var resolved = rows[1];
        Assert.Equal(t.Round, resolved.GetProperty("id").GetGuid());
        Assert.Equal("2049-06-30", resolved.GetProperty("roomDate").GetString());
        Assert.Equal("Brewer B", resolved.GetProperty("brewerDisplayName").GetString());
        Assert.Equal(3, resolved.GetProperty("cupsMade").GetInt32());
        Assert.NotNull(resolved.GetProperty("startedByEmail").GetString());
    }

    [Fact]
    public async Task Todays_modifiers_default_to_zero_outside_todays_room()
    {
        var t = await Round("open", "(now() at time zone 'Europe/London')::date");
        var stranger = await User("stranger");

        var rows = await Get(t.A, $"/rooms/today/modifiers?ids={t.B.PlayerId}&ids={stranger.PlayerId}&ids={t.C.PlayerId}");

        var byId = rows.EnumerateArray().ToDictionary(r => r.GetProperty("playerId").GetString()!, r => r.GetProperty("modifier").GetInt32());
        Assert.Equal(3, byId.Count);
        Assert.Equal(3, byId[t.B.PlayerId]);
        Assert.Equal(-2, byId[t.C.PlayerId]);
        Assert.Equal(0, byId[stranger.PlayerId]);
    }
}
