using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 8 (#563): the admin commands over HTTP, against real Postgres (not the
/// shared Supabase stack). Each allocation test makes its own catalog card, because the SQL reads
/// a card's one deck instance by card id.</summary>
public class AdminHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private static string D(int delta) => $"{{\"delta\": {delta}}}";
    private const string LeechAnchor = """{"delta": 0, "per_round_delta": 1}""";
    private const string LeechTick = """{"bitter_leech_tick": true}""";
    private const string LeechEffect = """{"per_round_delta": 1}""";

    private async Task<TestUser> User(string tag, bool admin = false) => await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<(Guid Card, Guid Instance)> Card(string location = "in_deck", TestUser? holder = null, string? name = null)
    {
        var card = Guid.NewGuid();
        var instance = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text)
              values ('{card}', '{name ?? $"card-{card}"}', 'A', 'SELF', 'common', 'x');
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
              values ('{instance}', '{card}', '{location}', {(holder is null ? "null" : $"'{holder.PlayerId}'")});
            """);
        return (card, instance);
    }

    private async Task<Guid> Room(params TestUser[] players)
    {
        var room = Guid.NewGuid();
        var day = new DateOnly(2032, 1, 1).AddDays(Interlocked.Increment(ref _seq));
        await api.Db.Execute($"insert into public.rooms (id, date) values ('{room}', '{day:yyyy-MM-dd}')");
        foreach (var p in players)
            await api.Db.Execute($"insert into public.room_players (room_id, player_id) values ('{room}', '{p.PlayerId}')");
        return room;
    }

    /// <summary>A live Stale Biscuit mark by <paramref name="caster"/> on <paramref name="target"/>,
    /// cast in a resolved round (what cast_spell_card plus resolution leaves).</summary>
    private async Task<Guid> Mark(TestUser caster, TestUser target)
    {
        var room = await Room(caster, target);
        var round = Guid.NewGuid();
        var cast = Guid.NewGuid();
        var card = await api.Db.Scalar<Guid>("select id from public.spell_cards where name = 'Stale Biscuit'");
        var instance = Guid.NewGuid();
        const string parameters = """{"persist": true, "trigger": "next_draw"}""";
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at)
              values ('{round}', '{room}', '{caster.PlayerId}', 'resolved', now() - interval '2 hours', now() - interval '2 hours', now() - interval '1 hour');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{caster.PlayerId}'), ('{round}', '{target.PlayerId}');
            insert into public.spell_deck_instances (id, card_id, location) values ('{instance}', '{card}', 'benched');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{cast}', '{round}', '{caster.PlayerId}', '{instance}', '{target.PlayerId}', 'draw_redirect', '{parameters}');
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, created_at)
              values ('{room}', '{target.PlayerId}', '{caster.PlayerId}', '{cast}', '{card}', 'draw_redirect', '{parameters}', now() - interval '2 hours');
            """);
        return cast;
    }

    private async Task<(string? Location, string? Holder)> Where(Guid instance) => (
        await api.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'"),
        await api.Db.Scalar<string>($"select held_by_player from public.spell_deck_instances where id = '{instance}'"));

    private Task<string?> Outcome(Guid cast) =>
        api.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{cast}'");

    private Task<long> Draws(Guid instance) =>
        api.Db.Scalar<long>($"select count(*) from public.spell_draws where card_instance_id = '{instance}' and trigger = 'admin_allocation'");

    private Task<HttpResponseMessage> Allocate(TestUser who, Guid card, TestUser target, string? markChoice = null) =>
        api.Client(api.Token(who)).PostAsync($"/admin/cards/{card}/allocation", JsonContent.Create(new { playerId = target.PlayerId, markChoice }));

    private Task<HttpResponseMessage> Unassign(TestUser who, Guid card) =>
        api.Client(api.Token(who)).DeleteAsync($"/admin/cards/{card}/allocation");

    private Task<HttpResponseMessage> DeleteRound(TestUser who, Guid round, string? reason = "test") =>
        api.Client(api.Token(who)).PostAsync($"/rounds/{round}/admin-delete", JsonContent.Create(new { reason }));

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode Status, string Code)> Problem(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    [Fact]
    public async Task Every_admin_endpoint_needs_a_token()
    {
        var anon = api.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/admin/card-assignments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/test-room/end-session", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.DeleteAsync($"/admin/cards/{Guid.NewGuid()}/allocation")).StatusCode);
    }

    [Fact]
    public async Task Every_admin_endpoint_refuses_a_non_admin_and_changes_nothing()
    {
        var player = await User("player");
        var target = await User("target");
        var (card, instance) = await Card();
        var (heldCard, _) = await Card("held", target);
        var room = await Room(player);
        var round = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{player.PlayerId}', 'open')");
        var client = api.Client(api.Token(player));

        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await Allocate(player, card, target)));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await Unassign(player, heldCard)));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await client.GetAsync("/admin/card-assignments")));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await client.PostAsync("/test-room/end-session", null)));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required_delete_round"), await Problem(await DeleteRound(player, round)));

        Assert.Equal(("in_deck", null), await Where(instance));
        Assert.Equal("held", await api.Db.Scalar<string>($"select location from public.spell_deck_instances where card_id = '{heldCard}'"));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.rounds where id = '{round}'"));
    }

    [Fact]
    public async Task Acting_As_never_makes_a_puppet_the_admin_check()
    {
        // current_player_id() with no round or room ignores the pointer, so the admin stays the
        // real caller: an admin acting as a non-admin still passes.
        var admin = await User("admin", admin: true);
        var puppet = await User("puppet");
        await api.Db.Execute($"insert into public.admin_acting_as (admin_player_id, acting_as_player_id) values ('{admin.PlayerId}', '{puppet.PlayerId}')");

        var res = await api.Client(api.Token(admin)).GetAsync("/admin/card-assignments");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    // ---- Allocation and unassign (admin-card-allocation.test.ts)

    [Fact]
    public async Task Allocation_assigns_the_card_and_records_an_admin_allocation_draw()
    {
        var admin = await User("admin", admin: true);
        var target = await User("target");
        var (card, instance) = await Card();

        var res = await Allocate(admin, card, target);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.Equal(instance, body.GetProperty("instanceId").GetGuid());
        Assert.Equal(target.PlayerId, body.GetProperty("recipientPlayerId").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("drawRedirectOutcome").ValueKind);
        Assert.Equal(("held", target.PlayerId), await Where(instance));
        Assert.Equal(1, await Draws(instance));
    }

    [Fact]
    public async Task Allocation_refuses_bad_input_in_sql_order()
    {
        var admin = await User("admin", admin: true);
        var target = await User("target");
        var other = await User("other");
        var (card, _) = await Card();
        var (heldByOther, _) = await Card("held", other);

        var badChoice = await api.Client(api.Token(admin)).PostAsync($"/admin/cards/{card}/allocation",
            JsonContent.Create(new { playerId = "nobody", markChoice = "both" }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_mark_choice"), await Problem(badChoice));

        var noPlayer = await api.Client(api.Token(admin)).PostAsync($"/admin/cards/{card}/allocation",
            JsonContent.Create(new { playerId = "nobody" }));
        Assert.Equal((HttpStatusCode.NotFound, "target_player_not_found"), await Problem(noPlayer));
        Assert.Equal((HttpStatusCode.NotFound, "card_not_found"), await Problem(await Allocate(admin, Guid.NewGuid(), target)));

        var held = await Allocate(admin, heldByOther, target);
        Assert.Equal(HttpStatusCode.Conflict, held.StatusCode);
        var body = await Json(held);
        Assert.Equal("card_already_held", body.GetProperty("code").GetString());
        var name = await api.Db.Scalar<string>($"select coalesce(display_name, email) from public.players where id = '{other.PlayerId}'");
        Assert.Equal($"that card is already held by {name}", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Allocation_to_a_player_already_holding_a_card_is_refused_and_names_it()
    {
        var admin = await User("admin", admin: true);
        var target = await User("target");
        var (card, instance) = await Card();
        await Card("pending_swap", target, name: $"Held-{Guid.NewGuid():N}");

        var res = await Allocate(admin, card, target);

        var (status, code) = await Problem(res);
        Assert.Equal((HttpStatusCode.Conflict, "player_already_holds_card"), (status, code));
        Assert.Equal(("in_deck", null), await Where(instance));
        Assert.Equal(0, await Draws(instance));
    }

    [Fact]
    public async Task Unassign_returns_the_card_to_the_deck_keeps_the_draw_and_the_card_can_go_again()
    {
        var admin = await User("admin", admin: true);
        var first = await User("first");
        var second = await User("second");
        var (card, instance) = await Card();
        Assert.Equal(HttpStatusCode.OK, (await Allocate(admin, card, first)).StatusCode);

        var res = await Unassign(admin, card);

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(("in_deck", null), await Where(instance));
        Assert.Equal(1, await Draws(instance));
        Assert.Equal(HttpStatusCode.OK, (await Allocate(admin, card, second)).StatusCode);
        Assert.Equal(("held", second.PlayerId), await Where(instance));
    }

    [Fact]
    public async Task Unassign_refuses_a_card_in_the_deck_and_an_unknown_card()
    {
        var admin = await User("admin", admin: true);
        var (card, _) = await Card();

        Assert.Equal((HttpStatusCode.Conflict, "card_not_assigned"), await Problem(await Unassign(admin, card)));
        Assert.Equal((HttpStatusCode.NotFound, "card_not_found"), await Problem(await Unassign(admin, Guid.NewGuid())));
    }

    [Fact]
    public async Task Card_assignments_list_every_instance_with_its_holder_by_tier_then_name()
    {
        var admin = await User("admin", admin: true);
        var holder = await User("holder");
        var (card, instance) = await Card("held", holder);

        var res = await api.Client(api.Token(admin)).GetAsync("/admin/card-assignments");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var rows = (await Json(res)).EnumerateArray().ToList();
        Assert.Equal(await api.Db.Scalar<long>("select count(*) from public.spell_deck_instances"), rows.Count);
        var mine = rows.Single(r => r.GetProperty("instanceId").GetGuid() == instance);
        Assert.Equal(card, mine.GetProperty("cardId").GetGuid());
        Assert.Equal("held", mine.GetProperty("location").GetString());
        Assert.Equal(holder.PlayerId, mine.GetProperty("heldByPlayer").GetString());
        Assert.Equal($"{holder.PlayerId}@example.test", mine.GetProperty("heldByEmail").GetString());
        var expected = (await api.Db.Scalar<Guid[]>(
            "select array_agg(sdi.id order by sc.tier, sc.name, sdi.is_test_copy, sdi.id) from public.spell_cards sc join public.spell_deck_instances sdi on sdi.card_id = sc.id"))!;
        var order = rows.Select(r => r.GetProperty("instanceId").GetGuid()).ToList();
        Assert.Equal(expected.Select(g => order.IndexOf(g)).Order(), expected.Select(g => order.IndexOf(g)));
    }

    // ---- Allocation against a live Stale Biscuit mark (admin-card-allocation-draw-redirect.test.ts)

    [Fact]
    public async Task A_live_mark_is_refused_with_the_beneficiary_and_changes_nothing()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        var cast = await Mark(marker, target);
        var (card, instance) = await Card();

        var res = await Allocate(admin, card, target);

        Assert.Equal((HttpStatusCode.Conflict, "stale_biscuit_choice_required"), await Problem(res));
        Assert.Equal(marker.PlayerId, (await Json(await Allocate(admin, card, target))).GetProperty("detail").GetString());
        Assert.Equal(("in_deck", null), await Where(instance));
        Assert.Null(await Outcome(cast));
    }

    [Fact]
    public async Task Target_allocates_anyway_and_the_mark_stays_live()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        var cast = await Mark(marker, target);
        var (card, instance) = await Card();
        var (second, _) = await Card();

        Assert.Equal(HttpStatusCode.OK, (await Allocate(admin, card, target, "target")).StatusCode);

        Assert.Equal(("held", target.PlayerId), await Where(instance));
        Assert.Null(await Outcome(cast));
        Assert.Equal("stale_biscuit_choice_required", (await Problem(await Allocate(admin, second, target))).Code);
    }

    [Fact]
    public async Task Beneficiary_sends_the_card_to_the_marker_and_spends_the_mark()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        var cast = await Mark(marker, target);
        var (card, instance) = await Card();

        var res = await Allocate(admin, card, target, "beneficiary");

        var body = await Json(res);
        Assert.Equal(marker.PlayerId, body.GetProperty("recipientPlayerId").GetString());
        Assert.Equal("redirected", body.GetProperty("drawRedirectOutcome").GetString());
        Assert.Equal(("held", marker.PlayerId), await Where(instance));
        Assert.Equal("redirected", await Outcome(cast));
        Assert.Equal(await api.Db.Scalar<Guid>($"select id from public.spell_draws where card_instance_id = '{instance}'"),
            await api.Db.Scalar<Guid>($"select (cast_inputs ->> 'consumed_by_draw')::uuid from public.spell_casts where id = '{cast}'"));
    }

    [Fact]
    public async Task Beneficiary_holding_a_card_gets_it_as_a_keep_or_swap_choice()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        await Mark(marker, target);
        await Card("held", marker);
        var (card, instance) = await Card();

        Assert.Equal(HttpStatusCode.OK, (await Allocate(admin, card, target, "beneficiary")).StatusCode);

        Assert.Equal(("pending_swap", marker.PlayerId), await Where(instance));
    }

    [Fact]
    public async Task Beneficiary_with_a_full_hand_fizzles_to_the_target_and_spends_the_mark()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        var cast = await Mark(marker, target);
        await Card("held", marker);
        await Card("pending_swap", marker);
        var (card, instance) = await Card();

        var res = await Allocate(admin, card, target, "beneficiary");

        Assert.Equal("fizzled", (await Json(res)).GetProperty("drawRedirectOutcome").GetString());
        Assert.Equal(("held", target.PlayerId), await Where(instance));
        Assert.Equal("fizzled", await Outcome(cast));
    }

    [Fact]
    public async Task A_fizzle_onto_a_target_holding_a_card_is_refused_and_the_mark_stays_live()
    {
        var admin = await User("admin", admin: true);
        var marker = await User("marker");
        var target = await User("target");
        var cast = await Mark(marker, target);
        await Card("held", marker);
        await Card("pending_swap", marker);
        await Card("held", target);
        var (card, instance) = await Card();

        Assert.Equal((HttpStatusCode.Conflict, "player_already_holds_card"), await Problem(await Allocate(admin, card, target, "beneficiary")));
        Assert.Equal(("in_deck", null), await Where(instance));
        Assert.Null(await Outcome(cast));
    }

    [Fact]
    public async Task Beneficiary_without_a_live_mark_is_refused()
    {
        var admin = await User("admin", admin: true);
        var target = await User("target");
        var (card, _) = await Card();

        Assert.Equal((HttpStatusCode.Conflict, "stale_biscuit_mark_gone"), await Problem(await Allocate(admin, card, target, "beneficiary")));
    }

    // ---- Admin Round Deletion (admin-delete-round.test.ts, resolve-round.test.ts, #441)

    [Fact]
    public async Task Delete_round_refuses_a_blank_reason_and_a_missing_round()
    {
        var admin = await User("admin", admin: true);
        var room = await Room(admin);
        var round = Guid.NewGuid();
        await api.Db.Execute($"insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{admin.PlayerId}', 'open')");

        Assert.Equal((HttpStatusCode.BadRequest, "delete_round_reason_required"), await Problem(await DeleteRound(admin, round, "   ")));
        Assert.Equal((HttpStatusCode.NotFound, "round_not_found"), await Problem(await DeleteRound(admin, Guid.NewGuid())));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.rounds where id = '{round}'"));
    }

    [Fact]
    public async Task Delete_round_cascades_logs_the_audit_row_and_announces_the_room()
    {
        var admin = await User("admin", admin: true);
        var guest = await User("guest");
        var room = await Room(admin, guest);
        var round = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status) values ('{round}', '{room}', '{admin.PlayerId}', 'open');
            insert into public.round_participants (round_id, player_id) values ('{round}', '{admin.PlayerId}'), ('{round}', '{guest.PlayerId}');
            """);

        var res = await DeleteRound(admin, round, "  wrong room  ");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.rounds where id = '{round}'"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.round_participants where round_id = '{round}'"));
        Assert.Equal("wrong room|open|" + admin.PlayerId + "|0", await api.Db.Scalar<string>($"""
            select reason || '|' || round_status || '|' || actor_player_id || '|' || brewer_modifier_gain_reverted
              from public.admin_round_deletions where round_id = '{round}'
            """));
        Assert.Equal(new[] { (await Json(res)).GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(room));
    }

    [Fact]
    public async Task Deleting_a_resolved_round_reverts_the_brewers_cups_made_gain()
    {
        var admin = await User("admin", admin: true);
        var brewer = await User("brewer");
        var room = await Room(admin, brewer);
        var kept = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at, brewer_id, cups_made, brewer_modifier_gain)
              values ('{kept}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '2 hours', now() - interval '2 hours', '{brewer.PlayerId}', 2, 2),
                     ('{deleted}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '1 hour', now() - interval '1 hour', '{brewer.PlayerId}', 3, 3);
            update public.room_players set modifier = 5 where room_id = '{room}' and player_id = '{brewer.PlayerId}';
            """);

        Assert.Equal(HttpStatusCode.OK, (await DeleteRound(admin, deleted)).StatusCode);

        Assert.Equal(2, await api.Db.Scalar<int>($"select modifier from public.room_players where room_id = '{room}' and player_id = '{brewer.PlayerId}'"));
        Assert.Equal(3, await api.Db.Scalar<int>($"select brewer_modifier_gain_reverted from public.admin_round_deletions where round_id = '{deleted}'"));
        Assert.Equal(brewer.PlayerId, await api.Db.Scalar<string>($"select brewer_id from public.admin_round_deletions where round_id = '{deleted}'"));
    }

    [Fact]
    public async Task Deleting_a_round_recomputes_every_persistent_modifier_target_from_base_plus_other_deltas()
    {
        var admin = await User("admin", admin: true);
        var caster = await User("caster");
        var victim = await User("victim");
        var room = await Room(admin, caster, victim);
        var kept = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var (_, instance) = await Card("benched");
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at)
              values ('{kept}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '2 hours', now() - interval '2 hours'),
                     ('{deleted}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '1 hour', now() - interval '1 hour');
            insert into public.spell_casts (round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params) values
              ('{kept}', '{caster.PlayerId}', '{instance}', '{caster.PlayerId}', 'persistent_modifier_transfer', '{D(1)}'),
              ('{kept}', '{caster.PlayerId}', '{instance}', '{victim.PlayerId}', 'persistent_modifier_transfer', '{D(-1)}'),
              ('{deleted}', '{caster.PlayerId}', '{instance}', '{caster.PlayerId}', 'persistent_modifier_transfer', '{D(4)}'),
              ('{deleted}', '{caster.PlayerId}', '{instance}', '{victim.PlayerId}', 'persistent_modifier_transfer', '{D(-4)}');
            insert into public.modifier_adjustments (room_id, target_player_id, actor_player_id, delta, reason)
              values ('{room}', '{victim.PlayerId}', '{admin.PlayerId}', 2, 'bonus');
            update public.room_players set modifier = 99 where room_id = '{room}' and player_id in ('{caster.PlayerId}', '{victim.PlayerId}');
            """);

        Assert.Equal(HttpStatusCode.OK, (await DeleteRound(admin, deleted)).StatusCode);

        int Mod(TestUser p) => api.Db.Scalar<int>($"select modifier from public.room_players where room_id = '{room}' and player_id = '{p.PlayerId}'").Result;
        Assert.Equal(1, Mod(caster));
        Assert.Equal(1, Mod(victim));
    }

    [Fact]
    public async Task Deleting_a_drains_origin_round_keeps_later_ticks_and_ends_the_drain()
    {
        // #441: a later round's tick rows point back at the origin cast. The delete goes through,
        // the ticks stay applied with their provenance nulled, and the drain's effect row goes.
        var admin = await User("admin", admin: true);
        var caster = await User("caster");
        var victim = await User("victim");
        var room = await Room(admin, caster, victim);
        var origin = Guid.NewGuid();
        var later = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var leech = await api.Db.Scalar<Guid>("select id from public.spell_cards where name = 'Bitter Leech'");
        var (_, instance) = await Card("benched");
        await api.Db.Execute($"""
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at)
              values ('{origin}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '2 hours', now() - interval '2 hours'),
                     ('{later}', '{room}', '{admin.PlayerId}', 'resolved', now() - interval '1 hour', now() - interval '1 hour');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              values ('{anchor}', '{origin}', '{caster.PlayerId}', '{instance}', '{victim.PlayerId}', 'persistent_modifier_transfer', '{LeechAnchor}');
            insert into public.spell_casts (round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, cast_inputs, source_cast_id) values
              ('{later}', '{caster.PlayerId}', '{instance}', '{caster.PlayerId}', 'persistent_modifier_transfer', '{D(1)}', '{LeechTick}', '{anchor}'),
              ('{later}', '{caster.PlayerId}', '{instance}', '{victim.PlayerId}', 'persistent_modifier_transfer', '{D(-1)}', '{LeechTick}', '{anchor}');
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params)
              values ('{room}', '{victim.PlayerId}', '{caster.PlayerId}', '{anchor}', '{leech}', 'persistent_modifier_transfer', '{LeechEffect}');
            update public.room_players set modifier = 1 where room_id = '{room}' and player_id = '{caster.PlayerId}';
            update public.room_players set modifier = -7 where room_id = '{room}' and player_id = '{victim.PlayerId}';
            """);

        Assert.Equal(HttpStatusCode.OK, (await DeleteRound(admin, origin)).StatusCode);

        Assert.Equal(2, await api.Db.Scalar<long>($"select count(*) from public.spell_casts where round_id = '{later}' and source_cast_id is null"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.spell_active_effects where source_cast_id = '{anchor}'"));
        Assert.Equal(1, await api.Db.Scalar<int>($"select modifier from public.room_players where room_id = '{room}' and player_id = '{caster.PlayerId}'"));
        Assert.Equal(-1, await api.Db.Scalar<int>($"select modifier from public.room_players where room_id = '{room}' and player_id = '{victim.PlayerId}'"));
    }

    // ---- End Test Session

    [Fact]
    public async Task End_test_session_clears_the_test_room_and_only_the_callers_pointer()
    {
        var admin = await User("admin", admin: true);
        var otherAdmin = await User("other-admin", admin: true);
        var puppet = await User("puppet");
        var testRoom = await api.Db.Scalar<Guid>("select id from public.rooms where is_test limit 1");
        var realRoom = await Room(admin);
        var testRound = Guid.NewGuid();
        var realRound = Guid.NewGuid();
        await api.Db.Execute($"""
            insert into public.room_players (room_id, player_id, modifier) values ('{testRoom}', '{puppet.PlayerId}', 4)
              on conflict (room_id, player_id) do update set modifier = 4;
            insert into public.rounds (id, room_id, started_by, status) values ('{testRound}', '{testRoom}', '{admin.PlayerId}', 'open');
            insert into public.rounds (id, room_id, started_by, status) values ('{realRound}', '{realRoom}', '{admin.PlayerId}', 'open');
            insert into public.admin_acting_as (admin_player_id, acting_as_player_id)
              values ('{admin.PlayerId}', '{puppet.PlayerId}'), ('{otherAdmin.PlayerId}', '{puppet.PlayerId}');
            """);

        var res = await api.Client(api.Token(admin)).PostAsync("/test-room/end-session", null);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.rounds where room_id = '{testRoom}'"));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.rounds where id = '{realRound}'"));
        Assert.Equal(0, await api.Db.Scalar<int>($"select modifier from public.room_players where room_id = '{testRoom}' and player_id = '{puppet.PlayerId}'"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.admin_acting_as where admin_player_id = '{admin.PlayerId}'"));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.admin_acting_as where admin_player_id = '{otherAdmin.PlayerId}'"));
        Assert.Equal(new[] { (await Json(res)).GetProperty("version").GetInt64() }, await api.Db.RoomChangedVersions(testRoom));
    }
}
