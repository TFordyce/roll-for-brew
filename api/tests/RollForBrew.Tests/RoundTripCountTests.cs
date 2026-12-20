using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#569 exit check: the per-command round-trip count is pinned. Each test counts
/// the statements one request sends (commit not included), so moving a table onto EF or the
/// scaffolded model shows up here if it costs an extra trip. The numbers were recorded before
/// the EF consolidation and must not change without a reason. #665 took one trip off every
/// request that asks for the real caller: the actor resolver reads the JWT, not SQL
/// <c>current_player_id</c>. PR 3 dropped the retired <c>request.jwt.claims</c> GUC (-1 on every
/// request) and skips the <c>admin_acting_as</c> query on non-test rooms (-1 more on round-locked
/// commands in real rooms).</summary>
public class RoundTripCountTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<(HttpResponseMessage Res, RoundTrips Trips)> Count(TestUser u, Func<HttpClient, Task<HttpResponseMessage>> send)
    {
        var client = api.Client(api.Token(u));
        var trips = new RoundTrips(api.Db.Name);
        try
        {
            var res = await send(client);
            return (res, trips);
        }
        finally { trips.Dispose(); }
    }

    private async Task<HttpResponseMessage> Expect(TestUser u, int trips, HttpStatusCode status, Func<HttpClient, Task<HttpResponseMessage>> send)
    {
        var (res, counted) = await Count(u, send);
        Assert.True(res.StatusCode == status, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        counted.AssertCount(trips);
        return res;
    }

    private sealed record Scene(Guid Room, Guid Round, TestUser Brewer, TestUser Rater);

    /// <summary>A real room with one round the brewer and rater both played, in the given status.</summary>
    private async Task<Scene> Round(string status)
    {
        var brewer = await User("brewer");
        var rater = await User("rater");
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var resolved = status == "resolved" ? "now() - interval '1 hour'" : "null";
        var closed = status switch { "open" => "null", "closed" => "now()", _ => "now() - interval '2 hours'" };
        await api.Db.Execute($"""
            insert into public.rooms (id, date) values ('{room}', date '2040-01-01' + {Interlocked.Increment(ref _seq)});
            insert into public.room_players (room_id, player_id, modifier) values ('{room}', '{brewer.PlayerId}', 0), ('{room}', '{rater.PlayerId}', 0);
            insert into public.rounds (id, room_id, started_by, status, closed_at, resolved_at, brewer_id)
              values ('{round}', '{room}', '{brewer.PlayerId}', '{status}', {closed}, {resolved}, '{brewer.PlayerId}');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{brewer.PlayerId}'), ('{round}', '{rater.PlayerId}');
            """);
        return new Scene(room, round, brewer, rater);
    }

    [Fact]
    public async Task Orders()
    {
        var s = await Round("open");
        await Expect(s.Rater, 8, HttpStatusCode.NoContent, c => c.PutAsJsonAsync($"/rounds/{s.Round}/order", new { drinkType = "tea" }));
        await Expect(s.Rater, 8, HttpStatusCode.NoContent, c => c.PutAsJsonAsync($"/rounds/{s.Round}/order", new { drinkType = "coffee" }));
    }

    [Fact]
    public async Task Brew_ratings()
    {
        var s = await Round("resolved");
        await Expect(s.Rater, 5, HttpStatusCode.OK, c => c.PutAsJsonAsync($"/brew-ratings/{s.Round}", new { score = 4 }));
        await Expect(s.Rater, 2, HttpStatusCode.OK, c => c.GetAsync($"/brew-ratings/{s.Round}/mine"));
        await Expect(s.Rater, 3, HttpStatusCode.NoContent, c => c.DeleteAsync($"/brew-ratings/{s.Round}"));
    }

    [Fact]
    public async Task Spell_card_ratings()
    {
        var s = await Round("resolved");
        var card = Guid.NewGuid();
        var inst = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
              values ('{card}', 'card-{card}', 'A', 'SELF', 'common', 'x');
            insert into public.spell_deck_instances (id, card_id) values ('{inst}', '{card}');
            insert into public.spell_casts (round_id, caster_id, card_instance_id, negated)
              values ('{s.Round}', '{s.Rater.PlayerId}', '{inst}', false);
            """);
        await Expect(s.Rater, 3, HttpStatusCode.OK, c => c.PutAsJsonAsync($"/spell-card-ratings/{card}", new { score = 3 }));
        await Expect(s.Rater, 2, HttpStatusCode.OK, c => c.GetAsync($"/spell-card-ratings/{card}/mine"));
        await Expect(s.Rater, 1, HttpStatusCode.NoContent, c => c.DeleteAsync($"/spell-card-ratings/{card}"));
    }

    [Fact]
    public async Task Modifier_adjustments()
    {
        var actor = await User("actor", admin: true);
        var target = await User("target");
        await api.Db.Execute("insert into public.rooms (date) values ((now() at time zone 'Europe/London')::date) on conflict (date) where not is_test do nothing");
        var room = await api.Db.Scalar<Guid>("select id from public.rooms where date = (now() at time zone 'Europe/London')::date and not is_test");
        await api.Db.Execute($"insert into public.room_players (room_id, player_id, modifier) values ('{room}', '{actor.PlayerId}', 0), ('{room}', '{target.PlayerId}', 0)");

        async Task<Guid> Log(int trips)
        {
            var res = await Expect(actor, trips, HttpStatusCode.OK, c => c.PostAsJsonAsync("/modifier-adjustments", new { targetPlayerId = target.PlayerId, delta = 1, reason = "r" }));
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var first = await Log(8);
        await Expect(actor, 7, HttpStatusCode.NoContent, c => c.DeleteAsync($"/modifier-adjustments/{first}"));
        var second = await Log(8);
        await Expect(actor, 9, HttpStatusCode.NoContent, c => c.PostAsJsonAsync($"/modifier-adjustments/{second}/admin-delete", new { reason = "typo" }));
        await Expect(actor, 2, HttpStatusCode.OK, c => c.GetAsync($"/rooms/{room}/modifier-adjustments"));
        await Expect(actor, 2, HttpStatusCode.OK, c => c.GetAsync("/modifier-adjustments/recent?limit=50"));
        await Expect(actor, 2, HttpStatusCode.OK, c => c.GetAsync($"/rooms/{room}/players/{target.PlayerId}/modifier-breakdown"));
    }

    [Fact]
    public async Task Acting_as()
    {
        var admin = await User("admin", admin: true);
        var other = await User("other");
        await Expect(admin, 3, HttpStatusCode.NoContent, c => c.PutAsJsonAsync("/acting-as", new { targetPlayerId = other.PlayerId }));
    }

    [Fact]
    public async Task A_rules_command_and_the_room_view()
    {
        var s = await Round("closed");
        await Expect(s.Rater, 5, HttpStatusCode.OK, c => c.PostAsync($"/rounds/{s.Round}/rolls", null));
        await Expect(s.Rater, 4, HttpStatusCode.OK, c => c.GetAsync($"/rooms/{s.Room}/view"));
    }
}
