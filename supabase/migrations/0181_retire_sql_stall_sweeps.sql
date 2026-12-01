-- Issue #562 (spec #533, slice 7, exits 3-4): delete the SQL stall sweeps. The C# StallCheck in
-- GET /rooms/{id}/view is now the only stall enforcement.
--
-- The stallCheck flag went on for the Test Room on 1 Dec 2026, and the global row follows Tom's Test Room check.
-- Tom waived the soak for the rest of the port (recorded on #554). The code that could still reach this SQL was
-- removed in the same change: the client's interim enforceStall server action, roomStall.ts and
-- stallEnforcement.ts are gone, and the C# view no longer reads the flag. It enforces in every room.
--
-- * The entry points C# replaced (#561): resolve_stalled_pending_spell_dice,
--   resolve_stalled_pending_forced_reroll_casts, resolve_stalled_revolt_picks, forfeit_stalled_compelled_casts and
--   auto_decline_stalled_round_replays.
-- * The reads only TS stall enforcement still made: get_open_reaction_window and get_reaction_window_skip_vote
--   (the room view stopped calling them at #558).
-- * The helpers left with no caller. Reachability over the live function bodies (comments and strings stripped),
--   rooted at TS .rpc calls, C# string literals (each hit checked by hand), triggers, policies and views (there
--   are no cron jobs):
--     _reaction_window_waiting_on   (get_open_reaction_window, get_reaction_window_skip_vote)
--     _reaction_skip_threshold      (get_reaction_window_skip_vote)
--     has_passed_reaction_poll      (_reaction_window_waiting_on, get_open_reaction_window)
-- * NOT the two stallCheck port_flags rows (global + Test Room). See the race guard at the end of this file.
--
-- Kept, though they are stall SQL or lose a stall caller here:
-- * get_current_layer_roller_ids: the Test Room's roll-for-others panel still reads it through .rpc
--   (LiveRollForOthers.tsx), as it does get_expected_layer_roller_ids.
-- * get_compelled_cast_step, get_layer_zero_window_closed_at, get_expected_layer_roller_ids: the room view's read
--   bridges (RoomViewLoader.cs).
-- * count_eligible_reaction_holders, and with it _is_reaction_source and holds_usable_reaction_card: called by
--   open_reaction_window.
-- * _rr_mark_replay_cast_scrapped: still called by _rr_scrap_round.
-- * open_reaction_window, close_reaction_window, _forfeit_compelled_card, _forfeit_untargetable_compelled_reactions:
--   C# bridges (stall-check-bridges.md, reaction-window-bridges.md), deferred to #570.
--
-- Grants: none revoked. Every dropped function bar has_passed_reaction_poll was SECURITY DEFINER, and that one was
-- only reached through them, so none of them used the anon/authenticated table grants. EXECUTE on the dropped
-- functions (authenticated, and rfb_api on the two window reads) goes with them. Leftover function grants on kept
-- functions are listed on the #562 PR for the #570 sweep.
--
-- Hand-authored (ADR 0006: only function definitions are generated). The canonical db/sql/functions files of the
-- dropped functions (forfeit_stalled_compelled_casts, get_open_reaction_window, _reaction_window_waiting_on) are
-- deleted in the same change. The rest never had one.

do $$
declare
  fn regprocedure;
begin
  for fn in
    select p.oid::regprocedure
      from pg_proc p
     where p.pronamespace = 'public'::regnamespace
       and p.proname = any (array[
         'resolve_stalled_pending_spell_dice', 'resolve_stalled_pending_forced_reroll_casts',
         'resolve_stalled_revolt_picks', 'forfeit_stalled_compelled_casts', 'auto_decline_stalled_round_replays',
         'get_open_reaction_window', 'get_reaction_window_skip_vote',
         '_reaction_window_waiting_on', '_reaction_skip_threshold', 'has_passed_reaction_poll'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

-- Race guard: the two stallCheck port_flags rows (global + Test Room) are deliberately NOT deleted here, and are
-- left as they are. Supabase applies this migration on merge at the same time as the Vercel and Cloud Run deploys,
-- so the previous app build can keep serving for a minute or two after the drop. That build reads the row: on, its
-- enforceStall stands down and leaves the job to the view; off or missing, it calls the dropped SQL (which fails,
-- is logged and is retried on the next load). With the rows left in place the old build behaves exactly as it did
-- before the drop wherever the flag is on. The new build reads neither row, and nor does C#.
-- A later migration deletes them, in the next release after this drop.
