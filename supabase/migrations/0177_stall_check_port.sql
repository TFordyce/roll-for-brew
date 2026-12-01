-- Stall enforcement on the C# API (spec #533, slice 7, issue #561). Additive.
--
-- 1. One port flag, `stallCheck`, seeded OFF, globally and for the Test Room. On for a room,
--    GET /rooms/{id}/view runs the stall clock (StallCheck) and applies what it finds under the
--    round lock, and the client's interim enforceStall server action stands down for that room.
--    Off (or no row), the view never writes and enforceStall keeps calling the SQL stall RPCs,
--    which is the rollback. Flips are human steps: docs/port/stall-check-bridges.md.
-- 2. No new grants. The view reads port_flags and pending_round_replay through rfb_api's table
--    DML (0157). The one write helper C# calls as a bridge, _forfeit_compelled_card, has had
--    rfb_api EXECUTE since 0166; the advance that follows uses the existing
--    _forfeit_untargetable_compelled_reactions and open_reaction_window bridges (0164).
insert into public.port_flags (slice, enabled)
values ('stallCheck', false)
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select 'stallCheck', r.id, false
  from public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;
