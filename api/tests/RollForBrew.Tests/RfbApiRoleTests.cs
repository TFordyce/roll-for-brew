using Npgsql;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

public class RfbApiRoleTests : IAsyncLifetime
{
    private TestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await TestPostgres.CreateDatabase();
    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private Task<bool> Flag(string sql) => _db.Scalar<bool>(sql);

    [Fact]
    public async Task Role_bypasses_rls_but_is_not_superuser_or_ddl()
    {
        Assert.True(await Flag("select rolbypassrls from pg_roles where rolname = 'rfb_api'"));
        Assert.True(await Flag("select rolcanlogin from pg_roles where rolname = 'rfb_api'"));
        Assert.False(await Flag("select rolsuper from pg_roles where rolname = 'rfb_api'"));
        Assert.False(await Flag("select rolcreaterole or rolcreatedb from pg_roles where rolname = 'rfb_api'"));
        Assert.False(await Flag("select has_schema_privilege('rfb_api', 'public', 'create')"));
    }

    [Fact]
    public async Task Role_has_its_own_statement_timeout()
    {
        var cfg = await _db.Scalar<string[]>("select rolconfig from pg_roles where rolname = 'rfb_api'");
        Assert.Contains(cfg!, c => c.StartsWith("statement_timeout="));
    }

    [Fact]
    public async Task Role_has_no_authenticated_membership_and_no_auth_or_realtime_usage()
    {
        Assert.False(await Flag("select pg_has_role('rfb_api', 'authenticated', 'member')"));
        Assert.False(await Flag("select has_schema_privilege('rfb_api', 'auth', 'usage')"));
        Assert.False(await Flag("select exists (select 1 from pg_namespace where nspname = 'realtime') and has_schema_privilege('rfb_api', 'realtime', 'usage')"));
    }

    [Fact]
    public async Task Role_has_dml_on_public()
    {
        Assert.True(await Flag("select has_table_privilege('rfb_api', 'public.admin_acting_as', 'select,insert,update,delete')"));
    }

    /// <summary>#665: the policies that called current_player_id went with it. RLS stays enabled with no
    /// policy on those tables, so anon and authenticated are denied by default (ADR 0013).</summary>
    [Fact]
    public async Task The_current_player_id_policies_are_gone_and_rls_stays_on()
    {
        Assert.Equal(0L, await _db.Scalar<long>(
            "select count(*) from pg_policies where schemaname = 'public' and (qual ~ 'current_player_id' or with_check ~ 'current_player_id')"));
        foreach (var table in new[] { "pending_spell_draws", "spell_deck_instances", "usual_drinks", "player_settings", "rolls", "brew_ratings", "spell_card_ratings" })
            Assert.True(await Flag($"select relrowsecurity from pg_class where oid = 'public.{table}'::regclass"), table);
    }

    [Fact]
    public async Task The_SQL_functions_the_API_replaced_are_gone()
    {
        foreach (var name in new[]
        {
            "enter_todays_room", "set_acting_as", "advance_layer", "finalize_layer", "resolve_round",
            "_rr_resolve", "_rr_resolve_eval", "get_round_recap", "admin_backfill_round",
            "start_round", "declare_in", "declare_in_late", "withdraw_declaration", "close_round",
            "cancel_round", "exclude_round_participant", "confirm_round_replay", "decline_round_replay",
            "submit_roll", "submit_manual_roll", "submit_roll_as", "submit_manual_roll_as", "admin_proxy_roll",
            "record_pending_spell_draw", "draw_pending_spell_card", "draw_pending_spell_card_manual",
            "draw_spell_card_as", "draw_spell_card",
            "pass_reaction_window", "vote_skip_reaction_window", "time_out_reaction_window",
            "cast_reaction_spell_card", "resolve_card_swap", "_auto_pass_reaction_window",
            "_rr_build_copy_inputs", "_rr_record_backfire", "get_reaction_window_pending_players",
            "cast_spell_card", "set_spell_cast_target", "end_active_effect",
            "resolve_pending_spell_die_in_app", "resolve_pending_spell_die_manual", "set_tea_party_revolt_target",
            "spend_courage_token", "_rr_emit_modifier_swap_pair", "_rr_ward_block_marker", "_owes_compelled_action_cast",
            "_rr_active_ward_gate", "_rr_ward_blocks_row", "_rr_reopen_or_close_reaction_poll",
            "admin_get_card_assignments", "admin_allocate_spell_card", "admin_unassign_spell_card",
            "admin_delete_round", "end_test_session",
            "resolve_stalled_pending_spell_dice", "resolve_stalled_pending_forced_reroll_casts",
            "resolve_stalled_revolt_picks", "forfeit_stalled_compelled_casts", "auto_decline_stalled_round_replays",
            "get_open_reaction_window", "get_reaction_window_skip_vote",
            "_reaction_window_waiting_on", "_reaction_skip_threshold", "has_passed_reaction_poll",
            "submit_order", "get_acting_as", "submit_brew_rating", "withdraw_brew_rating", "rate_spell_card",
            "withdraw_spell_card_rating", "log_modifier_adjustment", "delete_modifier_adjustment",
            "admin_delete_modifier_adjustment", "get_modifier_breakdown",
            "_rr_effect_rounds_elapsed", "get_current_layer_roller_ids", "get_in_deck_spell_cards",
            "get_pending_spell_draw", "get_player_spell_collection", "get_round_layer_history",
            "get_tea_maker_override", "get_todays_modifiers", "player_has_eligible_spell_cast",
            "rebuild_active_effects_projection", "round_has_any_rolls", "round_layer_zero_reaction_window_exists",
            "open_reaction_window", "attach_pre_roll_forced_reroll_casts", "attach_pre_roll_roll_pair_transform_casts",
            "close_reaction_window", "count_eligible_reaction_holders", "_is_reaction_source",
            "holds_usable_reaction_card", "_rr_finish_compelled_cast",
            "current_player_id", "get_my_spell_cards", "get_my_pending_spell_draw", "get_room_active_effects",
            "get_my_pending_spell_dice", "get_dispellable_active_effects", "get_heist_targets", "get_my_pending_casts",
            "get_my_compelled_cast", "get_compelled_cast_step", "get_reaction_stack", "get_my_courage_tokens",
            "get_expected_layer_roller_ids", "get_tea_party_revolt_picker", "get_layer_zero_window_closed_at",
            "get_last_drip_preview", "get_held_card_effect", "count_expected_layer_rollers", "_brew_debt_due",
            "_rr_roll_exemptions", "_last_drip_target", "_revolt_picker", "_revolt_pick_outstanding",
            "_revolt_outstanding_casts", "_unspent_courage_tokens",
        })
            Assert.False(await Flag($"select exists (select 1 from pg_proc where proname = '{name}' and pronamespace = 'public'::regnamespace)"), name);
    }

    [Fact]
    public async Task The_port_flags_table_is_gone()
    {
        // #664: 0184 kept it as the Filler race guard. Every build since #662 reads no flag, so it is dropped.
        Assert.Null(await _db.Scalar<string>("select to_regclass('public.port_flags')::text"));
    }

    [Fact]
    public async Task Role_has_execute_on_the_round_lifecycle_bridges()
    {
        foreach (var bridge in new[]
        {
            "_fan_out_table_placeholder_casts(uuid, uuid)", "_fix_compelled_set(uuid)",
            "_forfeit_compelled_card(uuid, text, text)", "_rr_scrap_round(uuid)",
        })
            Assert.True(await Flag($"select has_function_privilege('rfb_api', 'public.{bridge}', 'execute')"), bridge);
    }

    [Fact]
    public async Task Role_has_execute_on_the_crit_redirect_bridge()
    {
        foreach (var bridge in new[]
        {
            "_apply_crit_redirect(uuid, text)", "_rr_active_effects_as_of(uuid, uuid)",
            "_rr_participated_rounds_elapsed(uuid, text, timestamptz, timestamptz)",
        })
            Assert.True(await Flag($"select has_function_privilege('rfb_api', 'public.{bridge}', 'execute')"), bridge);
    }

    [Fact]
    public async Task Role_has_execute_on_the_card_landing_bridge()
    {
        foreach (var bridge in new[] { "_land_drawn_instance(text, uuid, text)", "_lock_next_draw_mark(text)", "_rr_free_hand_slot(text)" })
            Assert.True(await Flag($"select has_function_privilege('rfb_api', 'public.{bridge}', 'execute')"), bridge);
    }

    [Fact]
    public async Task Role_has_execute_on_the_casting_bridges()
    {
        foreach (var bridge in new[]
        {
            "record_active_effect_if_persistent(uuid, text, text, uuid, text, jsonb, uuid)",
        })
            Assert.True(await Flag($"select has_function_privilege('rfb_api', 'public.{bridge}', 'execute')"), bridge);
    }

    [Fact]
    public async Task Role_has_execute_on_the_admin_bridges()
    {
        Assert.True(await Flag("select has_function_privilege('rfb_api', 'public._lock_next_draw_mark(text)', 'execute')"));
        // #664: Round Deletion recomputes in C#; the SQL stays only for _rr_scrap_round.
        Assert.False(await Flag("select has_function_privilege('rfb_api', 'public._rr_recompute_modifier_cache(uuid, text)', 'execute')"));
    }

    [Fact]
    public async Task Login_works_and_cannot_create_objects_or_touch_auth()
    {
        await using var conn = new NpgsqlConnection(_db.ApiConnectionString);
        await conn.OpenAsync();
        await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = new NpgsqlCommand("create table public.nope (id int)", conn);
            await c.ExecuteNonQueryAsync();
        });
        await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = new NpgsqlCommand("select * from auth.users", conn);
            await c.ExecuteScalarAsync();
        });
    }
}
