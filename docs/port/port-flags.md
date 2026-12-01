# Port flags (issue #536)

`public.port_flags` (migration `0158_port_flags.sql`) switches one TS wrapper between its SQL `.rpc` and the C# API.
`isPortEnabled(supabase, slice, roomId?)` in `src/lib/api/portFlags.ts` reads it: a room row beats the global row
(`room_id` null); no row or a read error means off (`.rpc`). A wrapper with no room id sees only the global row.

## Adding a flagged wrapper (#538, #565-568)

1. Add the endpoint in `api/` with `.Produces<T>()` and `.WithName("<wrapperName>")`.
2. `npm run gen:api` (needs the .NET SDK); commit `api/openapi/RollForBrew.Api.json` and `src/lib/api/schema.d.ts`.
3. Add a method to `ApiClient` in `src/lib/api/client.ts` (typed from `schema.d.ts`).
4. In the wrapper, keep the signature, add an optional trailing `api` injection param, and branch:
   `if (await isPortEnabled(supabase, "<wrapperName>", roomId)) return (await api().xxx()).field;` else the existing `.rpc`.
5. Unit-test both branches and room scoping like `src/lib/api/portFlags.test.ts`.

CI regenerates the contract and fails on `git diff` drift. The app needs `NEXT_PUBLIC_API_URL` (API base URL) wherever a flag is on.

## Flip on `getActingAs` (human step, not run by the agent)

Precondition: API deployed, `NEXT_PUBLIC_API_URL` set in Vercel, API `CORS_ORIGINS` includes the app origin.
The first slice has no room id, so the flag is global (all rooms), not Test-Room-only. Verify as an admin in the Test Room
(Acting As badge shows the same player as before; Network tab shows `GET /acting-as`).

```sql
insert into public.port_flags (slice, enabled) values ('getActingAs', true)
on conflict (slice, room_id) do update set enabled = true;
```

Rollback (instant, no deploy):

```sql
update public.port_flags set enabled = false where slice = 'getActingAs' and room_id is null;
-- or: delete from public.port_flags where slice = 'getActingAs';
```

Per-room scoping works by inserting `(slice, room_id)` rows (a room row overrides the global one); no wrapper passes a room id since `room_view` was retired (#541).

## Retired: room entry and set Acting As (#568)

The `enterTodaysRoom` and `setActingAs` flags are gone, with the `.rpc` branches in `src/lib/supabase/rooms.ts` and `actingAs.ts`. Room entry (`POST /rooms/today/entry`) and set Acting As (`PUT /acting-as`) go to the API only; `getActingAs` keeps its own flag. Both flags were on globally from 7 Nov 2026 and soaked 9 to 13 Nov with no rollback (recorded on #568). To roll back, revert the retirement PRs.

Room entry that creates a seat bumps `rooms.version` and sends `room-changed` in its transaction (spec #533, 7 Nov 2026). Re-entering creates nothing and sends nothing. Set Acting As stays silent.

Bridge: `current_player_id` only, which stays until its last SQL caller is gone. `enter_todays_room` and `set_acting_as` are dropped by the follow-up migration.

## Orders slice flags (#565, human step, not run by the agent)

Slices `submitOrder`, `getMyOrderForRound`, `getMyMostRecentOrder` (global rows; wrappers have no room id).
Endpoints: `PUT /rounds/{roundId}/order`, `GET /rounds/{roundId}/order`, `GET /orders/latest`. Same precondition and
rollback shape as `getActingAs`. Flip `submitOrder` first (the Order Window rules live in C# on that path).
The SQL `submit_order` and the `orders` grants stay until a 5-play-day soak; retirement is a separate human-gated step.
On the API path, `PUT /rounds/{roundId}/order` bumps `rooms.version` and sends `room-changed` in its transaction (ADR 0011). The client's follow-up `notifyOrderChangedAction` still sends an unversioned `room-changed` for the SQL path. Remove it with the `.rpc` branch when `submit_order` retires.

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
* Interim `enforceStall(roomId)` (`src/app/rounds/enforceStall.ts`) runs the stall timeout and the replay auto-decline on mount, resync and the deadline timer. Since slice 7 (#561) it stands down for a room whose `stallCheck` flag is on, because the view then enforces stalls itself. It is deleted with #562.
* The view drops a round the moment it resolves, so `RoomScreen` keeps `RoundReveal` mounted until its results timer fires (`onRevealed` / `onResultsDone`).
* The Test Room now shows the same panels as the home page (rating aside), driven by `viewer.panels`; its "Roll For" list is read from SQL in the browser (`LiveRollForOthers`) because the view has no per-other-player roll duties.

## Retired: spell draws (#553, #554)

The `recordPendingSpellDraw`, `drawPendingSpellCard`, `drawPendingSpellCardManual` and `drawSpellCardAs` flags are gone. Their wrappers call the API only and the SQL they used to fall back to is deleted (migration `0171`). All four were flipped on 29 Nov 2026 (Test Room rows, then global; recorded on #554) and Tom waived the soak. See `spell-draws-bridges.md`.

## Spell casting (#555, human step, not run by the agent)

Slices `castSpellCard`, `setSpellCastTarget` and `endActiveEffect`, seeded off by migration `0172`, globally and for the Test Room. The wrappers in `src/lib/supabase/spellCasts.ts` decide with `useApiForRound` (`src/lib/supabase/rounds.ts`), so the Test Room row switches only that room, and it must be flipped on before the global row matters there. Flip SQL, rollback and the bridges: `spell-casting-bridges.md`.

## Spell dice, Revolt pick and Courage Token (#556, human step, not run by the agent)

Slices `resolvePendingSpellDieInApp`, `resolvePendingSpellDieManual`, `setTeaPartyRevoltTarget` and `spendCourageToken`, seeded off by migration `0173`, globally and for the Test Room. The wrappers in `src/lib/supabase/spellCasts.ts` and `reactionWindow.ts` decide with `useApiForRound`, so the Test Room row switches only that room, and it must be flipped on before the global row matters there. Flip SQL, rollback and the bridge: `spell-dice-bridges.md`.

## Retired: Reaction Windows, Reaction casts and the card swap (#558, #559, #560)

The `passReactionWindow`, `voteSkipReactionWindow`, `timeOutReactionWindow`, `closeReactionWindow`, `castReactionSpellCard` and `resolveCardSwap` wrappers call the API only and read no flag, and the SQL they used to fall back to is deleted (migration `0179`; `close_reaction_window` stays as a callee of the kept `open_reaction_window` bridge). All six were flipped on 29 Nov 2026 (recorded on #560) and Tom waived the soak. **Race guard:** `0179` leaves the 12 rows (global + Test Room) in place and enabled, because the previous app build, which can still serve for a minute or two after the migration applies, falls back to the dropped `.rpc` when a row is missing. Neither the new app nor C# reads them. A later migration deletes them, in the next release alongside the slice 5 (#557) drop. See `reaction-window-bridges.md` and `reaction-cast-bridges.md`.

## Retired: admin commands (#563, #564)

The `adminGetCardAssignments`, `adminAllocateSpellCard`, `adminUnassignSpellCard`, `adminDeleteRound` and `endTestSession` wrappers (`adminCards.ts`, `adminRounds.ts`, `actingAs.ts`) call the API only and read no flag, and the SQL they used to fall back to is deleted (migration `0182`). The three card flags were flipped on globally on 1 Dec 2026; `adminDeleteRound` and `endTestSession` went Test Room first, then global. Tom waived the soak. **Race guard:** `0182` leaves the 7 rows (five global, two Test Room) in place, because the previous app build, which can still serve for a minute or two after the migration applies, falls back to the dropped `.rpc` when a row is missing or off. Neither the new app nor C# reads them. A later migration deletes them, in the release after `0182`. The bridges: `admin-command-bridges.md`.

## Stall enforcement (#561, human step, not run by the agent)

Slice `stallCheck`, seeded off by migration `0177`, globally and for the Test Room. It is room-scoped: on for a room, `GET /rooms/{id}/view` runs the stall clock (`StallCheck`) and applies what fires under the round lock, and the interim `enforceStall` server action stands down for that room. C# and TS read the same row. Flip SQL, rollback and the bridges: `stall-check-bridges.md`.
