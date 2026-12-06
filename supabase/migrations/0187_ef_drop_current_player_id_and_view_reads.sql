-- ef-scripted: 20261206175504_DropCurrentPlayerIdAndViewReads
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261206175504_DropCurrentPlayerIdAndViewReads.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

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

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261206175504_DropCurrentPlayerIdAndViewReads', '10.0.4');
