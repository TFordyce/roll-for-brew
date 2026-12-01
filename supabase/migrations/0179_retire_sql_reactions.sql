-- Issue #560 (spec #533, slice 6, exits 3-4): delete the SQL the C# API replaced for Reaction Windows,
-- Reaction casts and the card swap.
--
-- All six flags were flipped on 29 Nov 2026, Test Room rows first and then global. Tom waived the soak (recorded
-- on #554 and #560). The code that could still reach this SQL was removed first (the #560 code-half PR), so no
-- deployed build calls any of it.
--
-- * The entry points C# replaced: pass_reaction_window, vote_skip_reaction_window, time_out_reaction_window
--   (#558), cast_reaction_spell_card and resolve_card_swap (#559).
-- * The helpers only they called: _auto_pass_reaction_window (Skip vote, time-out), _rr_build_copy_inputs and
--   _rr_record_backfire (the cast's RNG builders, copied to C# at #559).
-- * get_reaction_window_pending_players, a slice-1b room-view read that #558 moved to C#. Nothing calls it.
-- * NOT the 12 port_flags rows that switched between the two paths (six global, six Test Room). See the race
--   guard at the end of this file.
--
-- Kept, though they are slice-6 SQL. Reachability over the live function bodies (comments and strings stripped,
-- no dynamic SQL) still reaches each one:
-- * open_reaction_window: the deliberate bridge from C# AdvanceRound (port deferred to #570).
-- * close_reaction_window: called by open_reaction_window and _rr_reopen_or_close_reaction_poll.
-- * _rr_reopen_or_close_reaction_poll: called by spend_courage_token (slice 5, retired by #557).
-- * get_open_reaction_window, get_reaction_window_skip_vote, count_eligible_reaction_holders: TS stall
--   enforcement still reads them (slice 7, goes at #562), and with them _reaction_window_waiting_on,
--   _reaction_skip_threshold, has_passed_reaction_poll, _is_reaction_source and holds_usable_reaction_card.
-- * _forfeit_compelled_card, _forfeit_untargetable_compelled_reactions, _rr_finish_compelled_cast: C# bridges.
--
-- No grant is revoked. The dropped functions (bar _rr_build_copy_inputs, which only SECURITY DEFINER
-- cast_reaction_spell_card called) were SECURITY DEFINER, so they never used the anon/authenticated grants on
-- spell_reaction_passes, spell_reaction_skip_votes, spell_reaction_windows, spell_casts or spell_deck_instances.
-- EXECUTE on the dropped functions goes with them. Leftover function grants on kept functions are listed on the
-- #560 drop PR for the #570 sweep.
--
-- Hand-authored (ADR 0006: only function definitions are generated).

do $$
declare
  fn regprocedure;
begin
  for fn in
    select p.oid::regprocedure
      from pg_proc p
     where p.pronamespace = 'public'::regnamespace
       and p.proname = any (array[
         'pass_reaction_window', 'vote_skip_reaction_window', 'time_out_reaction_window',
         'cast_reaction_spell_card', 'resolve_card_swap',
         '_auto_pass_reaction_window', '_rr_build_copy_inputs', '_rr_record_backfire',
         'get_reaction_window_pending_players'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

-- Race guard (release 2026-12-01): the 12 slice-6 port_flags rows (passReactionWindow, voteSkipReactionWindow,
-- timeOutReactionWindow, closeReactionWindow, castReactionSpellCard, resolveCardSwap; global + Test Room) are
-- deliberately NOT deleted here. Supabase applies this migration on merge at the same time as the Vercel and
-- Cloud Run deploys, so the previous app build can keep serving for a minute or two after the drop. That build
-- falls back to the dropped .rpc when a slice-6 row is missing, so deleting the rows would break every Reaction
-- pass, Skip vote, time-out, close, Reaction cast and card swap in that window. With the rows left on, the old
-- build keeps calling the API. The new build reads none of them, and C# reads no slice-6 flag.
-- A later migration deletes them, in the next release alongside the slice 5 (#557) drop.
