-- ef-scripted: 20261206171004_DropPortedBridges
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261206171004_DropPortedBridges.cs.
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
         'open_reaction_window', 'attach_pre_roll_forced_reroll_casts',
         'attach_pre_roll_roll_pair_transform_casts', 'close_reaction_window',
         'count_eligible_reaction_holders', '_is_reaction_source', 'holds_usable_reaction_card',
         '_rr_finish_compelled_cast'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

revoke execute on function public._rr_recompute_modifier_cache(uuid, text) from rfb_api;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261206171004_DropPortedBridges', '10.0.4');
