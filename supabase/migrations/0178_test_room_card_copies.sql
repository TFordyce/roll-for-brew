-- Test-only copies of spell cards for the Test Room (issue #644, on top of #563). Additive.
--
-- spell_deck_instances holds one row per card, shared by every room, so an admin could not give
-- a Test Player a card a real player holds (RFB07). The C# allocation endpoint now gives a Test
-- Player a COPY instead: a new spell_deck_instances row with is_test_copy = true. The real
-- instance and its holder are never touched. SQL admin_allocate_spell_card is unchanged; it goes
-- at #564.
--
-- Invariant: a test copy never enters the deck, so it is never drawn and never counted by an
-- `in_deck` read (draw claims, the manual-draw picker, Genie's legal-name check). Where a real
-- card would go back to the deck (cast, keep-or-swap discard, a forfeited compelled card, unassign,
-- a scrapped replay), a copy is parked at the new terminal location 'test_spent' instead. Cast Log
-- and spell_draws rows reference the instance with no ON DELETE action, so a cast copy cannot be
-- deleted on the spot. End Test Session deletes every copy once its Test Room rounds, and with them
-- its casts, are gone.
--
-- 1. The column, the 'test_spent' location, and a CHECK that a copy is never in_deck.
-- 2. A BEFORE trigger that parks a copy any path tries to put in_deck. C# parks it explicitly; the
--    trigger guards the SQL paths not yet ported (resolve_card_swap, cast_spell_card,
--    cast_reaction_spell_card, end_active_effect, _forfeit_compelled_card, _rr_scrap_round,
--    admin_unassign_spell_card) without touching their bodies. The CHECK is the backstop.
-- 3. SQL end_test_session also deletes the copies, for when its flag is still off while the
--    allocation flag is on. Otherwise its body is unchanged (0035).

alter table public.spell_deck_instances
  add column if not exists is_test_copy boolean not null default false;

comment on column public.spell_deck_instances.is_test_copy is
  'Issue #644: a Test Room copy of a card, made by an admin allocation to a Test Player. Never in_deck (parked at test_spent instead); End Test Session deletes it.';

alter table public.spell_deck_instances drop constraint if exists spell_deck_instances_location_check;
alter table public.spell_deck_instances add constraint spell_deck_instances_location_check
  check (location in ('in_deck', 'held', 'pending_swap', 'benched', 'test_spent'));

alter table public.spell_deck_instances drop constraint if exists spell_deck_instances_test_copy_never_in_deck;
alter table public.spell_deck_instances add constraint spell_deck_instances_test_copy_never_in_deck
  check (not (is_test_copy and location = 'in_deck'));

create or replace function public._park_test_copy_out_of_deck()
returns trigger
language plpgsql
set search_path = public
as $$
begin
  if new.is_test_copy and new.location = 'in_deck' then
    new.location := 'test_spent';
    new.held_by_player := null;
  end if;
  return new;
end;
$$;

revoke execute on function public._park_test_copy_out_of_deck() from public, anon, authenticated;

comment on function public._park_test_copy_out_of_deck() is
  'Issue #644: a test copy sent back to the deck is parked at test_spent instead, so it is never drawn. Trigger only.';

drop trigger if exists spell_deck_instances_park_test_copy on public.spell_deck_instances;
create trigger spell_deck_instances_park_test_copy
  before insert or update of location, is_test_copy on public.spell_deck_instances
  for each row execute function public._park_test_copy_out_of_deck();

create or replace function public.end_test_session()
returns void
language plpgsql
security definer
set search_path = public
as $$
declare
  v_caller text;
  v_is_admin boolean;
  v_test_room_id uuid;
begin
  v_caller := public.current_player_id();

  select is_admin into v_is_admin from public.players where id = v_caller;
  if not coalesce(v_is_admin, false) then
    raise exception 'end_test_session: caller is not an admin';
  end if;

  select id into v_test_room_id from public.rooms where is_test limit 1;
  if v_test_room_id is null then
    raise exception 'end_test_session: test room not found';
  end if;

  delete from public.spell_active_effects where room_id = v_test_room_id;
  delete from public.rounds where room_id = v_test_room_id;
  update public.room_players set modifier = 0 where room_id = v_test_room_id;
  delete from public.admin_acting_as where admin_player_id = v_caller;

  -- #644: every test copy goes. Its draw rows go with it; a copy some Cast Log row outside the
  -- Test Room still references (never expected) is parked rather than failing the whole session.
  delete from public.spell_draws sd
   using public.spell_deck_instances sdi
   where sdi.id = sd.card_instance_id and sdi.is_test_copy;
  delete from public.spell_deck_instances sdi
   where sdi.is_test_copy
     and not exists (select 1 from public.spell_casts sc where sc.card_instance_id = sdi.id);
  update public.spell_deck_instances
     set location = 'test_spent', held_by_player = null
   where is_test_copy;
end;
$$;
