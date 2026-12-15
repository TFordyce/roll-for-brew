# Port flags (issue #536, retired #662)

`public.port_flags` (migration `0158_port_flags.sql`) switched one TS wrapper between its SQL `.rpc` and the C# API, and
`isPortEnabled` in `src/lib/api/portFlags.ts` read it. Since the Filler retire (#662) every wrapper calls the API only and
nothing reads the table: `isPortEnabled` is deleted, and migration `0185` (#664) dropped the table after one release as a
race guard. There is no flag to flip and no SQL fallback, so rolling back a slice means reverting its retirement PRs. The sections below record how each slice was retired.

## Adding an API wrapper

1. Add the endpoint in `api/` with `.Produces<T>()` and `.WithName("<wrapperName>")`.
2. `npm run gen:api` (needs the .NET SDK); commit `api/openapi/RollForBrew.Api.json` and `src/lib/api/schema.d.ts`.
3. Add a method to `ApiClient` in `src/lib/api/client.ts` (typed from `schema.d.ts`).
4. In the wrapper, keep the signature, add an optional trailing `api` injection param and call it. If callers switch on an
   old SQLSTATE (`RFBxx`), rethrow the refusal in that shape with `withSqlStates` (`src/lib/api/sqlState.ts`).
5. Unit-test the call and any rethrown codes.

CI regenerates the contract and fails on `git diff` drift. The app needs `NEXT_PUBLIC_API_URL` (API base URL).

## Retired: the Filler slice (#565, #566, #567, #568, #662)

Orders, brew ratings, spell card ratings, modifier adjustments and get Acting As. Their 11 flags (`submitOrder`,
`getMyOrderForRound`, `getMyMostRecentOrder`, `submitBrewRating`, `withdrawBrewRating`, `rateSpellCard`,
`withdrawSpellCardRating`, `logModifierAdjustment`, `deleteModifierAdjustment`, `adminDeleteModifierAdjustment`,
`getActingAs`) went on globally at 07:18 UTC on 4 Dec 2026, and Tom shipped the retire on tests the same day, with no log
gate. What #662 changed:

* `orders.ts`, `brewRatings.ts`, `spellCardRatings.ts`, `modifierAdjustments.ts` and `actingAs.ts` call the API only.
  The reads that used PostgREST went too: Settings' list of today's adjustments
  (`GET /rooms/{roomId}/modifier-adjustments`), the admin page's recent list (`GET /modifier-adjustments/recent`) and
  the roster's breakdown (`GET /rooms/{roomId}/players/{playerId}/modifier-breakdown`, was SQL `get_modifier_breakdown`).
* The wrappers with no app caller are deleted with their endpoints: `getActingAsPlayerId` (`GET /acting-as`),
  `getMyOrderForRound` (`GET /rounds/{roundId}/order`) and `getMyMostRecentOrder` (`GET /orders/latest`). The API's auth
  tests (`ApiAuthHttpTests`, was `ActingAsHttpTests`) now probe `GET /rooms/{roomId}/modifier-adjustments`.
* `notifyOrderChangedAction` is deleted. `PUT /rounds/{roundId}/order` bumps `rooms.version` and sends `room-changed`
  in its transaction (ADR 0011), so the client's follow-up unversioned broadcast was only ever for the SQL path.
* The Order pickers, Settings and the admin adjustments page still switch on `RFB10-12`, `RFB19-21` and `RFB28-30`.
  With the flags on they got the API's problem codes instead, so a closed Order Window or a refused adjustment showed
  the generic error. The wrappers now rethrow those refusals as their SQLSTATEs (`withSqlStates`).
* Migration `0184` (EF-scripted) drops the ten functions. See the parity audit's *Retired at #662* for the
  reachability check and the TS tests it retired. **Race guard:** `0184` keeps `port_flags` and every row in it.
  Supabase applies it on merge a few minutes before Vercel deploys, and the previous app build, still serving then,
  reads the Filler flags: with the rows on it keeps calling the API, which needs none of the dropped SQL. Without the
  table it would fall back to the dropped `.rpc` and every order, rating and adjustment write would fail until Vercel
  caught up. Neither the new app nor C# reads the table; `0185` (#664) dropped it.

## Retired: room entry and set Acting As (#568)

The `enterTodaysRoom` and `setActingAs` flags are gone, with the `.rpc` branches in `src/lib/supabase/rooms.ts` and `actingAs.ts`. Room entry (`POST /rooms/today/entry`) and set Acting As (`PUT /acting-as`) go to the API only. `getActingAs` kept its own flag until #662. Both flags were on globally from 7 Nov 2026 and soaked 9 to 13 Nov with no rollback (recorded on #568). To roll back, revert the retirement PRs.

Room entry that creates a seat bumps `rooms.version` and sends `room-changed` in its transaction (spec #533, 7 Nov 2026). Re-entering creates nothing and sends nothing. Set Acting As stays silent.

Bridge: `current_player_id` only, which stays until its last SQL caller is gone. `enter_todays_room` and `set_acting_as` are dropped by the follow-up migration.

## Retired: round advancement, Round Recap and Round Backfill (#549)

The `advanceRound`, `advanceRoundAuthoritative`, `getRoundRecap` and `adminBackfillRound` flags are gone. Their wrappers call the API only and the SQL they used to fall back to is deleted. See `advance-round-bridges.md` and `recap-backfill-bridges.md`.

## Retired: round lifecycle and roll submission (#550, #551, #552)

The `startRound`, `declareIn`, `declareInLate`, `withdrawDeclaration`, `closeRound`, `cancelRound`, `excludeRoundParticipant`, `confirmRoundReplay`, `declineRoundReplay`, `submitRoll`, `submitManualRoll`, `submitRollAs`, `submitManualRollAs` and `adminProxyRoll` flags are gone. Their wrappers call the API only and the SQL they used to fall back to is deleted (migration `0169`). All 14 soaked 16 to 20 Nov 2026 with no rollback (recorded on #552). See `round-lifecycle-bridges.md` and `roll-submission-bridges.md`.

## `room_view` (slice 1, #539; retired #541)

Both room pages render from the C# API's `GET /rooms/{id}/view`. The `room_view` flag, the legacy per-panel page path and its render-time reads were deleted after the 12-16 Oct 2026 soak (migration `0161`), so there is no flag to flip and no SQL fallback: an API failure on load surfaces as a page error. To roll back, revert the retirement PR.

What the pages do (shells around `RoomViewProvider` + `RoomScreen`):

* The server component runs room entry, calls the view server-to-server with the user's JWT and passes it as `initialView`.
* One store (`src/lib/room/roomViewStore.ts`) holds the view. A response lands only if its request sequence is newer **and** its `version` is not lower (equal is accepted: `rooms.version` is not bumped by SQL writes yet). Refetches coalesce into one follow-up.
* One channel listener refetches on the old broadcast names and `room-changed`; the store also refetches on resubscribe, tab visible and when `nextStallDeadline` passes. No polling, no `router.refresh()`.
* The panels' own `refresh` calls go through `useRoomRefresh()`: `store.refetch()` under the provider, `router.refresh()` otherwise.
* Loading the view enforces stalls (C# `StallCheck`, slice 7). The interim `enforceStall` server action was deleted at #562, so a resync, a tab coming back and the deadline timer just refetch the view.
* The view drops a round the moment it resolves, so `RoomScreen` keeps `RoundReveal` mounted until its results timer fires (`onRevealed` / `onResultsDone`).
* The Test Room now shows the same panels as the home page (rating aside), driven by `viewer.panels`; since #585 its "Roll For" list (`LiveRollForOthers`) also reads directly from `room.activeRound.expectedRollerIds` and `rolledPlayerIds` in the view.

## Retired: spell draws (#553, #554)

The `recordPendingSpellDraw`, `drawPendingSpellCard`, `drawPendingSpellCardManual` and `drawSpellCardAs` flags are gone. Their wrappers call the API only and the SQL they used to fall back to is deleted (migration `0171`). All four were flipped on 29 Nov 2026 (Test Room rows, then global; recorded on #554) and Tom waived the soak. See `spell-draws-bridges.md`.

## Retired: spell casting, spell dice, Revolt pick and Courage Token (#555, #556, #557)

The `castSpellCard`, `setSpellCastTarget`, `endActiveEffect`, `resolvePendingSpellDieInApp`, `resolvePendingSpellDieManual`, `setTeaPartyRevoltTarget` and `spendCourageToken` wrappers call the API only and read no flag, and the SQL they used to fall back to is deleted (migration `0180`). All seven were flipped on 29 Nov 2026 (Test Room rows about 17:25 UTC, global about 22:07 UTC; recorded on #557) and Tom waived the soak. **Race guard:** `0180` leaves the 14 rows (global + Test Room) in place and enabled, because the previous app build, which can still serve for a minute or two after the migration applies, falls back to the dropped `.rpc` when a row is missing. Neither the new app nor C# reads them. `0185` (#664) dropped the table with them. See `spell-casting-bridges.md` and `spell-dice-bridges.md`.

## Retired: Reaction Windows, Reaction casts and the card swap (#558, #559, #560)

The `passReactionWindow`, `voteSkipReactionWindow`, `timeOutReactionWindow`, `closeReactionWindow`, `castReactionSpellCard` and `resolveCardSwap` wrappers call the API only and read no flag, and the SQL they used to fall back to is deleted (migration `0179`; `close_reaction_window` stays as a callee of the kept `open_reaction_window` bridge). All six were flipped on 29 Nov 2026 (recorded on #560) and Tom waived the soak. **Race guard:** `0179` left the 12 rows (global + Test Room) in place and enabled for one release, because the previous app build, which could still serve for a minute or two after the migration applied, fell back to the dropped `.rpc` when a row was missing. `0180` (the #557 drop) deletes them. See `reaction-window-bridges.md` and `reaction-cast-bridges.md`.

## Retired: admin commands (#563, #564)

The `adminGetCardAssignments`, `adminAllocateSpellCard`, `adminUnassignSpellCard`, `adminDeleteRound` and `endTestSession` wrappers (`adminCards.ts`, `adminRounds.ts`, `actingAs.ts`) call the API only and read no flag, and the SQL they used to fall back to is deleted (migration `0182`). The three card flags were flipped on globally on 1 Dec 2026; `adminDeleteRound` and `endTestSession` went Test Room first, then global. Tom waived the soak. **Race guard:** `0182` leaves the 7 rows (five global, two Test Room) in place, because the previous app build, which can still serve for a minute or two after the migration applies, falls back to the dropped `.rpc` when a row is missing or off. Neither the new app nor C# reads them. `0185` (#664) dropped the table with them. The bridges: `admin-command-bridges.md`.

## Retired: stall enforcement (#561, #562)

`GET /rooms/{id}/view` runs the stall clock (`StallCheck`) and applies what fires under the round lock, in every room. Since #562 neither C# nor TS reads the `stallCheck` flag: the interim `enforceStall` server action and the SQL stall sweeps are deleted (migration `0181`). Both rows were on by 21:16 UTC on 1 Dec 2026 (Test Room first) and Tom waived the soak. **Race guard:** `0181` leaves the two rows (global + Test Room) as they are, because the previous app build, which can still serve for a minute or two after the migration applies, stands down only where its row is on. `0185` (#664) dropped the table with them. See `stall-check-bridges.md`.
