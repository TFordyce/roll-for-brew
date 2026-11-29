-- Casting on the C# API (spec #533, slice 5a, issue #555). Additive.
--
-- 1. Three port flags, seeded OFF, one per TS wrapper, both globally and for the Test Room. Each
--    routes that wrapper to the API (`useApiForRound`); with no row or the row off, the wrapper
--    keeps its SQL `.rpc`, which is the rollback. Flips are human steps:
--    docs/port/spell-casting-bridges.md.
-- 2. EXECUTE for rfb_api on the three write helpers C# calls as bridges, because unported SQL
--    still calls them too. Each is security definer, so their own callees need no grant. Repo
--    policy revokes PUBLIC execute, so DML alone is not enough (0157).
--    cast_spell_card, set_spell_cast_target and end_active_effect get NO grant: C# replaced them.
insert into public.port_flags (slice, enabled)
select s, false
  from unnest(array['castSpellCard', 'setSpellCastTarget', 'endActiveEffect']) as s
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select s, r.id, false
  from unnest(array['castSpellCard', 'setSpellCastTarget', 'endActiveEffect']) as s
 cross join public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;

grant execute on function public.record_active_effect_if_persistent(uuid, text, text, uuid, text, jsonb, uuid) to rfb_api;
grant execute on function public._rr_finish_compelled_cast(uuid, text, uuid, uuid) to rfb_api;
grant execute on function public.attach_pre_roll_forced_reroll_casts(uuid, uuid) to rfb_api;
