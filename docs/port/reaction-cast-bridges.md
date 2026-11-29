# Reaction casts and the card swap: flags and bridges (slice 6b, #559)

Two commands run through the C# API, each behind its own flag: casting a Reaction card into the round's open Reaction Window, and settling a keep-or-swap decision. Merging changes nothing for players. With no row, or with the row off, each wrapper keeps its SQL `.rpc`.

| Flag (`port_flags.slice`) | Wrapper | Endpoint | SQL it replaces |
|---|---|---|---|
| `castReactionSpellCard` | `castReactionSpellCard` (`reactionWindow.ts`) | `POST /rounds/{id}/reaction-casts` | `cast_reaction_spell_card(uuid, text, uuid, integer)` |
| `resolveCardSwap` | `resolveCardSwap` (`spellCards.ts`) | `POST /rooms/{roomId}/card-swap` | `resolve_card_swap(boolean, uuid)` |

Migration `0175` seeds both rows off, globally and for the Test Room.

* **The cast** returns `{ castId, version }`. `castId` is the cast's first row, as SQL returned it, or null for a card that wrote none. The flag is round-scoped (`useApiForRound`).
* **The swap** returns `{ closedRoundId, version }`. `closedRoundId` is the round whose window the swap closed, or null.
  * It has no round, so its wrapper reads the flag by room (`isPortEnabled(…, roomId)`).
  * With no room id the wrapper stays on the `.rpc`. That is the SQL path that skips the window check. The only caller, `SpellCardPanel`, always sends one.

Both endpoints take the round-row lock, then the window's row lock, as slice 6a does. The swap locks the room's live round (open or closed), if there is one. Each call bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012).

## What C# decides

`ReactionCasting` (`api/src/RollForBrew.Domain/Commands/ReactionCasting.cs`) decides over the round snapshot. Before the call, the endpoint reads three things: the actor (`current_player_id`, an existing bridge), the caller's held card (and, for the swap, their `pending_swap` card), and the window it locked. C# owns every branch of both functions:

* the entry and target checks, including #439's rule that a Courage Token spend is not a card target
* Brew-tal Swap (#318)
* Saucerer's Apprentice and Brew-merang (#316)
* Tea-tally Spent (#342)
* the generic effect-row loop: the table-wide fan-out with its dice, the contested negate with its d20 and provisional negation, the Saving Steep backfire (#308), and the redirect's provisional pointer
* the chaining poll

**Eligibility.** Eligibility after a cast or a swap goes through `ReactionWindows.IsReactionSource`, the one predicate from slice 6a. The cast judges the poll with the card spent and its rows in place (`ReactionWindows.ReopenOrClosePoll`). The swap judges it with the hand changed (`ReactionWindows.EligibleCount`).

These SQL helpers now have C# copies:

| SQL helper | C# copy | Why it is safe to copy |
|---|---|---|
| `_rr_build_copy_inputs` | `ReactionCasting.CopyInputs` | a pure RNG builder; `cast_reaction_spell_card` is its only caller (the SQL resolver that also called it went in `0168`) |
| `_rr_record_backfire` | `ReactionCasting.Backfire` | a pure RNG builder; `cast_reaction_spell_card` is its only caller |
| `_rr_tier_default_dc` | `Rules.TierDefaultDc` (already C#) | pure |
| `_rr_reopen_or_close_reaction_poll` | `ReactionWindows.ReopenOrClosePoll` (since 6a) | — |
| `count_eligible_reaction_holders`, `close_reaction_window` (in the swap) | `ReactionWindows.EligibleCount`, the `CloseReactionWindow` write (since 6a) | — |

## Bridges

**Added: none.** This slice adds no new bridge. The cast calls the bridge slice 5a already made:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `_rr_finish_compelled_cast(uuid, text, uuid, uuid)` | `0172` | every Reaction cast, last, as SQL did | `cast_reaction_spell_card` (until #560 drops it) | #560 drops `cast_reaction_spell_card`. After that only C# calls it, so port it at #560 or #570 |

`current_player_id` stays the actor bridge for both. The swap calls it room-scoped (`current_player_id(null, room)`), as SQL did, so Acting As works in the Test Room.

**Removed: none.** The kept bridge from slice 6a, `open_reaction_window`, is untouched.

## Flip and rollback (human steps, outside play hours)

Preconditions: the API is deployed with this slice, `NEXT_PUBLIC_API_URL` is set, and the API's `CORS_ORIGINS` includes the app origin. A room row beats the global row. The Test Room rows are seeded off, so flip them on first. The global flip alone would leave the Test Room on SQL.

```sql
-- 1. Test Room first. In a round there: cast Brew-tal Swap at a target, counter an Action cast with
--    a CARD Reaction (Saving Steep), and swap away a held Reaction card while a window is open.
update public.port_flags set enabled = true
 where slice in ('castReactionSpellCard', 'resolveCardSwap')
   and room_id in (select id from public.rooms where is_test);

-- 2. Then global.
update public.port_flags set enabled = true
 where room_id is null and slice in ('castReactionSpellCard', 'resolveCardSwap');
```

Rollback is instant and needs no deploy. It is safe mid-window, because both paths write the same rows: casts, deck locations, window status and poll round.

```sql
update public.port_flags set enabled = false
 where slice in ('castReactionSpellCard', 'resolveCardSwap');
```

## SQL-deletion list (#560, after the flip)

* Drop `cast_reaction_spell_card` and `resolve_card_swap`, and the two flags' four rows (global and Test Room).
* With them, drop `_rr_build_copy_inputs` and `_rr_record_backfire`, which have no other caller. `_rr_tier_default_dc` has no SQL caller left either.
* `_rr_reopen_or_close_reaction_poll` is dead once `cast_reaction_spell_card` goes. Revoke `rfb_api` on it (`0173`).
* `close_reaction_window` keeps one SQL caller, `open_reaction_window` (the kept bridge). `count_eligible_reaction_holders` and `_is_reaction_source` keep `open_reaction_window` and TS `countEligibleReactionHolders` (stall). See `reaction-window-bridges.md`.
* `_rr_finish_compelled_cast` stays, because C# calls it. See its "Goes when" column.

Check `sql-call-graph.md` again before dropping each one.

## Known differences from the SQL path

* SQL raised most refusals as plain exceptions. They now have API codes (see `error-codes.md`), and `detail` carries SQL's sentence. The cast action shows `detail` through `resolveSpellCastError`, as before.
* **The d20s and dice** come from `RandomDieRoller`, not Postgres `random()`: the contested-negate d20, the backfire's extra draws, the copy RNG and the table-wide dice.
  * A table-wide fan-out writes its rows in ordinal player-id order. SQL's loop had no `order by`.
* **Missing things.**
  * A cast on a round that does not exist is `round_not_found` (404). SQL answered `RFB04`.
  * A swap naming a room that does not exist is `room_not_found` (404). SQL went ahead without the window check.
* **Swap locks.** With a live round, the swap now takes the round-row lock before the window lock. SQL took only the window lock.
* **Copy and backfire scope.**
  * The Saucerer's Apprentice copy and the backfire read the victim group's rows from the snapshot. That is every cast of that card instance in the room's rounds.
  * SQL read every round in every room. An instance reused in another room could add extra, unused `by_cast` keys on SQL, or an extra backfire transform from an older cast.
  * Within one room both paths read the same rows.
* **Version bumps.**
  * On the SQL path, neither command sent a `room-changed` of its own. The server action's `broadcastRoomChanged` sent an unversioned one.
  * On the API path, every call that writes sends one, versioned. A swap with no live round still bumps, because the hand changed. The action's follow-up send still goes.
  * Remove the follow-up with the `.rpc` branch at #560.
