﻿using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #665 (#570c, spec #533): drop <c>current_player_id</c>, the room view's 15 SQL reads and the helpers
    /// only they reached. Their C# port shipped in the previous PR. Merge this only after that API revision is live:
    /// the revision before it calls <c>current_player_id</c> on almost every request and the 15 reads on every room
    /// view.
    ///
    /// The ten RLS policies that called <c>current_player_id</c> go too (Tom's call on #665). No app path reads
    /// those tables through PostgREST any more, and RLS stays enabled, so <c>anon</c> and <c>authenticated</c> are
    /// denied by default (ADR 0013's end state). Revoking the remaining grants is #666.
    ///
    /// Reachability over the latest live bodies (comments and strings stripped), rooted at C# string literals, the
    /// generic <c>Bridge</c> writes, triggers, views and the Auth hooks, with these policies gone, finds these 25
    /// unreachable: <c>current_player_id</c>; the reads <c>get_my_spell_cards</c>, <c>get_my_pending_spell_draw</c>,
    /// <c>get_room_active_effects</c>, <c>get_my_pending_spell_dice</c>, <c>get_dispellable_active_effects</c>,
    /// <c>get_heist_targets</c>, <c>get_my_pending_casts</c>, <c>get_my_compelled_cast</c>,
    /// <c>get_compelled_cast_step</c>, <c>get_reaction_stack</c>, <c>get_my_courage_tokens</c>,
    /// <c>get_expected_layer_roller_ids</c>, <c>get_tea_party_revolt_picker</c>,
    /// <c>get_layer_zero_window_closed_at</c>, <c>get_last_drip_preview</c>; and the helpers
    /// <c>get_held_card_effect</c>, <c>count_expected_layer_rollers</c>, <c>_brew_debt_due</c>,
    /// <c>_rr_roll_exemptions</c>, <c>_last_drip_target</c>, <c>_revolt_picker</c>, <c>_revolt_pick_outstanding</c>,
    /// <c>_revolt_outstanding_casts</c>, <c>_unspent_courage_tokens</c>. The write bridges left for #672 still reach
    /// <c>_compelled_outstanding</c>, <c>_rr_active_effects_as_of</c>, <c>_rr_brewmageddon_negated</c>,
    /// <c>_rr_cast_log_resolution</c>, <c>_rr_participated_rounds_elapsed</c> and <c>_rr_tier_default_dc</c>, so
    /// they stay.
    ///
    /// Down is empty: the dropped functions and policies are not restored. Revert to 0186 instead.
    /// </summary>
    public partial class DropCurrentPlayerIdAndViewReads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop policy "pending_spell_draws are readable by their own player" on public.pending_spell_draws;
                drop policy "spell_deck_instances are readable only by their holder" on public.spell_deck_instances;
                drop policy "usual_drinks are insertable by their own player" on public.usual_drinks;
                drop policy "usual_drinks are updatable by their own player" on public.usual_drinks;
                drop policy "player_settings are readable by their own player" on public.player_settings;
                drop policy "player_settings are insertable by their own player" on public.player_settings;
                drop policy "player_settings are updatable by their own player" on public.player_settings;
                drop policy "rolls are readable by the roller, or by anyone once resolved" on public.rolls;
                drop policy "brew ratings are readable by their own rater" on public.brew_ratings;
                drop policy "spell card ratings are readable by their own rater" on public.spell_card_ratings;

                do $$
                declare
                  fn regprocedure;
                begin
                  for fn in
                    select p.oid::regprocedure
                      from pg_proc p
                     where p.pronamespace = 'public'::regnamespace
                       and p.proname = any (array[
                         'current_player_id',
                         'get_my_spell_cards', 'get_my_pending_spell_draw', 'get_room_active_effects',
                         'get_my_pending_spell_dice', 'get_dispellable_active_effects', 'get_heist_targets',
                         'get_my_pending_casts', 'get_my_compelled_cast', 'get_compelled_cast_step', 'get_reaction_stack',
                         'get_my_courage_tokens', 'get_expected_layer_roller_ids', 'get_tea_party_revolt_picker',
                         'get_layer_zero_window_closed_at', 'get_last_drip_preview',
                         'get_held_card_effect', 'count_expected_layer_rollers', '_brew_debt_due', '_rr_roll_exemptions',
                         '_last_drip_target', '_revolt_picker', '_revolt_pick_outstanding', '_revolt_outstanding_casts',
                         '_unspent_courage_tokens'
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
