-- The Reaction Window lifecycle on the C# API (spec #533, slice 6a, issue #558). Additive.
--
-- 1. Four port flags, seeded OFF, one per TS wrapper, both globally and for the Test Room. Each
--    routes that wrapper to the API (`useApiForRound`). With no row, or the row off, the wrapper
--    keeps its SQL `.rpc`, which is the rollback. Flips are human steps:
--    docs/port/reaction-window-bridges.md.
-- 2. No new grants. The only write helper C# calls as a bridge, _forfeit_compelled_card, has had
--    rfb_api EXECUTE since 0166. Opening the window stays the existing open_reaction_window bridge
--    (0164). The room view no longer calls get_open_reaction_window,
--    get_reaction_window_pending_players or get_reaction_window_skip_vote, but their rfb_api
--    grants (0160) stay until this slice's drop PR. Revoking them now would break the API
--    revision that is still serving until the new one deploys.
insert into public.port_flags (slice, enabled)
select s, false
  from unnest(array['passReactionWindow', 'voteSkipReactionWindow',
                    'timeOutReactionWindow', 'closeReactionWindow']) as s
on conflict (slice, room_id) do nothing;

insert into public.port_flags (slice, room_id, enabled)
select s, r.id, false
  from unnest(array['passReactionWindow', 'voteSkipReactionWindow',
                    'timeOutReactionWindow', 'closeReactionWindow']) as s
 cross join public.rooms r
 where r.is_test
on conflict (slice, room_id) do nothing;
