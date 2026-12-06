# Admin commands: flags and bridges (slice 8, #563)

> **#672:** every write bridge still listed below was ported to C# at #672, and the #672 drop PR (migration `0188`) drops it, with every helper only it reached. The tables are kept as history; see the #672 section of `slice-2b-parity-audit.md`.

Five admin commands run through the C# API. They went behind their own flags at #563, and #564 retired the SQL path: the wrappers call the API only and read no flag, and migration `0182` drops the five SQL entry points below. The flag rows stay as a race guard until a later migration deletes them (see `port-flags.md`).

| Flag (`port_flags.slice`) | Wrapper | Endpoint | SQL it replaces | Flag scope |
|---|---|---|---|---|
| `adminGetCardAssignments` | `adminCards.ts` `getCardAssignments` | `GET /admin/card-assignments` | `admin_get_card_assignments()` | global only |
| `adminAllocateSpellCard` | `adminCards.ts` `allocateSpellCard` | `POST /admin/cards/{cardId}/allocation` | `admin_allocate_spell_card(uuid, text, text)` | global only |
| `adminUnassignSpellCard` | `adminCards.ts` `unassignSpellCard` | `DELETE /admin/cards/{cardId}/allocation` | `admin_unassign_spell_card(uuid)` | global only |
| `adminDeleteRound` | `adminRounds.ts` `adminDeleteRound` | `POST /rounds/{roundId}/admin-delete` | `admin_delete_round(uuid, text)` | the round's room (read by `useApiForRound`, deleted with no caller left in release 2026-12-01b) |
| `endTestSession` | `actingAs.ts` `endTestSession` | `POST /test-room/end-session` | `end_test_session()` | the Test Room, then global |

Migration `0176` seeds all five global rows off, plus Test Room rows for `adminDeleteRound` and `endTestSession`. The three card flags have no room to scope by, because the deck is global. So no Test Room row is seeded for them, since nothing would read it. Allocation returns `{ instanceId, recipientPlayerId, drawRedirectOutcome }`. Round Deletion and End Test Session return `{ version }`.

## Admin identity

Every endpoint checks in C# that the caller is an admin (`players.is_admin`). The caller is read as `current_player_id()` with no round or room, which is how SQL read it. So Acting As never applies: an admin acting as a Test Player is still checked as the admin. A non-admin gets `admin_required` (403). Round Deletion is the exception and keeps `admin_required_delete_round` (`RFB16`). This is covered at the HTTP seam by `AdminHttpTests.Every_admin_endpoint_refuses_a_non_admin_and_changes_nothing` and `Acting_As_never_makes_a_puppet_the_admin_check`.

## What C# decides, and the bridges

`CardAllocation` (`api/src/RollForBrew.Domain/Commands/CardAllocation.cs`) decides an allocation. It works over facts the endpoint reads in SQL's order: first the card's instance row (locked), then the live mark (locked). The rest is plain SQL in `AdminEndpoints`. `_rr_free_hand_slot` is a read, so it is copied into C# (a query in `AdminEndpoints.FreeHandSlot`).

Two write helpers stay in SQL. C# calls them as bridges inside the API transaction, because unported SQL still calls them:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `_lock_next_draw_mark(text)` | `0170` | allocation, to warn on or spend a live Stale Biscuit mark | `_land_drawn_instance` (itself a slice-4 bridge) | `_land_drawn_instance` is ported. **Kept at #664**: the SQL must stay for `_land_drawn_instance`, and a C# copy would need every mark room's active effects plus the same lock-and-retry, so it goes with that port. **Ported at #672** (`_lock_next_draw_mark` → `DrawRedirects.LockNextDrawMark`); dropped in `0188` |
| `_rr_recompute_modifier_cache(uuid, text)` | `0176` | Round Deletion, per affected player after the cascade | `_rr_scrap_round` (Round replay, a slice-3 bridge) | **C# caller ported at #664** (`ModAdjReads.Sums`, then one update). The SQL stays for `_rr_scrap_round`. **Ported at #672** (`_rr_recompute_modifier_cache` → `ReplayScrap.ModifierCache`); dropped in `0188` |

`_rr_recompute_modifier_cache` is security definer, so its callees (`_rr_base_modifier`, `_rr_spell_modifier_delta`) need no grant. `current_player_id` is the standing Acting As bridge. Revoke each grant along with its bridge.

## Flip and rollback (historical: no rollback since #564)

Since #564 there is no SQL to roll back to. The SQL below is kept as the record of the flip.

Preconditions: the API is deployed with this slice, `NEXT_PUBLIC_API_URL` is set, and the API's `CORS_ORIGINS` includes the app origin.

```sql
-- 1. Test Room first: delete a Test Room round from /admin/rounds, then End Test Session.
update public.port_flags set enabled = true
 where slice in ('adminDeleteRound', 'endTestSession')
   and room_id in (select id from public.rooms where is_test);

-- 2. Then global. This is the first flip for the card page, which has no Test Room row:
--    allocate a card, unassign it, and check the list.
update public.port_flags set enabled = true
 where room_id is null
   and slice in ('adminGetCardAssignments', 'adminAllocateSpellCard', 'adminUnassignSpellCard',
                 'adminDeleteRound', 'endTestSession');
```

Rollback is instant and needs no deploy. Both paths write the same rows.

```sql
update public.port_flags set enabled = false
 where slice in ('adminGetCardAssignments', 'adminAllocateSpellCard', 'adminUnassignSpellCard',
                 'adminDeleteRound', 'endTestSession');
```

## SQL deleted at #564 (migration 0182)

* Dropped: the five entry points in the table above. No helper went with them: reachability over the live function bodies (comments and strings stripped) still reaches every callee.
* Kept: the two bridges (see their "Goes when" column), `_rr_free_hand_slot` (still called by `_land_drawn_instance` and `_rr_scrap_round`), and `_rr_base_modifier` and `_rr_spell_modifier_delta` (called by `_rr_recompute_modifier_cache`).
* Kept: the seven flag rows, as the race guard. A later migration deletes them.
* Kept: #644's table-level `is_test_copy` column, CHECK constraint and `spell_deck_instances_park_test_copy` trigger. None of them called the dropped SQL.
* No grant revoked. The dropped functions were SECURITY DEFINER, so they never used the table grants.

## Known differences from the SQL path

* SQL raised most refusals as plain exceptions. They now have API codes (see `error-codes.md`). The wrappers rethrow the RFBnn ones (`RFB07`–`RFB09`, `RFB16`–`RFB18`, `RFB57`, `RFB58`) in the `.rpc` error's shape (`code`, `message`, `details`). So the server actions are unchanged and work on either path.
* On the API path, `RFB57`'s message is the generic "That player has a live Stale Biscuit mark." SQL's message named the beneficiary. The problem `detail` carries the beneficiary's id, as SQL's detail did, and the warning's buttons still name both players.
* Round Deletion now takes the round-row lock before it reads the round.
* Round Deletion and End Test Session now bump `rooms.version` and send `room-changed`, where SQL sent nothing. The send is best effort: a swallowed send is logged as `rfb-broadcast-unsent` and the delete still commits.
* New codes replace SQL's plain exceptions: an unknown card is `card_not_found` (`RFB42`'s code), a bad mark choice is `invalid_mark_choice` (400), a missing target player is `target_player_not_found`, and a missing Test Room is `test_room_not_found`.

## Test Room copies (#644)

An admin allocation to a Test Player (`players.is_test`) always makes a **test copy**: a new
`spell_deck_instances` row with `is_test_copy = true`. This happens even when the real instance
is in the deck, so test play never takes a card out of the real deck. The real instance and its
holder are never touched. RFB08 and the Stale Biscuit rules (RFB57/58) run as before. A copy only
ever lands with a Test Player: if a Stale Biscuit redirect would send it to a real marker, the
allocation is refused with RFB07, as it was before. Only the C# endpoint ever made copies; SQL
`admin_allocate_spell_card` refused with RFB07 until #564 dropped it.

**Invariant: a copy is never `in_deck`.** The CHECK constraint `spell_deck_instances_test_copy_never_in_deck`
enforces it. The BEFORE trigger `spell_deck_instances_park_test_copy` redirects any write that
would put a copy back in the deck to the terminal location `test_spent`. A copy cannot be
deleted on the spot because `spell_casts` and `spell_draws` reference it without ON DELETE.
End Test Session deletes every copy and its `spell_draws` rows.

| Path | What happens to a copy |
|---|---|
| Draws (C# random and named claims, `get_in_deck_spell_cards`, the CastingEndpoints in-deck read, Genie's legal-name check) | They read only `in_deck`, so they never see a copy |
| Cast (C# `ReturnCardToDeck`; SQL `cast_spell_card` / `cast_reaction_spell_card`) | C# parks the copy explicitly; the trigger parks it on the SQL paths |
| Keep-or-swap discard (C# card swap; SQL `resolve_card_swap`) | Same as a cast |
| Forfeited compelled card, `end_active_effect`, `_rr_scrap_round` | The trigger parks it |
| Admin unassign | C# deletes the copy named by `instanceId`, with its draws (parks it if a cast references it). With no `instanceId`, unassign acts on the real instance only |
| Tea Heist, Brew-tal Swap and other transfers | These stay among round participants. A Test Room round holds only Test Players, so a copy cannot reach a real player |
| End Test Session | Deletes every copy and its draws, after the rounds (and their casts) are gone |
| Room view | Shows a copy in the Test Player's hand, as intended |
| Spell Collection | Already excludes test players' draws |
| Admin cards list | Lists live copies with a "Test copy" label and leaves out `test_spent` copies |

The old rollback caveat (SQL allocate and unassign could pick a copy row) went with that SQL at #564.
