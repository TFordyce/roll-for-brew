-- Pending Spell Dice, the Tea Party Revolt pick and Courage Token spends on the C# API (spec #533,
-- slice 5b, issue #556). Additive.
--
-- 1. Four port flags, seeded OFF, one per TS wrapper, both globally and for the Test Room. Each
--    routes that wrapper to the API (`useApiForRound`); with no row or the row off, the wrapper
--    keeps its SQL `.rpc`, which is the rollback. Flips are human steps:
--    docs/port/spell-dice-bridges.md.
-- 2. EXECUTE for rfb_api on the one write helper C# calls as a bridge, because unported SQL
--    (cast_reaction_spell_card) still calls it too. It is security definer, so its own callees
--    (count_eligible_reaction_holders, close_reaction_window) need no grant. Repo policy revokes
--    PUBLIC execute, so DML alone is not enough (0157).
--    resolve_pending_spell_die_in_app, resolve_pending_spell_die_manual,
--    set_tea_party_revolt_target and spend_courage_token get NO grant: C# replaced them.
insert into public.port_flags (slice, enabled)
select s, false
  from unnest(array['resolvePendingSpellDieInApp', 'resolvePendingSpellDieManual',
                    'setTeaPartyRevoltTarget', 'spendCourageToken']) as s
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select s, r.id, false
  from unnest(array['resolvePendingSpellDieInApp', 'resolvePendingSpellDieManual',
                    'setTeaPartyRevoltTarget', 'spendCourageToken']) as s
 cross join public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;

grant execute on function public._rr_reopen_or_close_reaction_poll(uuid, uuid) to rfb_api;
