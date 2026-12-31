-- ef-scripted: 20261231211147_BenchYorkshireTerror
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261231211147_BenchYorkshireTerror.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

do $$
declare
  v_instance uuid;
  v_holder text;
begin
  select i.id, case when i.location = 'held' then i.held_by_player end
    into strict v_instance, v_holder
    from public.spell_deck_instances i
    join public.spell_cards c on c.id = i.card_id
   where c.name = 'Yorkshire Terror' and not i.is_test_copy
     for update of i;

  update public.spell_deck_instances
     set location = 'benched', held_by_player = null
   where id = v_instance;

  -- If the holder was choosing between it and a newly drawn card, they keep the new card.
  update public.spell_deck_instances
     set location = 'held'
   where held_by_player = v_holder and location = 'pending_swap';
end;
$$;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261231211147_BenchYorkshireTerror', '10.0.4');
