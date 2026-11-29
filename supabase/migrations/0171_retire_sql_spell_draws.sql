-- Issue #554 (spec #533, slice 4, exits 3-4): delete the SQL the C# API replaced for spell draws.
--
-- All four flags were flipped on 29 Nov 2026, Test Room rows first and then global. Tom waived the soak for
-- this slice (recorded on #554). The code that could still reach this SQL was removed first (the #554 code-half
-- PR), so no deployed build calls any of it.
--
-- * The four draw entry points C# replaced (#553): record_pending_spell_draw, draw_pending_spell_card,
--   draw_pending_spell_card_manual, draw_spell_card_as.
-- * draw_spell_card, the roundless in-app draw. It had no app caller, so it never got an endpoint.
-- * The 8 port_flags rows that switched between the two paths (four global, four Test Room).
--
-- No helper dies with them. Reachability over the live function bodies (comments and strings stripped): every
-- callee is still reached from a C# bridge or another kept function. _apply_crit_redirect and
-- _land_drawn_instance are the API's bridges; _lock_next_draw_mark and _rr_free_hand_slot are reached from
-- _land_drawn_instance and admin_allocate_spell_card. No table grant is revoked: the dropped functions were
-- SECURITY DEFINER, so they never used the anon/authenticated grants on pending_spell_draws, spell_draws or
-- spell_deck_instances.
--
-- service_role gets the two bridges and the two callees that need a grant, so the integration suite can record
-- and land a draw the way the API does now that the SQL entry points are gone (tests/integration/setup.ts).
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
         'record_pending_spell_draw', 'draw_pending_spell_card', 'draw_pending_spell_card_manual',
         'draw_spell_card_as', 'draw_spell_card'
       ])
  loop
    execute format('drop function %s', fn);
  end loop;
end
$$;

delete from public.port_flags
 where slice in ('recordPendingSpellDraw', 'drawPendingSpellCard', 'drawPendingSpellCardManual', 'drawSpellCardAs');

grant execute on function public._apply_crit_redirect(uuid, text) to service_role;
grant execute on function public._land_drawn_instance(text, uuid, text) to service_role;
grant execute on function public._lock_next_draw_mark(text) to service_role;
grant execute on function public._rr_free_hand_slot(text) to service_role;
