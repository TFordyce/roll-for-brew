using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// Seam 3 for AdvanceRound (#546, #547): the endpoints validate the JWT, resolve
/// the actor server-side (the request carries no player identity at all), return
/// the outcome payload, and speak problem+json on failure.
/// </summary>
public class RoundAdvanceHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static async Task<JsonElement> Problem(HttpResponseMessage res)
    {
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.TryGetProperty("code", out _));
        Assert.True(json.TryGetProperty("title", out _));
        Assert.Equal((int)res.StatusCode, json.GetProperty("status").GetInt32());
        return json;
    }

    [Fact]
    public async Task Missing_token_is_401_problem()
    {
        var res = await api.Client().PostAsync($"/rounds/{Guid.NewGuid()}/advance", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("unauthenticated", (await Problem(res)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Garbage_token_is_401_problem()
    {
        var res = await api.Client("not-a-jwt").PostAsync($"/rounds/{Guid.NewGuid()}/finalize", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        await Problem(res);
    }

    [Fact]
    public async Task Advance_on_a_missing_round_returns_a_noop_payload()
    {
        var u = await api.Db.AddUser("g-adv-http");
        var res = await api.Client(api.Token(u)).PostAsync($"/rounds/{Guid.NewGuid()}/advance", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("noop", payload.GetProperty("outcome").GetString());
        Assert.Equal("round_not_found", payload.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Finalize_commits_the_resolution_and_returns_the_outcome()
    {
        var u = await api.Db.AddUser("g-adv-fin");
        var round = await SeedFinalizableRound("g-adv-fin", "g-adv-fin-2");
        var res = await api.Client(api.Token(u)).PostAsync($"/rounds/{round}/finalize", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("brewer", payload.GetProperty("outcome").GetString());
        Assert.Equal("g-adv-fin-2", payload.GetProperty("brewerId").GetString()); // the lowest total brews
        Assert.Equal("g-adv-fin-2", await api.Db.Scalar<string>($"select brewer_id from public.rounds where id = '{round}'"));
    }

    [Fact]
    public async Task Advance_finalizes_when_the_window_already_closed()
    {
        var u = await api.Db.AddUser("g-adv-adv");
        var round = await SeedFinalizableRound("g-adv-adv", "g-adv-adv-2");
        var res = await api.Client(api.Token(u)).PostAsync($"/rounds/{round}/advance", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("brewer", payload.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Finalize_commits_bumps_the_room_version_and_broadcasts_the_reveal()
    {
        var u = await api.Db.AddUser("g-on");
        var round = await SeedFinalizableRound("g-on", "g-on-2");

        var res = await api.Client(api.Token(u)).PostAsync($"/rounds/{round}/finalize", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("brewer", payload.GetProperty("outcome").GetString());
        Assert.Equal("g-on-2", payload.GetProperty("brewerId").GetString());
        Assert.Equal(1, payload.GetProperty("version").GetInt64());
        Assert.Equal(1L, await RoomVersion(round));
        Assert.Equal("g-on-2", await api.Db.Scalar<string>($"select brewer_id from public.rounds where id = '{round}'"));
        Assert.Equal(1L, await SentFor(round));
        Assert.Equal("round-revealed", await api.Db.Scalar<string>($"select m.event from realtime.messages m join public.rounds r on m.topic = 'room:' || r.room_id where r.id = '{round}'"));
    }

    [Fact]
    public async Task A_noop_carries_no_version_so_the_ts_action_still_sends()
    {
        var u = await api.Db.AddUser("g-noop");
        var round = await SeedFinalizableRound("g-noop", "g-noop-2");
        await api.Db.Execute($"update public.rounds set status = 'resolved', brewer_id = 'g-noop' where id = '{round}'");
        var payload = await (await api.Client(api.Token(u)).PostAsync($"/rounds/{round}/advance", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("round_not_closed", payload.GetProperty("reason").GetString());
        Assert.True(!payload.TryGetProperty("version", out var v) || v.ValueKind == JsonValueKind.Null);
        Assert.Equal(0L, await SentFor(round));
    }

    [Fact]
    public async Task A_tea_maker_outside_the_round_is_a_422_problem_and_writes_nothing()
    {
        var u = await api.Db.AddUser("g-stray");
        var round = await SeedFinalizableRound("g-stray", "g-stray-2");
        await api.Db.Execute($"""
            insert into public.players (id, email) values ('g-stray-out', 'g-stray-out@example.test');
            update public.rounds set current_layer = 1 where id = '{round}';
            insert into public.round_layer_participants (round_id, layer, player_id) values ('{round}', 1, 'g-stray'), ('{round}', 1, 'g-stray-out');
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', 'g-stray', 1, 17, 'in_app', 0), ('{round}', 'g-stray-out', 1, 2, 'in_app', 0);
            """);

        var res = await api.Client(api.Token(u)).PostAsync($"/rounds/{round}/advance", null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        var problem = await Problem(res);
        Assert.Equal("resolve_round_not_participant", problem.GetProperty("code").GetString());
        Assert.Equal("resolve_round: brewer is not a participant in this round", problem.GetProperty("detail").GetString());
        Assert.Equal("closed", await api.Db.Scalar<string>($"select status from public.rounds where id = '{round}'"));
        Assert.Equal(0L, await RoomVersion(round));
        Assert.Equal(0L, await SentFor(round));
    }

    [Fact]
    public async Task Advance_forfeiting_untargetable_compelled_reaction_persists_matching_source_cast_id_in_resolution_trace()
    {
        var p1 = await api.Db.AddUser("g-forfeit-1");
        var p2 = await api.Db.AddUser("g-forfeit-2");
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var bmInst = Guid.NewGuid();
        var rxInst = Guid.NewGuid();
        var bmCast = Guid.NewGuid();
        await api.Db.Execute($$"""
            insert into public.rooms (id, date) values ('{{room}}', '{{DateTime.UtcNow.AddDays(Random.Shared.Next(1, 100000)):yyyy-MM-dd}}');
            insert into public.room_players (room_id, player_id, modifier) values ('{{room}}', '{{p1.PlayerId}}', 0), ('{{room}}', '{{p2.PlayerId}}', 0);
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at) values
              ('{{round}}', '{{room}}', '{{p1.PlayerId}}', 'closed', now() - interval '2 minutes', now() - interval '1 minute');
            insert into public.round_participants (round_id, player_id) values ('{{round}}', '{{p1.PlayerId}}'), ('{{round}}', '{{p2.PlayerId}}');
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{{round}}', '{{p1.PlayerId}}', 0, 17, 'in_app', 0), ('{{round}}', '{{p2.PlayerId}}', 0, 6, 'in_app', 0);
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              select '{{bmInst}}', id, 'in_deck', null from public.spell_cards where name = 'Brewmageddon';
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              select '{{rxInst}}', id, 'held', '{{p1.PlayerId}}' from public.spell_cards where name = 'Tannin Tantrum';
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, effect_kind, effect_params, target_role, cast_inputs)
              values ('{{bmCast}}', '{{round}}', '{{p1.PlayerId}}', '{{bmInst}}', 'compel_cast', '{}'::jsonb, 'TABLE',
                      jsonb_build_object('compelled', jsonb_build_array(jsonb_build_object(
                        'player_id', '{{p1.PlayerId}}', 'card_instance_id', '{{rxInst}}', 'casting_time', 'R'))));
            """);

        var res = await api.Client(api.Token(p1)).PostAsync($"/rounds/{round}/advance", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("windowOpened", payload.GetProperty("outcome").GetString());
        Assert.True(payload.GetProperty("windowClosed").GetBoolean());
        Assert.Equal(p2.PlayerId, payload.GetProperty("finalization").GetProperty("brewerId").GetString());

        var persistedForfeitId = await api.Db.Scalar<Guid>(
            $"select id from public.spell_casts where round_id = '{round}' and effect_kind = 'forfeit'");
        Assert.NotEqual(Guid.Empty, persistedForfeitId);

        var traceJson = await api.Db.Scalar<string>($"select resolution_trace::text from public.rounds where id = '{round}'");
        Assert.NotNull(traceJson);
        var trace = JsonDocument.Parse(traceJson!).RootElement;
        var forfeitStep = Assert.Single(trace.EnumerateArray(), e => e.GetProperty("display_kind").GetString() == "forfeit");
        Assert.Equal(persistedForfeitId, forfeitStep.GetProperty("source_cast").GetProperty("cast_id").GetGuid());
    }

    private Task<long> RoomVersion(Guid round) =>
        api.Db.Scalar<long>($"select rm.version from public.rooms rm join public.rounds r on r.room_id = rm.id where r.id = '{round}'");

    private Task<long> SentFor(Guid round) =>
        api.Db.Scalar<long>($"select count(*) from realtime.messages m join public.rounds r on m.topic = 'room:' || r.room_id where r.id = '{round}'");

    private async Task<Guid> SeedFinalizableRound(string p1, string p2, int v1 = 17, int v2 = 6)
    {
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        // p1 already exists (AddUser); only p2 is new here.
        await api.Db.Execute($"""
            insert into public.players (id, email) values ('{p2}', '{p2}@example.test') on conflict do nothing;
            insert into public.rooms (id, date) values ('{room}', '{DateTime.UtcNow.AddDays(Random.Shared.Next(1, 100000)):yyyy-MM-dd}');
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at) values
              ('{round}', '{room}', '{p1}', 'closed', '2026-01-01 09:00+00', '2026-01-01 09:01+00');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{p1}'), ('{round}', '{p2}');
            insert into public.room_players (room_id, player_id, modifier) values ('{room}', '{p1}', 0), ('{room}', '{p2}', 0);
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{round}', '{p1}', 0, {v1}, 'in_app', 0), ('{round}', '{p2}', 0, {v2}, 'in_app', 0);
            insert into public.spell_reaction_windows (id, round_id, layer, status, poll_round, opened_at, closed_at)
              values ('{Guid.NewGuid()}', '{round}', 0, 'closed', 1, now(), now());
            """);
        return round;
    }
}
