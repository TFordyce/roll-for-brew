-- ef-scripted: 20261206164434_DropDeadSqlAndPortFlags
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261206164434_DropDeadSqlAndPortFlags.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

DROP TABLE port_flags;

do $$
declare
  fn regprocedure;
begin
  for fn in
    select p.oid::regprocedure
      from pg_proc p
     where p.pronamespace = 'public'::regnamespace
       and p.proname = any (array[
         '_rr_effect_rounds_elapsed', 'get_current_layer_roller_ids', 'get_in_deck_spell_cards',
         'get_pending_spell_draw', 'get_player_spell_collection', 'get_round_layer_history',
         'get_tea_maker_override', 'get_todays_modifiers', 'player_has_eligible_spell_cast',
         'rebuild_active_effects_projection', 'round_has_any_rolls',
         'round_layer_zero_reaction_window_exists'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261206164434_DropDeadSqlAndPortFlags', '10.0.4');
