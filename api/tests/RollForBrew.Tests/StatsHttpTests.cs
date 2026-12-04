using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#663: the API reads the <c>stats_*</c> views that the stats and player pages used to
/// read through PostgREST. One database per class, so each test reads its own players' rows.</summary>
public class StatsHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag) => await api.Db.AddUser($"st-{tag}-{Interlocked.Increment(ref _seq)}");

    private async Task<HttpResponseMessage> Send(TestUser u, string path) => await api.Client(api.Token(u)).GetAsync(path);

    private async Task<JsonElement> Get(TestUser u, string path)
    {
        var res = await Send(u, path);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement Row(JsonElement list, string playerId) =>
        list.EnumerateArray().Single(e => e.GetProperty("playerId").GetString() == playerId);

    /// <summary>A resolved round in a real room: <paramref name="brewer"/> brews for
    /// <paramref name="cups"/>, the starter is also a participant, resolved
    /// <paramref name="daysAgo"/> days ago.</summary>
    private async Task<(Guid Room, Guid Round)> Resolved(TestUser starter, TestUser brewer, int cups, int daysAgo = 0)
    {
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', date '2044-01-01' + {Interlocked.Increment(ref _seq)});
            insert into public.room_players (room_id, player_id, modifier) values ('{room}', '{starter.PlayerId}', 2), ('{room}', '{brewer.PlayerId}', 5);
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at, brewer_id, cups_made)
              values ('{round}', '{room}', '{starter.PlayerId}', 'resolved', now() - interval '{daysAgo} days 1 hour',
                      now() - interval '{daysAgo} days 1 hour', now() - interval '{daysAgo} days', '{brewer.PlayerId}', {cups});
            insert into public.round_participants (round_id, player_id) values ('{round}', '{starter.PlayerId}'), ('{round}', '{brewer.PlayerId}');
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot, entered_by_admin)
              values ('{round}', '{starter.PlayerId}', 0, 15, 'manual', 2, true), ('{round}', '{brewer.PlayerId}', 0, 3, 'in_app', 5, false);
            """);
        return (room, round);
    }

    [Theory]
    [InlineData("/stats/cups-made")]
    [InlineData("/stats/rooms")]
    [InlineData("/stats/brew-rating/x")]
    public async Task Reads_require_a_token(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().GetAsync(path)).StatusCode);

    [Fact]
    public async Task An_unknown_window_is_400()
    {
        var u = await User("window");
        var res = await Send(u, "/stats/rounds-lost?window=forever");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("stats_window_invalid", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Leaderboards_read_the_views_for_each_window()
    {
        var starter = await User("starter");
        var brewer = await User("brewer");
        await Resolved(starter, brewer, cups: 4);
        await Resolved(starter, brewer, cups: 2, daysAgo: 60);

        Assert.Equal(6, Row(await Get(starter, "/stats/cups-made"), brewer.PlayerId).GetProperty("cupsMade").GetInt64());
        Assert.Equal(4, Row(await Get(starter, "/stats/cups-made?window=last_30_days"), brewer.PlayerId).GetProperty("cupsMade").GetInt64());

        var lost = await Get(starter, "/stats/rounds-lost?window=all_time");
        Assert.Equal(2, Row(lost, brewer.PlayerId).GetProperty("roundsLost").GetInt64());

        var loss = Row(await Get(starter, "/stats/loss-percentage"), brewer.PlayerId);
        Assert.Equal(2, loss.GetProperty("roundsPlayed").GetInt64());
        Assert.Equal(await api.Db.Scalar<decimal>($"select loss_percentage from public.stats_loss_percentage_all_time where player_id = '{brewer.PlayerId}'"),
            loss.GetProperty("lossPercentage").GetDecimal());

        Assert.Equal(await api.Db.Scalar<long>($"select peak_modifier from public.stats_modifier_peak_all_time where player_id = '{brewer.PlayerId}'"),
            Row(await Get(starter, "/stats/modifier-peak"), brewer.PlayerId).GetProperty("peakModifier").GetInt64());

        var cups = (await Get(starter, "/stats/cups-made")).EnumerateArray().Select(e => e.GetProperty("cupsMade").GetInt64()).ToList();
        Assert.Equal(cups.OrderDescending(), cups);
    }

    [Fact]
    public async Task Room_history_rounds_and_adjustments()
    {
        var starter = await User("h-starter");
        var brewer = await User("h-brewer");
        var (room, round) = await Resolved(starter, brewer, cups: 3);
        await api.Db.Execute($"""
            insert into public.modifier_adjustments (room_id, actor_player_id, target_player_id, delta, reason)
            values ('{room}', '{starter.PlayerId}', '{brewer.PlayerId}', -1, 'spilt it');
            """);

        var history = (await Get(starter, "/stats/rooms")).EnumerateArray().Single(e => e.GetProperty("roomId").GetGuid() == room);
        Assert.Equal(1, history.GetProperty("resolvedRoundCount").GetInt64());

        var rounds = await Get(starter, $"/stats/rooms/{room}/rounds");
        var r = rounds.EnumerateArray().Single();
        Assert.Equal(round, r.GetProperty("roundId").GetGuid());
        Assert.Equal(3, r.GetProperty("cupsMade").GetInt32());
        Assert.Equal(brewer.PlayerId, r.GetProperty("brewerId").GetString());
        Assert.True(r.GetProperty("hasProxyRoll").GetBoolean());
        Assert.False(r.GetProperty("backfilled").GetBoolean());

        var adj = (await Get(starter, $"/stats/rooms/{room}/adjustments")).EnumerateArray().Single();
        Assert.Equal(-1, adj.GetProperty("delta").GetInt32());
        Assert.Equal("spilt it", adj.GetProperty("reason").GetString());
        Assert.Equal(starter.PlayerId, adj.GetProperty("actorId").GetString());
        Assert.Equal(brewer.PlayerId, adj.GetProperty("targetId").GetString());
    }

    [Fact]
    public async Task Brew_rating_average_or_null()
    {
        var starter = await User("r-starter");
        var brewer = await User("r-brewer");
        var (_, round) = await Resolved(starter, brewer, cups: 2);

        Assert.Equal(JsonValueKind.Null, (await Get(starter, $"/stats/brew-rating/{brewer.PlayerId}")).GetProperty("averageScore").ValueKind);

        await api.Db.Execute($"insert into public.brew_ratings (round_id, brewer_id, rater_player_id, score) values ('{round}', '{brewer.PlayerId}', '{starter.PlayerId}', 4)");
        Assert.Equal(4m, (await Get(starter, $"/stats/brew-rating/{brewer.PlayerId}?window=last_30_days")).GetProperty("averageScore").GetDecimal());
    }
}
