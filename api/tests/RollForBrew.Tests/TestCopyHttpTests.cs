using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Issue #644: Test Room card allocation with test-only copies, over HTTP against real
/// Postgres (not the shared Supabase stack). A Test Player gets a new <c>is_test_copy</c> instance;
/// the real one and its holder are never touched. The invariant: a copy is never <c>in_deck</c>,
/// so no draw or deck read ever sees it.</summary>
public class TestCopyHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false, bool test = false)
    {
        var u = await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}", admin);
        if (test) await api.Db.Execute($"update public.players set is_test = true where id = '{u.PlayerId}'");
        return u;
    }

    /// <summary>A fresh catalog card with its one real instance.</summary>
    private async Task<(Guid Card, Guid Real)> Card(string location = "in_deck", TestUser? holder = null)
    {
        var card = Guid.NewGuid();
        var real = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
              values ('{card}', 'card-{card}', 'A', 'SELF', 'common', 'x');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              values ('{real}', '{card}', '{location}', {(holder is null ? "null" : $"'{holder.PlayerId}'")});
            """);
        return (card, real);
    }

    /// <summary>A copy of the named catalog card, as an allocation leaves it.</summary>
    private async Task<Guid> CopyOf(string cardName, TestUser holder, string location = "held")
    {
        var copy = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            select '{copy}', id, '{location}', '{holder.PlayerId}', true from public.spell_cards where name = '{cardName}';
            """);
        return copy;
    }

    private async Task<(string? Location, string? Holder)> Where(Guid instance) => (
        await api.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'"),
        await api.Db.Scalar<string>($"select held_by_player from public.spell_deck_instances where id = '{instance}'"));

    private Task<long> Copies(Guid card) =>
        api.Db.Scalar<long>($"select count(*) from public.spell_deck_instances where card_id = '{card}' and is_test_copy");

    private Task<HttpResponseMessage> Allocate(TestUser who, Guid card, TestUser target, string? markChoice = null) =>
        api.Client(api.Token(who)).PostAsync($"/admin/cards/{card}/allocation", JsonContent.Create(new { playerId = target.PlayerId, markChoice }));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string)> Problem(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    /// <summary>A room seating <paramref name="players"/>, with a round they all declared into.</summary>
    private async Task<(Guid Room, Guid Round)> Round(params TestUser[] players)
    {
        var room = Guid.NewGuid();
        var round = Guid.NewGuid();
        var day = new DateOnly(2033, 1, 1).AddDays(Interlocked.Increment(ref _seq));
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', '{day:yyyy-MM-dd}')");
        await api.Db.Execute($"insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{players[0].PlayerId}', 'open')");
        foreach (var p in players)
            await api.Db.Execute($"""
                insert into public.room_players (room_id, player_id) values ('{room}', '{p.PlayerId}');
                insert into public.round_participants (round_id, player_id) values ('{round}', '{p.PlayerId}');
                """);
        return (room, round);
    }

    // ---- Allocation

    [Fact]
    public async Task A_card_a_real_player_holds_goes_to_a_test_player_as_a_copy_and_the_real_holder_keeps_it()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card("held", craig);

        var res = await Allocate(admin, card, puppet);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.True(body.GetProperty("isTestCopy").GetBoolean());
        var copy = body.GetProperty("instanceId").GetGuid();
        Assert.NotEqual(real, copy);
        Assert.Equal(("held", craig.PlayerId), await Where(real));
        Assert.Equal(("held", puppet.PlayerId), await Where(copy));
        Assert.Equal(true, await api.Db.Scalar<bool>($"select is_test_copy from public.spell_deck_instances where id = '{copy}'"));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.spell_draws where card_instance_id = '{copy}' and player_id = '{puppet.PlayerId}' and trigger = 'admin_allocation'"));
    }

    [Fact]
    public async Task A_card_in_the_deck_also_goes_to_a_test_player_as_a_copy_so_the_real_deck_keeps_it()
    {
        var admin = await User("admin", admin: true);
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card();

        Assert.True((await Json(await Allocate(admin, card, puppet))).GetProperty("isTestCopy").GetBoolean());

        Assert.Equal(("in_deck", null), await Where(real));
        Assert.Equal(1, await Copies(card));
    }

    [Fact]
    public async Task A_real_player_still_gets_the_real_instance_and_RFB07_when_it_is_held()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var other = await User("other");
        var (card, real) = await Card();
        var (heldCard, _) = await Card("held", craig);

        var res = await Allocate(admin, card, other);
        Assert.False((await Json(res)).GetProperty("isTestCopy").GetBoolean());
        Assert.Equal(("held", other.PlayerId), await Where(real));

        Assert.Equal((HttpStatusCode.Conflict, "card_already_held"), await Problem(await Allocate(admin, heldCard, await User("third"))));
        Assert.Equal(0, await Copies(heldCard));
    }

    [Fact]
    public async Task A_test_player_already_holding_a_card_is_refused_RFB08_and_no_copy_is_made()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var puppet = await User("puppet", test: true);
        var (card, _) = await Card("held", craig);
        await Card("held", puppet);

        Assert.Equal((HttpStatusCode.Conflict, "player_already_holds_card"), await Problem(await Allocate(admin, card, puppet)));
        Assert.Equal(0, await Copies(card));
    }

    /// <summary>A live Stale Biscuit mark by <paramref name="caster"/> on <paramref name="target"/>.</summary>
    private async Task<Guid> Mark(TestUser caster, TestUser target)
    {
        var (room, round) = await Round(caster, target);
        var cast = Guid.NewGuid();
        var card = await api.Db.Scalar<Guid>("select id from public.spell_cards where name = 'Stale Biscuit'");
        var instance = Guid.NewGuid();
        const string parameters = """{"persist": true, "trigger": "next_draw"}""";
        await api.Db.Execute($"""
            update public.rounds set status = 'resolved', started_at = now() - interval '2 hours', closed_at = now() - interval '2 hours', resolved_at = now() - interval '1 hour' where id = '{round}';
            insert into public.spell_deck_instances (id, card_id, location) values ('{instance}', '{card}', 'benched');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{cast}', '{round}', '{caster.PlayerId}', '{instance}', '{target.PlayerId}', 'draw_redirect', '{parameters}');
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, created_at)
              values ('{room}', '{target.PlayerId}', '{caster.PlayerId}', '{cast}', '{card}', 'draw_redirect', '{parameters}', now() - interval '2 hours');
            """);
        return cast;
    }

    [Fact]
    public async Task Stale_Biscuit_warns_then_sends_a_copy_to_a_test_marker_and_spends_the_mark()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var marker = await User("marker", test: true);
        var target = await User("target", test: true);
        var cast = await Mark(marker, target);
        var (card, real) = await Card("held", craig);

        Assert.Equal((HttpStatusCode.Conflict, "stale_biscuit_choice_required"), await Problem(await Allocate(admin, card, target)));
        Assert.Equal(0, await Copies(card));

        var body = await Json(await Allocate(admin, card, target, "beneficiary"));

        Assert.True(body.GetProperty("isTestCopy").GetBoolean());
        Assert.Equal("redirected", body.GetProperty("drawRedirectOutcome").GetString());
        Assert.Equal(("held", marker.PlayerId), await Where(body.GetProperty("instanceId").GetGuid()));
        Assert.Equal(("held", craig.PlayerId), await Where(real));
        Assert.Equal("redirected", await api.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{cast}'"));
    }

    [Fact]
    public async Task A_copy_never_lands_with_a_real_marker_so_a_held_card_is_RFB07_as_before()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var marker = await User("marker");
        var target = await User("target", test: true);
        var cast = await Mark(marker, target);
        var (card, _) = await Card("held", craig);

        Assert.Equal((HttpStatusCode.Conflict, "card_already_held"), await Problem(await Allocate(admin, card, target, "beneficiary")));
        Assert.Equal(0, await Copies(card));
        Assert.Null(await api.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{cast}'"));
    }

    // ---- Unassign and the list

    [Fact]
    public async Task Unassigning_a_copy_deletes_it_and_its_draws_and_leaves_the_real_instance()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card("held", craig);
        var copy = (await Json(await Allocate(admin, card, puppet))).GetProperty("instanceId").GetGuid();

        var res = await api.Client(api.Token(admin)).DeleteAsync($"/admin/cards/{card}/allocation?instanceId={copy}");

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(0, await Copies(card));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.spell_draws where card_instance_id = '{copy}'"));
        Assert.Equal(("held", craig.PlayerId), await Where(real));
    }

    [Fact]
    public async Task Unassign_with_no_instance_acts_on_the_real_instance_only()
    {
        var admin = await User("admin", admin: true);
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card();
        var copy = (await Json(await Allocate(admin, card, puppet))).GetProperty("instanceId").GetGuid();

        var res = await api.Client(api.Token(admin)).DeleteAsync($"/admin/cards/{card}/allocation");

        Assert.Equal((HttpStatusCode.Conflict, "card_not_assigned"), await Problem(res));
        Assert.Equal(("held", puppet.PlayerId), await Where(copy));
        Assert.Equal(("in_deck", null), await Where(real));
    }

    [Fact]
    public async Task The_assignments_list_flags_copies_and_leaves_out_spent_ones()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card("held", craig);
        var copy = (await Json(await Allocate(admin, card, puppet))).GetProperty("instanceId").GetGuid();
        var spent = Guid.NewGuid();
        await api.Db.Execute($"insert into public.spell_deck_instances (id, card_id, location, is_test_copy) values ('{spent}', '{card}', 'test_spent', true)");

        var rows = (await Json(await api.Client(api.Token(admin)).GetAsync("/admin/card-assignments")))
            .EnumerateArray().Where(r => r.GetProperty("cardId").GetGuid() == card).ToList();

        Assert.Equal(new[] { real, copy }, rows.Select(r => r.GetProperty("instanceId").GetGuid()));
        Assert.Equal(new[] { false, true }, rows.Select(r => r.GetProperty("isTestCopy").GetBoolean()));
    }

    // ---- The invariant: a copy never enters the deck

    [Fact]
    public async Task Casting_a_copy_parks_it_instead_of_returning_it_to_the_deck()
    {
        var puppet = await User("puppet", test: true);
        var other = await User("other", test: true);
        var (_, round) = await Round(puppet, other);
        var copy = await CopyOf("Yorkshire Terror", puppet);

        var res = await api.Client(api.Token(puppet)).PostAsync($"/rounds/{round}/casts", JsonContent.Create(new { targetPlayerId = other.PlayerId }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(("test_spent", null), await Where(copy));
    }

    [Fact]
    public async Task Discarding_a_copy_at_keep_or_swap_parks_it()
    {
        var puppet = await User("puppet", test: true);
        var room = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', '{new DateOnly(2034, 1, 1).AddDays(Interlocked.Increment(ref _seq)):yyyy-MM-dd}')");
        var heldCopy = await CopyOf("Six Sugars", puppet);
        var drawnCopy = await CopyOf("Yorkshire Terror", puppet, "pending_swap");

        var res = await api.Client(api.Token(puppet)).PostAsync($"/rooms/{room}/card-swap", JsonContent.Create(new { keepNew = true }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(("test_spent", null), await Where(heldCopy));
        Assert.Equal(("held", puppet.PlayerId), await Where(drawnCopy));
    }

    [Fact]
    public async Task Any_SQL_path_that_sends_a_copy_to_the_deck_parks_it_and_no_copy_is_ever_in_the_deck()
    {
        var puppet = await User("puppet", test: true);
        var copy = await CopyOf("Six Sugars", puppet);

        // What every unported SQL return-to-deck does (resolve_card_swap, cast_spell_card, …).
        await api.Db.Execute($"update public.spell_deck_instances set location = 'in_deck', held_by_player = null where id = '{copy}'");
        Assert.Equal(("test_spent", null), await Where(copy));

        var inserted = Guid.NewGuid();
        await api.Db.Execute($"insert into public.spell_deck_instances (id, card_id, location, is_test_copy) select '{inserted}', id, 'in_deck', true from public.spell_cards limit 1");
        Assert.Equal("test_spent", (await Where(inserted)).Location);
        Assert.Equal(0, await api.Db.Scalar<long>("select count(*) from public.spell_deck_instances where is_test_copy and location = 'in_deck'"));
    }

    [Fact]
    public async Task A_named_draw_never_finds_a_copy()
    {
        var puppet = await User("puppet", test: true);
        var craig = await User("craig");
        var (_, round) = await Round(puppet, craig);
        var (card, _) = await Card("held", craig);
        var spent = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, is_test_copy) values ('{spent}', '{card}', 'in_deck', true);
            insert into public.pending_spell_draws (round_id, player_id, trigger) values ('{round}', '{puppet.PlayerId}', 'nat20');
            """);

        var res = await api.Client(api.Token(puppet)).PostAsync($"/rounds/{round}/draws/manual", JsonContent.Create(new { cardId = card }));

        Assert.Equal((HttpStatusCode.Conflict, "card_not_in_deck"), await Problem(res));
        Assert.Equal(("test_spent", null), await Where(spent));
    }

    // ---- End Test Session

    [Fact]
    public async Task End_test_session_deletes_every_copy_and_its_draws_and_leaves_real_instances()
    {
        var admin = await User("admin", admin: true);
        var craig = await User("craig");
        var puppet = await User("puppet", test: true);
        var (card, real) = await Card("held", craig);
        var held = (await Json(await Allocate(admin, card, puppet))).GetProperty("instanceId").GetGuid();
        var testRoom = await api.Db.Scalar<Guid>("select id from public.rooms where is_test limit 1");
        var round = Guid.NewGuid();
        var cast = await CopyOf("Yorkshire Terror", puppet, "test_spent");
        await api.Db.Execute($"""
            update public.spell_deck_instances set held_by_player = null where id = '{cast}';
            insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{testRoom}', '{puppet.PlayerId}', 'open');
            insert into public.spell_casts (round_id, caster_id, card_instance_id) values ('{round}', '{puppet.PlayerId}', '{cast}');
            """);

        var res = await api.Client(api.Token(admin)).PostAsync("/test-room/end-session", null);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(0, await api.Db.Scalar<long>("select count(*) from public.spell_deck_instances where is_test_copy"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.spell_draws where card_instance_id = '{held}'"));
        Assert.Equal(("held", craig.PlayerId), await Where(real));
    }

    [Fact]
    public async Task The_SQL_end_test_session_deletes_copies_too()
    {
        var admin = await User("admin", admin: true);
        var puppet = await User("puppet", test: true);
        await CopyOf("Six Sugars", puppet);
        var (_, real) = await Card();

        await api.Db.AsCaller(admin, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand("select public.end_test_session()", conn, tx);
            return await cmd.ExecuteNonQueryAsync();
        });

        Assert.Equal(0, await api.Db.Scalar<long>("select count(*) from public.spell_deck_instances where is_test_copy"));
        Assert.Equal(("in_deck", null), await Where(real));
    }
}
