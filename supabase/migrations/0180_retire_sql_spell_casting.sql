-- Issue #557 (spec #533, slice 5, exits 3-4): delete the SQL the C# API replaced for spell casting, the
-- Pending Spell Dice, the Tea Party Revolt pick and the Courage Token spend.
--
-- All seven flags were flipped on 29 Nov 2026, Test Room rows first (about 17:25 UTC) and then global (about
-- 22:07 UTC). Tom waived the soak for this slice (recorded on #554 and #557). The code that could still reach
-- this SQL was removed first (the #557 code-half PR), so no deployed build calls any of it.
--
-- * The seven entry points C# replaced (#555, #556): cast_spell_card, set_spell_cast_target, end_active_effect,
--   resolve_pending_spell_die_in_app, resolve_pending_spell_die_manual, set_tea_party_revolt_target,
--   spend_courage_token.
-- * The helpers left with no caller. Reachability over the live function bodies (comments and strings stripped),
--   rooted at TS .rpc calls, C# string literals (each hit checked by hand), triggers, policies, views, defaults
--   and checks (there are no cron jobs):
--     _rr_emit_modifier_swap_pair, _rr_ward_block_marker, _owes_compelled_action_cast  (cast_spell_card only;
--                                                         end_active_effect also called the last one)
--     _rr_active_ward_gate                                (cast_spell_card only; its SQL reaction appliers were
--                                                         ported at slice 3)
--     _rr_ward_blocks_row                                 (_rr_active_ward_gate only)
--     _rr_reopen_or_close_reaction_poll                   (spend_courage_token only, since 0179 dropped
--                                                         cast_reaction_spell_card; C# has had its own copy
--                                                         since #558)
-- * The 12 slice-6 port_flags rows that 0179 kept as its race guard (deleted after the drop loop).
-- * NOT the 14 slice-5 port_flags rows (seven global, seven Test Room). See the race guard at the end of this
--   file.
--
-- Kept: the three casting bridges the API calls (record_active_effect_if_persistent, _rr_finish_compelled_cast,
-- attach_pre_roll_forced_reroll_casts), and everything slice-6 and slice-7 SQL still reaches, including
-- close_reaction_window and count_eligible_reaction_holders (open_reaction_window and TS stall enforcement),
-- _unspent_courage_tokens, the _revolt_* reads, get_held_card_effect and _rr_active_effects_as_of.
--
-- Grants: rfb_api's EXECUTE on _rr_reopen_or_close_reaction_poll (0173) is revoked, as #560 planned, before the
-- function is dropped. No other grant is revoked. The entry points were SECURITY DEFINER, so they never used the
-- anon/authenticated table grants; the invoker helpers above were only reached through them. EXECUTE on the
-- dropped functions goes with them.
--
-- Hand-authored (ADR 0006: only function definitions are generated). The canonical db/sql/functions files of
-- the dropped functions are deleted in the same change (_rr_reopen_or_close_reaction_poll never had one; it was
-- last defined in 0104).

revoke execute on function public._rr_reopen_or_close_reaction_poll(uuid, uuid) from rfb_api;

do $$
declare
  fn regprocedure;
begin
  for fn in
    select p.oid::regprocedure
      from pg_proc p
     where p.pronamespace = 'public'::regnamespace
       and p.proname = any (array[
         'cast_spell_card', 'set_spell_cast_target', 'end_active_effect',
         'resolve_pending_spell_die_in_app', 'resolve_pending_spell_die_manual',
         'set_tea_party_revolt_target', 'spend_courage_token',
         '_rr_emit_modifier_swap_pair', '_rr_ward_block_marker', '_owes_compelled_action_cast',
         '_rr_active_ward_gate', '_rr_ward_blocks_row', '_rr_reopen_or_close_reaction_poll'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

-- The 12 slice-6 rows (global + Test Room) that 0179 deliberately left in place for one release. The build that
-- fell back to the slice-6 SQL when a row was missing was replaced by the 2026-12-01 release, and neither the
-- current app nor C# reads any of them, so they can go now.
delete from public.port_flags
 where slice in (
   'passReactionWindow', 'voteSkipReactionWindow', 'timeOutReactionWindow', 'closeReactionWindow',
   'castReactionSpellCard', 'resolveCardSwap'
 );

-- service_role gets the three casting bridges, so the integration suite can cast and name a target the way the
-- API does now that the SQL entry points are gone (castCardAs / setCastTargetAs in tests/integration/setup.ts).
grant execute on function public.record_active_effect_if_persistent(uuid, text, text, uuid, text, jsonb, uuid) to service_role;
grant execute on function public._rr_finish_compelled_cast(uuid, text, uuid, uuid) to service_role;
grant execute on function public.attach_pre_roll_forced_reroll_casts(uuid, uuid) to service_role;

-- Race guard: the 14 slice-5 port_flags rows (castSpellCard, setSpellCastTarget, endActiveEffect,
-- resolvePendingSpellDieInApp, resolvePendingSpellDieManual, setTeaPartyRevoltTarget, spendCourageToken; global +
-- Test Room) are deliberately NOT deleted here. Supabase applies this migration on merge at the same time as the
-- Vercel and Cloud Run deploys, so the previous app build can keep serving for a minute or two after the drop.
-- That build falls back to the dropped .rpc when a slice-5 row is missing, so deleting the rows would break every
-- cast, target pick, dispel, Pending Spell Die, Revolt pick and Courage Token spend in that window. With the rows
-- left on, the old build keeps calling the API. The new build reads none of them, and C# reads no slice-5 flag.
-- A later migration deletes them, in the next release after this drop.
