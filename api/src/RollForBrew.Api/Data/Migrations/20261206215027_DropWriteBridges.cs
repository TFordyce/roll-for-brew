using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #672 (#570d, spec #533): drop the last write bridges and every helper only they reached. Their C# port
    /// shipped in the previous PR. Merge this only after that API revision is live: the revision before it calls
    /// these bridges on every close, Replay confirm, crit, draw, admin allocation, cast and forfeit.
    ///
    /// The bridges: <c>_rr_scrap_round</c>, <c>_apply_crit_redirect</c>, <c>_land_drawn_instance</c>,
    /// <c>_lock_next_draw_mark</c>, <c>record_active_effect_if_persistent</c>,
    /// <c>_fan_out_table_placeholder_casts</c>, <c>_fix_compelled_set</c>, <c>_forfeit_compelled_card</c> and
    /// <c>_forfeit_untargetable_compelled_reactions</c>.
    ///
    /// Reachability over the latest live bodies (comments and strings stripped), rooted at C# string literals,
    /// triggers, views, policies, constraints, column defaults and the Auth hooks, with the bridges gone, finds these
    /// helpers unreachable too: <c>_rr_recompute_modifier_cache</c> with <c>_rr_base_modifier</c> and
    /// <c>_rr_spell_modifier_delta</c>, and <c>_rr_mark_replay_cast_scrapped</c> (only <c>_rr_scrap_round</c>);
    /// <c>_rr_free_hand_slot</c> (the scrap and the landing); <c>_rr_active_effects_as_of</c> with
    /// <c>_rr_participated_rounds_elapsed</c> (persistence, the crit redirect, the mark lock, the scrap and the legal
    /// target check); <c>_rr_ward_wards_ward</c> (persistence); <c>_compelled_outstanding</c>,
    /// <c>_compelled_card_has_legal_target</c>, and <c>_rr_brewmageddon_negated</c> with
    /// <c>_rr_cast_log_resolution</c> and <c>_rr_tier_default_dc</c> (the compelled set and
    /// forfeits). What stays in <c>public</c>: the Auth hooks (<c>check_whitelist_before_user_created</c>,
    /// <c>enforce_whitelist_on_access_token</c>, <c>upsert_player_from_auth_user</c>), <c>rfb_broadcast</c> and the
    /// <c>_park_test_copy_out_of_deck</c> trigger.
    ///
    /// Down is empty: the dropped functions are not restored. Revert to 0187 instead.
    /// </summary>
    public partial class DropWriteBridges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                do $$
                declare
                  fn regprocedure;
                begin
                  for fn in
                    select p.oid::regprocedure
                      from pg_proc p
                     where p.pronamespace = 'public'::regnamespace
                       and p.proname = any (array[
                         '_rr_scrap_round', '_apply_crit_redirect', '_land_drawn_instance', '_lock_next_draw_mark',
                         'record_active_effect_if_persistent', '_fan_out_table_placeholder_casts', '_fix_compelled_set',
                         '_forfeit_compelled_card', '_forfeit_untargetable_compelled_reactions',
                         '_rr_recompute_modifier_cache', '_rr_base_modifier', '_rr_spell_modifier_delta',
                         '_rr_cast_log_resolution', '_rr_tier_default_dc', '_rr_mark_replay_cast_scrapped',
                         '_rr_free_hand_slot', '_rr_active_effects_as_of', '_rr_participated_rounds_elapsed',
                         '_rr_ward_wards_ward', '_compelled_outstanding', '_compelled_card_has_legal_target',
                         '_rr_brewmageddon_negated'
                       ])
                  loop
                    execute format('drop function %s', fn);
                  end loop;
                end
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
