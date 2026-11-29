-- Reaction casts and the keep-or-swap decision on the C# API (spec #533, slice 6b, issue #559).
-- Additive.
--
-- 1. Two port flags, seeded OFF, one per TS wrapper, both globally and for the Test Room.
--    castReactionSpellCard is round-scoped (`useApiForRound`); resolveCardSwap has no round, so its
--    wrapper reads the flag by room (`isPortEnabled`). With no row, or the row off, the wrapper
--    keeps its SQL `.rpc`, which is the rollback. Flips are human steps:
--    docs/port/reaction-cast-bridges.md.
-- 2. No new grants. The only write helper C# calls as a bridge, _rr_finish_compelled_cast, has had
--    rfb_api EXECUTE since 0172. _rr_build_copy_inputs and _rr_record_backfire are pure RNG
--    builders, copied into C# rather than bridged. The poll bump, the eligibility count and the
--    close are C# since slice 6a (ReactionWindows).
insert into public.port_flags (slice, enabled)
select s, false
  from unnest(array['castReactionSpellCard', 'resolveCardSwap']) as s
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select s, r.id, false
  from unnest(array['castReactionSpellCard', 'resolveCardSwap']) as s
 cross join public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;
