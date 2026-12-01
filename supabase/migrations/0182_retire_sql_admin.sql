-- Issue #564 (spec #533, slice 8, exits 3-4): delete the SQL the C# API replaced for the admin commands:
-- the card page (list, allocate, unassign), Admin Round Deletion and End Test Session.
--
-- The three card flags were flipped on globally on 1 Dec 2026 (they have no Test Room row). adminDeleteRound and
-- endTestSession were flipped in the Test Room first, then globally after Tom's Test Room check. Tom waived the
-- soak (recorded on #554). The code that could still reach this SQL was removed first (the code half of the #564
-- PR), so no deployed build calls any of it.
--
-- * The five entry points C# replaced (#563): admin_get_card_assignments, admin_allocate_spell_card,
--   admin_unassign_spell_card, admin_delete_round, end_test_session.
-- * No helper. Reachability over the live function bodies (comments and strings stripped), rooted at TS .rpc
--   calls, C# string literals (each hit checked by hand: the only ones naming these functions are doc comments),
--   triggers, policies, views, defaults and checks (there are no cron jobs), leaves every callee reachable:
--     _lock_next_draw_mark          the C# allocation bridge; also called by _land_drawn_instance (slice-4 bridge)
--     _rr_free_hand_slot            called by _land_drawn_instance and _rr_scrap_round (slice-3 bridge)
--     _rr_recompute_modifier_cache  the C# Round Deletion bridge; also called by _rr_scrap_round
--     current_player_id             the standing Acting As bridge
-- * NOT the 7 slice-8 port_flags rows (five global, two Test Room). See the race guard at the end of this file.
--
-- Kept for #645's Test Room copies: spell_deck_instances.is_test_copy, the CHECK constraint
-- spell_deck_instances_test_copy_never_in_deck, the trigger spell_deck_instances_park_test_copy and its function
-- _park_test_copy_out_of_deck are all table-level and untouched here. They never relied on the dropped functions.
--
-- No grant is revoked. All five dropped functions were SECURITY DEFINER, so they never used the
-- anon/authenticated table grants on spell_deck_instances, spell_draws, rounds, admin_round_deletions or the Test
-- Room tables, and the app still reads several of those tables through PostgREST. EXECUTE on the dropped
-- functions goes with them. Leftover grants (authenticated EXECUTE on _rr_recompute_modifier_cache, and the
-- bridges' rfb_api/service_role grants) are listed on the #564 PR for the #570 sweep.
--
-- Hand-authored (ADR 0006: only function definitions are generated). admin_allocate_spell_card's canonical
-- db/sql/functions file is deleted in the same change. The other four never had one.

do $$
declare
  fn regprocedure;
begin
  for fn in
    select p.oid::regprocedure
      from pg_proc p
     where p.pronamespace = 'public'::regnamespace
       and p.proname = any (array[
         'admin_get_card_assignments', 'admin_allocate_spell_card', 'admin_unassign_spell_card',
         'admin_delete_round', 'end_test_session'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

-- Race guard: the 7 slice-8 port_flags rows (adminGetCardAssignments, adminAllocateSpellCard,
-- adminUnassignSpellCard, adminDeleteRound and endTestSession global; adminDeleteRound and endTestSession Test
-- Room) are deliberately NOT deleted here. Supabase applies this migration on merge at the same time as the Vercel
-- and Cloud Run deploys, so the previous app build can keep serving for a minute or two after the drop. That build
-- falls back to the dropped .rpc when a slice-8 row is missing or off, so deleting the rows would break the admin
-- card page, Round Deletion and End Test Session in that window. With the rows left on, the old build keeps
-- calling the API. The new build reads none of them, and C# reads no slice-8 flag.
-- A later migration deletes them, in the release after this one.
