-- Admin commands on the C# API (spec #533, slice 8, issue #563). Additive.
--
-- 1. Five port flags, seeded OFF, one per TS wrapper. With no row, or the row off, the wrapper
--    keeps its SQL `.rpc`, which is the rollback. Flips are human steps:
--    docs/port/admin-command-bridges.md.
--    * adminDeleteRound is round-scoped (`useApiForRound`), so it gets a global and a Test Room row.
--    * endTestSession acts only on the Test Room, so its wrapper reads the flag by the Test Room
--      (`isPortEnabled(…, testRoomId)`); global and Test Room rows.
--    * adminAllocateSpellCard, adminUnassignSpellCard and adminGetCardAssignments have no round
--      and no room (the deck is global), so they read the global row only. No Test Room row is
--      seeded for them, because nothing would read it.
-- 2. EXECUTE for rfb_api on the one new write helper C# calls as a bridge,
--    _rr_recompute_modifier_cache, because unported SQL (_rr_scrap_round) still calls it. It is
--    security definer, so its callees (_rr_base_modifier, _rr_spell_modifier_delta) need no grant.
--    The other bridge, _lock_next_draw_mark, has had rfb_api EXECUTE since 0170.
--    admin_allocate_spell_card, admin_unassign_spell_card, admin_get_card_assignments,
--    admin_delete_round and end_test_session get NO grant: C# replaced them.
insert into public.port_flags (slice, enabled)
select s, false
  from unnest(array['adminAllocateSpellCard', 'adminUnassignSpellCard', 'adminGetCardAssignments',
                    'adminDeleteRound', 'endTestSession']) as s
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select s, r.id, false
  from unnest(array['adminDeleteRound', 'endTestSession']) as s
 cross join public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;

grant execute on function public._rr_recompute_modifier_cache(uuid, text) to rfb_api;
