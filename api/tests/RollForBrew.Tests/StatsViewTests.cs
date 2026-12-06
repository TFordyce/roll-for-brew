using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// #666: the <c>stats_*</c> view semantics, ported from <c>stats.test.ts</c> and <c>brew-rating-stats.test.ts</c>
/// when the TS integration suite was cut to the smoke set. Those tests read the views through PostgREST as a
/// signed-in player, which #666 closes. The views stay in SQL (ADR 0009) and the API reads them as <c>rfb_api</c>
/// (<c>StatsHttpTests</c>), so here they are read directly. Each test gets its own database.
/// </summary>
public class StatsViewTests : IAsyncLifetime
{
    private TestDatabase _db = null!;
    private int _day;

    public async Task InitializeAsync() => _db = await TestPostgres.CreateDatabase();
    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private async Task<(string A, string B, Guid Room)> TwoPlayersInARealRoom()
    {
        var a = await _db.AddUser("sv-a");
        var b = await _db.AddUser("sv-b");
        return (a.PlayerId, b.PlayerId, await Room());
    }

    private Task<Guid> Room(bool isTest = false) => isTest
        ? _db.Scalar<Guid>("insert into public.rooms (is_test) values (true) returning id")
        : _db.Scalar<Guid>($"insert into public.rooms (date) values (date '2044-01-01' + {++_day}) returning id");

    /// <summary>A resolved round, <paramref name="ago"/> before now (a Postgres interval).</summary>
    private Task<Guid> Resolved(Guid room, string starter, string brewer, int cups, string ago, params string[] participants) =>
        _db.Scalar<Guid>($"""
            with r as (
              insert into public.rounds (room_id, started_by, status, started_at, closed_at, resolved_at, brewer_id, cups_made)
              values ('{room}', '{starter}', 'resolved', now() - interval '{ago}' - interval '1 minute',
                      now() - interval '{ago}' - interval '1 minute', now() - interval '{ago}', '{brewer}', {cups})
              returning id
            ), p as (
              insert into public.round_participants (round_id, player_id)
              select r.id, unnest(array['{string.Join("','", participants)}']) from r
            )
            select id from r
            """);

    private Task Adjustment(Guid room, string actor, string target, int delta, string ago, string reason = "test") =>
        _db.Execute($"""
            insert into public.modifier_adjustments (room_id, actor_player_id, target_player_id, delta, reason, created_at)
            values ('{room}', '{actor}', '{target}', {delta}, '{reason}', now() - interval '{ago}')
            """);

    private Task Rating(Guid round, string brewer, string rater, int score, string ago = "0 seconds") =>
        _db.Execute($"""
            insert into public.brew_ratings (round_id, brewer_id, rater_player_id, score, created_at)
            values ('{round}', '{brewer}', '{rater}', {score}, now() - interval '{ago}')
            """);

    private Task<string?> Read(string view, string column, string player) =>
        _db.Scalar<string>($"select {column}::text from public.{view} where player_id = '{player}'");

    [Fact]
    public async Task Cups_made_sums_a_brewers_cups_filtered_by_resolved_at()
    {
        var (a, b, room) = await TwoPlayersInARealRoom();
        await Resolved(room, a, a, 3, "0 seconds", a, b);
        await Resolved(room, a, a, 1, "40 days", a, b);
        await Resolved(room, b, b, 2, "0 seconds", a, b);
        Assert.Equal("4", await Read("stats_cups_made_all_time", "cups_made", a));
        Assert.Equal("2", await Read("stats_cups_made_all_time", "cups_made", b));
        Assert.Equal("3", await Read("stats_cups_made_last_30_days", "cups_made", a));
        Assert.Equal("2", await Read("stats_cups_made_last_30_days", "cups_made", b));
    }

    [Fact]
    public async Task Rounds_lost_counts_brewer_occurrences_keeps_zero_loss_participants_and_filters_by_resolved_at()
    {
        var (a, b, room) = await TwoPlayersInARealRoom();
        await Resolved(room, a, a, 2, "0 seconds", a, b);
        await Resolved(room, a, a, 2, "40 days", a, b);
        Assert.Equal("2", await Read("stats_rounds_lost_all_time", "rounds_lost", a));
        Assert.Equal("0", await Read("stats_rounds_lost_all_time", "rounds_lost", b));
        Assert.Equal("1", await Read("stats_rounds_lost_last_30_days", "rounds_lost", a));
        Assert.Equal("0", await Read("stats_rounds_lost_last_30_days", "rounds_lost", b));
    }

    [Fact]
    public async Task Loss_percentage_divides_rounds_lost_by_rounds_played_filtered_by_resolved_at()
    {
        var (a, b, room) = await TwoPlayersInARealRoom();
        await Resolved(room, a, a, 2, "0 seconds", a, b);
        await Resolved(room, a, a, 2, "40 days", a, b);
        const string cols = "rounds_played || '/' || rounds_lost || '/' || loss_percentage::numeric::int";
        Assert.Equal("2/2/100", await Read("stats_loss_percentage_all_time", cols, a));
        Assert.Equal("2/0/0", await Read("stats_loss_percentage_all_time", cols, b));
        Assert.Equal("1/1/100", await Read("stats_loss_percentage_last_30_days", cols, a));
        Assert.Equal("1/0/0", await Read("stats_loss_percentage_last_30_days", cols, b));
    }

    [Fact]
    public async Task Modifier_peak_is_the_running_sum_of_cups_made_in_one_room_filtered_by_resolved_at()
    {
        var (c, other, room) = await TwoPlayersInARealRoom();
        await Resolved(room, c, c, 2, "40 days", c, other);
        await Resolved(room, c, c, 3, "0 seconds", c, other);
        Assert.Equal("5", await Read("stats_modifier_peak_all_time", "peak_modifier", c));
        Assert.Equal("3", await Read("stats_modifier_peak_last_30_days", "peak_modifier", c));
    }

    /// <summary>#185: a loss (+3), then an adjustment (-5), then a loss (+4). The running sum peaks at 3, not at the
    /// 7 a rounds-only or adjustments-on-top sum would give.</summary>
    [Fact]
    public async Task Modifier_peak_interleaves_losses_and_adjustments_in_time_order()
    {
        var (c, other, room) = await TwoPlayersInARealRoom();
        await Resolved(room, c, c, 3, "3 minutes", c, other);
        await Adjustment(room, other, c, -5, "2 minutes");
        await Resolved(room, c, c, 4, "1 minute", c, other);
        Assert.Equal("3", await Read("stats_modifier_peak_all_time", "peak_modifier", c));
        Assert.Equal("3", await Read("stats_modifier_peak_last_30_days", "peak_modifier", c));
    }

    [Fact]
    public async Task Modifier_peak_filters_losses_and_adjustments_each_by_its_own_timestamp()
    {
        var (c, other, room) = await TwoPlayersInARealRoom();
        await Resolved(room, c, c, 2, "40 days", c, other);
        await Adjustment(room, other, c, 5, "0 seconds");
        Assert.Equal("7", await Read("stats_modifier_peak_all_time", "peak_modifier", c));
        Assert.Equal("5", await Read("stats_modifier_peak_last_30_days", "peak_modifier", c));
    }

    [Fact]
    public async Task Room_adjustments_lists_actor_target_delta_and_reason()
    {
        var (a, b, room) = await TwoPlayersInARealRoom();
        await Adjustment(room, a, b, 10, "0 seconds", "muffin breakfast");
        Assert.Equal($"{a}|{b}|10|muffin breakfast", await _db.Scalar<string>(
            $"select actor_id || '|' || target_id || '|' || delta || '|' || reason from public.stats_room_adjustments where room_id = '{room}'"));
    }

    [Fact]
    public async Task Room_history_and_rounds_drill_down_into_a_rooms_resolved_rounds()
    {
        var (a, b, room) = await TwoPlayersInARealRoom();
        var round = await Resolved(room, a, b, 2, "0 seconds", a, b);
        Assert.Equal(1L, await _db.Scalar<long>($"select resolved_round_count from public.stats_room_history where room_id = '{room}'"));
        Assert.Equal($"{a}|{b}|2", await _db.Scalar<string>(
            $"select starter_id || '|' || brewer_id || '|' || cups_made from public.stats_room_rounds where room_id = '{room}' and round_id = '{round}'"));
    }

    [Fact]
    public async Task Brew_rating_averages_every_raters_score()
    {
        var (brewer, raterA, room) = await TwoPlayersInARealRoom();
        var raterB = (await _db.AddUser("sv-c")).PlayerId;
        var round = await Resolved(room, brewer, brewer, 1, "0 seconds", brewer, raterA, raterB);
        await Rating(round, brewer, raterA, 4);
        await Rating(round, brewer, raterB, 2);
        Assert.Equal(3m, await _db.Scalar<decimal>($"select average_score from public.stats_brew_rating_all_time where player_id = '{brewer}'"));
        Assert.Equal(3m, await _db.Scalar<decimal>($"select average_score from public.stats_brew_rating_last_30_days where player_id = '{brewer}'"));
    }

    [Fact]
    public async Task Brew_rating_leaves_out_test_rooms_and_old_ratings_and_has_no_row_without_ratings()
    {
        var (brewer, rater, room) = await TwoPlayersInARealRoom();
        Assert.Null(await Read("stats_brew_rating_all_time", "average_score", brewer));

        var testRound = await Resolved(await Room(isTest: true), brewer, brewer, 1, "0 seconds", brewer, rater);
        await Rating(testRound, brewer, rater, 5);
        Assert.Null(await Read("stats_brew_rating_all_time", "average_score", brewer));

        var oldRound = await Resolved(room, brewer, brewer, 1, "40 days", brewer, rater);
        await Rating(oldRound, brewer, rater, 1, "40 days");
        Assert.Equal(1m, await _db.Scalar<decimal>($"select average_score from public.stats_brew_rating_all_time where player_id = '{brewer}'"));
        Assert.Null(await Read("stats_brew_rating_last_30_days", "average_score", brewer));
    }

    [Theory]
    [InlineData("stats_brew_rating_all_time")]
    [InlineData("stats_brew_rating_last_30_days")]
    public async Task Brew_rating_exposes_no_count_column(string view)
    {
        Assert.Equal("average_score,player_id", await _db.Scalar<string>(
            $"select string_agg(column_name, ',' order by column_name) from information_schema.columns where table_schema = 'public' and table_name = '{view}'"));
    }
}
