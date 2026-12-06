-- ef-scripted: 20261206215027_DropWriteBridges
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261206215027_DropWriteBridges.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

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

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261206215027_DropWriteBridges', '10.0.4');
