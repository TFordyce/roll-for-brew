using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 7 (#561): the room view enforcing stalls, over HTTP against real
/// Postgres. The view writes only when the room's <c>stallCheck</c> flag is on and the clock
/// fires; it then bumps <c>rooms.version</c>, sends <c>room-changed</c> and answers the fresh view.
/// Loads that fire at once serialise on the round lock. Every test owns a room.</summary>
public class StallCheckHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, TestUser A, TestUser B, TestUser C, Guid Round);

    private async Task<TestUser> User(string tag) => await api.Db.AddUser($"sc-{tag}-{Interlocked.Increment(ref _seq)}");

    /// <summary>A round of three, <paramref name="status"/>, started (and closed, unless open)
    /// <paramref name="minutesAgo"/> minutes ago. The room's flag is <paramref name="flag"/>.</summary>
    private async Task<Table> Round(string status, int minutesAgo, bool? flag = true)
    {
        var (a, b, c) = (await User("a"), await User("b"), await User("c"));
        var room = Guid.NewGuid();
        var day = new DateOnly(2040, 1, 1).AddDays(Interlocked.Increment(ref _seq));
        var round = Guid.NewGuid();
        var players = $"array['{a.PlayerId}', '{b.PlayerId}', '{c.PlayerId}']";
        var closed = status == "open" ? "null" : $"now() - interval '{minutesAgo} minutes'";
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', '{day:yyyy-MM-dd}');
            insert into public.room_players (room_id, player_id) select '{room}', unnest({players});
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at)
              values ('{round}', '{room}', '{a.PlayerId}', '{status}', now() - interval '{minutesAgo} minutes', {closed});
            insert into public.round_participants (round_id, player_id) select '{round}', unnest({players});
            """);
        if (flag is { } on)
            await api.Db.Execute($"insert into public.port_flags (slice, room_id, enabled) values ('stallCheck', '{room}', {on})");
        return new Table(room, a, b, c, round);
    }

    private Task Roll(Table t, TestUser u, int value) => api.Db.Execute($"""
        insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot)
        values ('{t.Round}', '{u.PlayerId}', 0, {value}, 'in_app', 0)
        """);

    private async Task<JsonElement> View(TestUser who, Guid room)
    {
        var res = await api.Client(api.Token(who)).GetAsync($"/rooms/{room}/view");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<string?> Status(Table t) => api.Db.Scalar<string>($"select status from public.rounds where id = '{t.Round}'");

    private Task<long> Version(Guid room) => api.Db.Scalar<long>($"select version from public.rooms where id = '{room}'");

    [Fact]
    public async Task The_flag_is_seeded_off()
    {
        Assert.Equal(1, await api.Db.Scalar<long>("select count(*) from public.port_flags where slice = 'stallCheck' and room_id is null and not enabled"));
        Assert.Equal(0, await api.Db.Scalar<long>("select count(*) from public.port_flags where slice = 'stallCheck' and room_id is null and enabled"));
    }

    [Fact]
    public async Task With_the_flag_off_the_view_never_writes()
    {
        foreach (var flag in new bool?[] { null, false })
        {
            var t = await Round("open", minutesAgo: 6, flag);

            var view = await View(t.A, t.Room);

            Assert.Equal("open", view.GetProperty("room").GetProperty("activeRound").GetProperty("status").GetString());
            Assert.Equal("open", await Status(t));
            Assert.Equal(0, await Version(t.Room));
            Assert.Empty(await api.Db.RoomChangedVersions(t.Room));
        }
    }

    [Fact]
    public async Task A_room_row_beats_the_global_row()
    {
        var off = await Round("open", minutesAgo: 6, flag: false);
        var on = await Round("open", minutesAgo: 6, flag: true);
        await api.Db.Execute("update public.port_flags set enabled = true where slice = 'stallCheck' and room_id is null");
        try
        {
            await View(off.A, off.Room);
            await View(on.A, on.Room);
        }
        finally
        {
            await api.Db.Execute("update public.port_flags set enabled = false where slice = 'stallCheck' and room_id is null");
        }

        Assert.Equal("open", await Status(off));
        Assert.Equal("cancelled", await Status(on));
    }

    [Fact]
    public async Task Nothing_stalled_means_a_read_only_load()
    {
        var t = await Round("open", minutesAgo: 4);

        await View(t.A, t.Room);

        Assert.Equal("open", await Status(t));
        Assert.Equal(0, await Version(t.Room));
    }

    [Fact]
    public async Task A_stalled_open_round_is_cancelled_announced_and_gone_from_the_fresh_view()
    {
        var t = await Round("open", minutesAgo: 6);

        var view = await View(t.B, t.Room);

        Assert.Equal(JsonValueKind.Null, view.GetProperty("room").GetProperty("activeRound").ValueKind);
        Assert.Equal("cancelled", await Status(t));
        var version = view.GetProperty("version").GetInt64();
        Assert.Equal([version], await api.Db.RoomChangedVersions(t.Room));
        Assert.Equal(version, await Version(t.Room));
    }

    [Fact]
    public async Task A_stalled_roller_is_excluded_and_the_round_then_resolves()
    {
        var t = await Round("closed", minutesAgo: 6);
        await Roll(t, t.A, 4);
        await Roll(t, t.B, 12);

        var view = await View(t.C, t.Room);

        Assert.NotNull(await api.Db.Scalar<DateTime?>(
            $"select excluded_at from public.round_participants where round_id = '{t.Round}' and player_id = '{t.C.PlayerId}'"));
        Assert.Equal("resolved", await Status(t));
        Assert.Equal(t.A.PlayerId, await api.Db.Scalar<string>($"select brewer_id from public.rounds where id = '{t.Round}'"));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("room").GetProperty("activeRound").ValueKind);
        Assert.Equal(1, await api.Db.Scalar<long>(
            $"select count(*) from realtime.messages where topic = 'room:{t.Room}' and event = 'round-revealed'"));
    }

    [Fact]
    public async Task Concurrent_loads_of_a_stalled_room_serialise_on_the_round_lock_and_apply_it_once()
    {
        var t = await Round("closed", minutesAgo: 6);
        await Roll(t, t.A, 4);
        await Roll(t, t.B, 12);

        var loads = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => View(i % 2 == 0 ? t.A : t.B, t.Room)));

        Assert.All(loads, v => Assert.Equal(JsonValueKind.Null, v.GetProperty("room").GetProperty("activeRound").ValueKind));
        Assert.Equal("resolved", await Status(t));
        Assert.Equal(1, await Version(t.Room));
        Assert.Single(await api.Db.RoomChangedVersions(t.Room));
        Assert.Equal(1, await api.Db.Scalar<long>(
            $"select count(*) from realtime.messages where topic = 'room:{t.Room}' and event = 'round-revealed'"));
    }

    [Fact]
    public async Task Concurrent_loads_cancel_a_stalled_open_round_once()
    {
        var t = await Round("open", minutesAgo: 6);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => View(t.A, t.Room)));

        Assert.Equal("cancelled", await Status(t));
        Assert.Equal(1, await Version(t.Room));
        Assert.Single(await api.Db.RoomChangedVersions(t.Room));
    }

    [Fact]
    public async Task A_stalled_replay_decision_is_auto_declined_and_the_round_stands()
    {
        var t = await Round("resolved", minutesAgo: 10);
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            update public.rounds set resolved_at = now() - interval '6 minutes' where id = '{t.Round}';
            insert into public.spell_deck_instances (id, card_id, location)
              select '{instance}', id, 'in_deck' from public.spell_cards limit 1;
            insert into public.spell_casts (round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{t.Round}', '{t.A.PlayerId}', '{instance}', '{t.A.PlayerId}', 'round_replay', '{"{}"}');
            insert into public.pending_round_replay (round_id, room_id, caster_id, created_at)
              values ('{t.Round}', '{t.Room}', '{t.A.PlayerId}', now() - interval '6 minutes');
            """);

        var view = await View(t.B, t.Room);

        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.pending_round_replay where round_id = '{t.Round}'"));
        Assert.Equal("false", await api.Db.Scalar<string>(
            $"select cast_inputs ->> 'scrapped' from public.spell_casts where round_id = '{t.Round}' and effect_kind = 'round_replay'"));
        Assert.Equal("resolved", await Status(t));
        Assert.Equal([view.GetProperty("version").GetInt64()], await api.Db.RoomChangedVersions(t.Room));
    }

    [Fact]
    public async Task A_stalled_deferred_reroll_target_is_abandoned()
    {
        var t = await Round("closed", minutesAgo: 6);
        foreach (var (who, value) in new[] { (t.A, 4), (t.B, 12), (t.C, 17) }) await Roll(t, who, value);
        var instance = Guid.NewGuid();
        var cast = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location)
              select '{instance}', id, 'in_deck' from public.spell_cards limit 1;
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params)
              values ('{cast}', '{t.Round}', '{t.A.PlayerId}', '{instance}', null, true, 'forced_reroll', '{"{}"}');
            """);

        await View(t.A, t.Room);

        Assert.Equal("true|false|true", await api.Db.Scalar<string>($"""
            select negated || '|' || target_pending || '|' || (cast_inputs ->> 'deferred_target_abandoned')
              from public.spell_casts where id = '{cast}'
            """));
    }

    [Fact]
    public async Task A_stalled_reaction_window_times_out_with_a_timeout_pass()
    {
        var t = await Round("closed", minutesAgo: 10);
        foreach (var (who, value) in new[] { (t.A, 4), (t.B, 12), (t.C, 17) }) await Roll(t, who, value);
        var window = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_reaction_windows (id, round_id, layer, poll_round, opened_at, poll_round_started_at)
              values ('{window}', '{t.Round}', 0, 1, now() - interval '7 minutes', now() - interval '6 minutes');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              select gen_random_uuid(), id, 'held', '{t.B.PlayerId}' from public.spell_cards where name = 'Six Sugars';
            """);

        await View(t.A, t.Room);

        Assert.Equal("closed", await api.Db.Scalar<string>($"select status from public.spell_reaction_windows where id = '{window}'"));
        Assert.Equal($"{t.B.PlayerId}:timeout", await api.Db.Scalar<string>(
            $"select string_agg(player_id || ':' || reason, ',') from public.spell_reaction_passes where window_id = '{window}'"));
        Assert.Equal("resolved", await Status(t));
    }
}
