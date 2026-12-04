-- ef-scripted: 20261204132211_RetireFillerSlice
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261204132211_RetireFillerSlice.cs.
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
         'submit_order', 'get_acting_as', 'submit_brew_rating', 'withdraw_brew_rating',
         'rate_spell_card', 'withdraw_spell_card_rating', 'log_modifier_adjustment',
         'delete_modifier_adjustment', 'admin_delete_modifier_adjustment', 'get_modifier_breakdown'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

DROP TABLE port_flags;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261204132211_RetireFillerSlice', '10.0.4');
