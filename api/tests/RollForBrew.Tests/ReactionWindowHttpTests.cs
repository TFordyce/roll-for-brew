using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 6a (#558): passing, Skip-voting, timing out and closing a Reaction
/// Window over HTTP, against real Postgres, so the forfeit bridge runs for real and the SQL that
/// stays (open_reaction_window, the SQL Reaction cast's chaining bump, the room view) agrees with
/// what C# wrote. Every test owns a room.</summary>
public class ReactionWindowHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private sealed record Table(Guid Room, TestUser Starter, TestUser Guest, TestUser Third, Guid Round, Guid Window);

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"rw-{tag}-{Interlocked.Increment(ref _seq)}", admin);

    /// <summary>A closed round of three who all rolled, with an open Layer-0 window whose poll round
    /// started <paramref name="pollAgeSeconds"/> ago. <paramref name="holders"/> hold a Reaction card.</summary>
    private async Task<Table> Window(Func<Table, TestUser[]> holders, int pollAgeSeconds = 60, bool isTest = false, TestUser? starter = null)
    {
        starter ??= await User("starter");
        var guest = await User("guest");
        var third = await User("third");
        var room = Guid.NewGuid();
        var day = new DateOnly(2035, 1, 1).AddDays(Interlocked.Increment(ref _seq));
        var round = Guid.NewGuid();
        var window = Guid.NewGuid();
        var t = new Table(room, starter, guest, third, round, window);
        var all = new[] { starter, guest, third };
        await api.Db.Execute($"""
            insert into public.rooms (id, date, is_test) values ('{room}', '{day:yyyy-MM-dd}', {isTest});
            insert into public.room_players (room_id, player_id) select '{room}', unnest(array[{string.Join(", ", all.Select(p => $"'{p.PlayerId}'"))}]);
            insert into public.rounds (id, room_id, started_by, status, closed_at) values ('{round}', '{room}', '{starter.PlayerId}', 'closed', now());
            insert into public.round_participants (round_id, player_id) select '{round}', unnest(array[{string.Join(", ", all.Select(p => $"'{p.PlayerId}'"))}]);
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{starter.PlayerId}', 0, 4, 'in_app', 0), ('{round}', '{guest.PlayerId}', 0, 12, 'in_app', 0), ('{round}', '{third.PlayerId}', 0, 17, 'in_app', 0);
            insert into public.spell_reaction_windows (id, round_id, layer, poll_round, opened_at, poll_round_started_at)
              values ('{window}', '{round}', 0, 1, now() - interval '{pollAgeSeconds + 1} seconds', now() - interval '{pollAgeSeconds} seconds');
            """);
        foreach (var h in holders(t)) await Hold(h);
        return t;
    }

    /// <summary>A held Reaction-timed card (the catalog's Six Sugars is casting time R).</summary>
    private async Task<Guid> Hold(TestUser who)
    {
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              select '{instance}', id, 'held', '{who.PlayerId}' from public.spell_cards where name = 'Six Sugars';
            """);
        return instance;
    }

    private HttpClient As(TestUser who) => api.Client(api.Token(who));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string)> Refusal(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    private Task<HttpResponseMessage> Post(TestUser who, Table t, string path) =>
        As(who).PostAsync($"/rounds/{t.Round}/reaction-window/{path}", null);

    private Task<string?> Status(Table t) =>
        api.Db.Scalar<string>($"select status from public.spell_reaction_windows where id = '{t.Window}'");

    private Task<string?> PassReasons(Table t) => api.Db.Scalar<string>($"""
        select string_agg(player_id || ':' || reason, ',' order by player_id) from public.spell_reaction_passes where window_id = '{t.Window}'
        """);

    [Fact]
    public async Task Requires_a_token()
    {
        foreach (var path in new[] { "pass", "skip-vote", "time-out" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/reaction-window/{path}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/reaction-windows/{Guid.NewGuid()}/close", null)).StatusCode);
    }

    [Fact]
    public async Task The_slice_flags_are_gone()
    {
        // Retired at #560 (migration 0179). 0179 kept the rows for one release as a race guard; 0180 (#557) deletes them.
        Assert.Equal(0, await api.Db.Scalar<long>("select count(*) from public.port_flags where slice in ('passReactionWindow', 'voteSkipReactionWindow', 'timeOutReactionWindow', 'closeReactionWindow')"));
    }

    // ---- pass

    [Fact]
    public async Task The_window_closes_once_every_holder_has_passed_and_the_round_then_resolves()
    {
        var t = await Window(t => [t.Guest, t.Third]);

        var first = await Post(t.Guest, t, "pass");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await Json(first);
        Assert.False(firstBody.GetProperty("closed").GetBoolean());
        Assert.Equal("open", await Status(t));

        // A repeat pass writes nothing: no version bump.
        var repeat = await Json(await Post(t.Guest, t, "pass"));
        Assert.Equal(JsonValueKind.Null, repeat.GetProperty("version").ValueKind);

        var last = await Json(await Post(t.Third, t, "pass"));
        Assert.True(last.GetProperty("closed").GetBoolean());
        Assert.Equal("closed", await Status(t));
        Assert.Equal(
            new[] { firstBody.GetProperty("version").GetInt64(), last.GetProperty("version").GetInt64() },
            await api.Db.RoomChangedVersions(t.Room));

        var advanced = await Json(await As(t.Starter).PostAsync($"/rounds/{t.Round}/advance", null));
        Assert.Equal("brewer", advanced.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_pass_needs_an_open_window()
    {
        var t = await Window(t => []);
        await api.Db.Execute($"update public.spell_reaction_windows set status = 'closed' where id = '{t.Window}'");
        Assert.Equal((HttpStatusCode.Conflict, "no_open_reaction_window"), await Refusal(await Post(t.Guest, t, "pass")));
        Assert.Equal((HttpStatusCode.NotFound, "round_not_found"),
            await Refusal(await As(t.Guest).PostAsync($"/rounds/{Guid.NewGuid()}/reaction-window/pass", null)));
    }

    [Fact]
    public async Task An_admin_passing_under_acting_as_passes_as_the_test_player()
    {
        // #591, on the API path: the caller is resolved with the round in scope.
        var admin = await User("admin", admin: true);
        var t = await Window(t => [t.Guest], isTest: true, starter: admin);
        await api.Db.Execute($"insert into public.admin_acting_as (admin_player_id, acting_as_player_id) values ('{admin.PlayerId}', '{t.Guest.PlayerId}')");

        var res = await Json(await Post(admin, t, "pass"));

        Assert.True(res.GetProperty("closed").GetBoolean());
        Assert.Equal($"{t.Guest.PlayerId}:pass", await PassReasons(t));
    }

    [Fact]
    public async Task A_compelled_Reaction_holder_cannot_pass_the_Layer_0_window()
    {
        // brewmageddon.test.ts (parity audit row, the pass half).
        var t = await Window(t => []);
        var instance = await Hold(t.Guest);
        await Compel(t, t.Guest, instance);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "compelled_cast_required"), await Refusal(await Post(t.Guest, t, "pass")));
        Assert.Equal("open", await Status(t));
    }

    private async Task Compel(Table t, TestUser who, Guid instance)
    {
        var bmInstance = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.spell_deck_instances (id, card_id, location) select '{{bmInstance}}', id, 'in_deck' from public.spell_cards where name = 'Brewmageddon';
            insert into public.spell_casts (round_id, caster_id, card_instance_id, target_pending, effect_kind, effect_params, cast_inputs, target_role)
              values ('{{t.Round}}', '{{t.Starter.PlayerId}}', '{{bmInstance}}', false, 'compel_cast', '{}',
                      '{"compelled": [{"player_id": "{{who.PlayerId}}", "card_instance_id": "{{instance}}", "casting_time": "R"}]}', 'TABLE');
            """);
    }

    // ---- Skip vote

    [Fact]
    public async Task Rejects_a_vote_inside_the_30_second_grace_period()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6).
        var t = await Window(t => [t.Guest], pollAgeSeconds: 5);
        Assert.Equal((HttpStatusCode.Conflict, "skip_vote_too_early"), await Refusal(await Post(t.Starter, t, "skip-vote")));
    }

    [Fact]
    public async Task The_player_being_waited_on_a_spectator_and_a_stall_excluded_participant_cant_vote()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6).
        var t = await Window(t => [t.Guest]);
        var spectator = await User("spectator");
        await api.Db.Execute($"update public.round_participants set excluded_at = now() where round_id = '{t.Round}' and player_id = '{t.Third.PlayerId}'");

        Assert.Equal((HttpStatusCode.Forbidden, "skip_vote_not_allowed"), await Refusal(await Post(t.Guest, t, "skip-vote")));
        Assert.Equal((HttpStatusCode.Forbidden, "skip_vote_not_allowed"), await Refusal(await Post(spectator, t, "skip-vote")));
        Assert.Equal((HttpStatusCode.Forbidden, "skip_vote_not_allowed"), await Refusal(await Post(t.Third, t, "skip-vote")));
    }

    [Fact]
    public async Task The_threshold_skips_the_waited_on_a_repeat_is_a_no_op_and_a_compelled_holder_forfeits()
    {
        // reaction-window-skip-vote.test.ts: 1st vote doesn't skip, the 2nd does, a repeat is a no-op.
        // Three active participants, so the threshold is ceil(3/2) = 2. The holder is compelled, so
        // the auto-pass forfeits their card (brewmageddon.test.ts, slice 7 row, through the bridge).
        var t = await Window(t => []);
        var instance = await Hold(t.Guest);
        await Compel(t, t.Guest, instance);

        var first = await Json(await Post(t.Starter, t, "skip-vote"));
        Assert.False(first.GetProperty("closed").GetBoolean());
        var repeat = await Json(await Post(t.Starter, t, "skip-vote"));
        Assert.Equal((false, JsonValueKind.Null), (repeat.GetProperty("closed").GetBoolean(), repeat.GetProperty("version").ValueKind));

        var second = await Json(await Post(t.Third, t, "skip-vote"));
        Assert.True(second.GetProperty("closed").GetBoolean());
        Assert.Equal("closed", await Status(t));
        Assert.Equal($"{t.Guest.PlayerId}:vote", await PassReasons(t));
        Assert.Equal("in_deck", await api.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'"));
        Assert.Equal(1, await api.Db.Scalar<long>($"""
            select count(*) from public.spell_casts
             where round_id = '{t.Round}' and caster_id = '{t.Guest.PlayerId}' and effect_kind = 'forfeit' and cast_inputs ->> 'reason' = 'vote'
            """));
    }

    [Fact]
    public async Task A_chained_Reaction_bump_discards_the_votes_so_far_and_restarts_the_grace_period()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6). The bump is written the way
        // ReactionWindows.ReopenOrClosePoll writes it (BumpReactionPoll) while someone still holds a Reaction Source;
        // the SQL _rr_reopen_or_close_reaction_poll this used to call went at #557 (migration 0180).
        var t = await Window(t => [t.Guest]);
        Assert.False((await Json(await Post(t.Starter, t, "skip-vote"))).GetProperty("closed").GetBoolean());

        await api.Db.Execute($"update public.spell_reaction_windows set poll_round = poll_round + 1, poll_round_started_at = now() where id = '{t.Window}'");
        Assert.Equal((HttpStatusCode.Conflict, "skip_vote_too_early"), await Refusal(await Post(t.Third, t, "skip-vote")));

        await api.Db.Execute($"update public.spell_reaction_windows set poll_round_started_at = now() - interval '1 minute' where id = '{t.Window}'");
        Assert.False((await Json(await Post(t.Third, t, "skip-vote"))).GetProperty("closed").GetBoolean());
        Assert.Equal("open", await Status(t));
    }

    [Fact]
    public async Task A_Skip_vote_counts_an_unspent_token_holder_as_someone_being_waited_on()
    {
        // liquid-courage.test.ts (parity audit row for slice 6).
        var t = await Window(t => []);
        var instance = Guid.NewGuid();
        var gift = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.spell_deck_instances (id, card_id, location) select '{{instance}}', id, 'in_deck' from public.spell_cards where name = 'Liquid Courage';
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params, target_role)
              values ('{{gift}}', '{{t.Round}}', '{{t.Starter.PlayerId}}', '{{instance}}', '{{t.Guest.PlayerId}}', false, 'courage_token', '{"dice": "1d6"}', 'TARGET');
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params)
              select '{{t.Room}}', '{{t.Guest.PlayerId}}', '{{t.Starter.PlayerId}}', '{{gift}}', id, 'courage_token', '{"dice": "1d6"}'
                from public.spell_cards where name = 'Liquid Courage';
            """);

        Assert.Equal((HttpStatusCode.Forbidden, "skip_vote_not_allowed"), await Refusal(await Post(t.Guest, t, "skip-vote")));
        Assert.False((await Json(await Post(t.Starter, t, "skip-vote"))).GetProperty("closed").GetBoolean());
        Assert.True((await Json(await Post(t.Third, t, "skip-vote"))).GetProperty("closed").GetBoolean());
        Assert.Equal($"{t.Guest.PlayerId}:vote", await PassReasons(t));
    }

    // ---- the stall backstop and stall recovery

    [Fact]
    public async Task The_backstop_auto_passes_everyone_still_waited_on_and_closes()
    {
        var t = await Window(t => [t.Guest, t.Third]);
        await Post(t.Guest, t, "pass");

        var res = await Json(await Post(t.Starter, t, "time-out"));

        Assert.Equal(new string?[] { t.Third.PlayerId }, res.GetProperty("playerIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("closed", await Status(t));
        Assert.Equal($"{t.Guest.PlayerId}:pass,{t.Third.PlayerId}:timeout", await PassReasons(t));

        var again = await Json(await Post(t.Starter, t, "time-out"));
        Assert.Equal((0, JsonValueKind.Null), (again.GetProperty("playerIds").GetArrayLength(), again.GetProperty("version").ValueKind));
    }

    [Fact]
    public async Task Stall_recovery_closes_a_window_only_while_nobody_has_a_Reaction_Source()
    {
        var t = await Window(t => [t.Guest]);
        Task<HttpResponseMessage> Close() => As(t.Starter).PostAsync($"/rounds/{t.Round}/reaction-windows/{t.Window}/close", null);

        var held = await Json(await Close());
        Assert.False(held.GetProperty("closed").GetBoolean());
        Assert.Equal("open", await Status(t));

        await api.Db.Execute($"update public.spell_deck_instances set location = 'in_deck', held_by_player = null where held_by_player = '{t.Guest.PlayerId}'");
        Assert.True((await Json(await Close())).GetProperty("closed").GetBoolean());
        Assert.Equal("closed", await Status(t));
        Assert.False((await Json(await Close())).GetProperty("closed").GetBoolean());
    }

    // ---- the room view (the slice 1b read bridge, now C#)

    [Fact]
    public async Task The_room_view_reads_the_window_from_the_snapshot()
    {
        var t = await Window(t => [t.Guest, t.Third]);
        await Post(t.Third, t, "pass");
        await Post(t.Starter, t, "skip-vote");

        async Task<JsonElement> Reaction(TestUser who) =>
            (await Json(await As(who).GetAsync($"/rooms/{t.Room}/view"))).GetProperty("viewer").GetProperty("reaction");

        var guest = await Reaction(t.Guest);
        Assert.Equal(t.Window, guest.GetProperty("windowId").GetGuid());
        Assert.Equal((true, false), (guest.GetProperty("eligible").GetBoolean(), guest.GetProperty("alreadyPassed").GetBoolean()));
        Assert.Equal(new string?[] { t.Guest.PlayerId }, guest.GetProperty("pendingPlayers").EnumerateArray().Select(p => p.GetProperty("playerId").GetString()).ToArray());
        var skip = guest.GetProperty("skipVote");
        Assert.Equal((1, 2, false, true), (skip.GetProperty("votes").GetInt32(), skip.GetProperty("threshold").GetInt32(),
            skip.GetProperty("canVote").GetBoolean(), skip.GetProperty("waitedOn").GetBoolean()));

        var third = await Reaction(t.Third);
        Assert.Equal((true, true), (third.GetProperty("eligible").GetBoolean(), third.GetProperty("alreadyPassed").GetBoolean()));
        var starter = await Reaction(t.Starter);
        Assert.False(starter.GetProperty("eligible").GetBoolean());
        Assert.True(starter.GetProperty("skipVote").GetProperty("hasVoted").GetBoolean());
    }
}
