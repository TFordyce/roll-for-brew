# Stall enforcement: flag and bridges (slice 7, #561)

Stalls are enforced when a room loads, with no scheduler. `GET /rooms/{id}/view` reads the room as before. When the room's `stallCheck` flag is on and the stall clock fires, it opens a write transaction on that round, applies the action, bumps `rooms.version`, sends `room-changed` and returns the fresh view. A stalled room moves on when anyone's deadline timer (`nextStallDeadline`) refetches the view, or when anyone opens the page.

Merging changes nothing for players. With no row, or with the row off, the view never writes, and the client's interim `enforceStall` server action keeps calling the SQL stall RPCs, as before.

| Flag (`port_flags.slice`) | Where it is read | What it switches |
|---|---|---|
| `stallCheck` | C#: `StallEnforcer.LoadView` (`PortFlags.PortFlagOn`). TS: `enforceRoomStall` (`src/app/rounds/roomStall.ts`) | On: the view enforces, and `enforceStall` returns at once. Off: the view is read-only, and `enforceStall` runs the SQL path. |

Migration `0177` seeds the global row and the Test Room row off. The flag is **room-scoped**: a room row beats the global row, in C# and in TS alike. This is the first flag C# reads itself. The view has a room id, so a per-room flag is cheap, and the TS side reads the same row, so the two sides never both enforce. If they did, it would still be safe: each SQL stall RPC re-checks under its own locks, and C# decides again under the round lock.

## What C# decides

`StallCheck.Check(RoundSnapshot, dbNow) -> StallAction?` (`api/src/RollForBrew.Domain/Commands/StallCheck.cs`) is pure. It ports `enforceStallTimeout` (`src/app/rounds/stallEnforcement.ts`) and the room's share of `auto_decline_stalled_round_replays`, and it answers at most one action, in the TS order:

| Action | When (5-minute clock, `dbNow - since >= 5 min`) | SQL / TS it replaces | Then advances? |
|---|---|---|---|
| `AutoDeclineStalledReplay` | the room's oldest `pending_round_replay` is 5 minutes old | `auto_decline_stalled_round_replays` (room-scoped here) | no |
| `CancelStalledRound` | an open round, from `started_at` | `cancelRound` | no |
| `ForfeitStalledCompelledCasts` | Layer 0, a compelled Action cast still owed, from `closed_at` (**checked first**) | `forfeit_stalled_compelled_casts` | yes |
| `ExcludeStalledRollers` | expected rollers who have not rolled, from the Layer's start | `excludeRoundParticipant` per player, then `cancelRound` at Layer 0 when fewer than 2 are left | yes, unless it cancels |
| `ReleaseStalledHolds` | Layer 0, everyone rolled, a Pending Spell Die, deferred reroll target or Revolt pick still held | `resolve_stalled_pending_spell_dice`, `resolve_stalled_pending_forced_reroll_casts`, `resolve_stalled_revolt_picks`, together | yes |
| `RecoverReactionWindow` | Layer 0, everyone rolled, the window open with no Reaction Source left | `close_reaction_window` (stall recovery) | yes |
| `TimeOutStalledReactionWindow` | Layer 0, everyone rolled, the window's poll round is 5 minutes old | `time_out_reaction_window` | yes |

The Layer's start is `StallDeadline.LayerStart`, the same rule the view's `nextStallDeadline` uses. At Layer 0 that is the later of the Compelled Cast step's end (or `closed_at`) and the Layer-0 window's `closed_at`. At a tie Layer it is when the Layer was entered.

**Holds come from `LayerReadiness`** (#467). Expected rollers, the Compelled Cast hold and the three Layer-0 cast holds are all read from `LayerReadiness.Of`. Each `LayerHold` now carries the cast ids that hold it, so stall recovery releases exactly what readiness says holds the Layer. The per-kind hold predicates are no longer repeated in stall enforcement.

`StallEnforcement` applies the action under the round lock. It runs `StallCheck` again on the snapshot loaded under the lock, and writes only if the clock still fires for that round. "Then advances" means the same transaction reloads and runs `AdvanceRound` (`stallCleared`), with its broadcasts.

## Locks and concurrency

The write takes the round-row lock (`RoomStore.Advance`), then the round's newest open window's row lock (`ReactionWindowEndpoints.LockOpenWindow`), in the same order as every other window command. Two loads that fire at once serialise on the round lock, and the second one finds nothing left to do (tested in `StallCheckHttpTests`). The replay auto-decline locks the resolved round, which the replay confirm and decline endpoints also lock.

One load applies at most 3 actions before it answers. If a stall write fails, the view logs `rfb-stall-check-failed` and returns the read it already has, just as `enforceStall` logged and carried on. The write rolls back, and the next load tries again.

## Bridges

**Added: none.** Every write is C#, or a bridge that already exists:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `_forfeit_compelled_card(uuid, text, text)` | `0166` | `ForfeitStalledCompelledCasts` (reason `stall`), and Layer-0 `ExcludeStalledRollers` (reason `excluded`) | `_forfeit_untargetable_compelled_reactions`, `forfeit_stalled_compelled_casts`, `_auto_pass_reaction_window` | #570 sweep, once the compelled-card SQL goes |
| `_forfeit_untargetable_compelled_reactions(uuid)`, `open_reaction_window(uuid, integer)` | `0164` | `AdvanceRound`, after an action that advances | — | #560 / #570 (see `reaction-window-bridges.md`) |

The view's read bridges (`Bridges` in `RoomViewLoader.cs`) are unchanged.

**Snapshot additions** (no grants, because `rfb_api` has table DML, `0157`): each `spell_reaction_windows` row's `closed_at`, and the room's `pending_round_replay` rows.

**New C# copies of SQL helpers:**

| SQL | C# copy |
|---|---|
| `get_compelled_cast_step` (`ended_at`) | `StallCheck.CompelledStepEndedAt` |
| `get_compelled_cast_step` (`waiting_on`) | the `CompelledCast` hold in `LayerReadiness` |
| `get_layer_zero_window_closed_at` | `StallCheck.LayerZeroWindowClosedAt` |
| `get_current_layer_roller_ids`, `getLayerEnteredAt` | `LayerState.RolledIds`, `StallCheck.LayerEnteredAt` |
| `get_expected_layer_roller_ids` | `LayerState.ExpectedRollerIds` (already a port) |
| `resolve_stalled_*` writes | `SetCastDiceRoll`, `AbandonHeldCasts` (`WritePersister`) |

## Flip and rollback (human steps, outside play hours)

Preconditions: the API is deployed with this slice. Flip the Test Room first: its row is seeded off, so a global flip alone would leave the Test Room on the interim path.

```sql
-- 1. Test Room first. Leave a round open for 5 minutes and reload: it is cancelled. Close one,
--    leave a player unrolled for 5 minutes and let the deadline timer fire: they are excluded.
update public.port_flags set enabled = true
 where slice = 'stallCheck' and room_id in (select id from public.rooms where is_test);

-- 2. Then global.
update public.port_flags set enabled = true where slice = 'stallCheck' and room_id is null;
```

Rollback is instant and needs no deploy. Both paths write the same rows.

```sql
update public.port_flags set enabled = false where slice = 'stallCheck';
```

Check the Cloud Run logs (service `rfb-api`) for `rfb-stall-check-failed` after the flip.

## SQL-deletion list (#562, after the flip)

* Delete `enforceStall` (`src/app/rounds/enforceStall.ts`), `roomStall.ts`, `stallEnforcement.ts`, the `RoomViewProvider` call (resync then only refetches), and the TS stall wrappers in `src/lib/supabase/stall.ts` that have no other caller.
* Drop `resolve_stalled_pending_spell_dice`, `resolve_stalled_pending_forced_reroll_casts`, `resolve_stalled_revolt_picks`, `forfeit_stalled_compelled_casts`, `auto_decline_stalled_round_replays` and `get_current_layer_roller_ids`, and the flag's two rows.
* `get_compelled_cast_step`, `get_layer_zero_window_closed_at` and `get_expected_layer_roller_ids` stay while the view's read bridges call them. `get_open_reaction_window`, `count_eligible_reaction_holders` and `get_reaction_window_skip_vote` lose their stall caller here. See `reaction-window-bridges.md` for what else keeps them.
* `_rr_mark_replay_cast_scrapped` loses `auto_decline_stalled_round_replays` as a caller.

Check `sql-call-graph.md` again before dropping each one.

## Known differences from the SQL path

* The replay auto-decline is room-scoped: loading a room clears only that room's stalled decision. `auto_decline_stalled_round_replays` cleared every room's. `POST /rounds` still sweeps every room first, as before.
* One load applies one action at a time and then reads again, at most 3 times. `enforceStall` ran the replay sweep and one round action per resync.
* Forfeited players are the players `LayerReadiness` says owe a compelled Action cast. SQL listed only those whose `_forfeit_compelled_card` returned true. Nothing reads that list.
* Stall writes are made by the viewer's request, and the actor GUC is the viewer, as it was for the SQL RPCs. Spectators can trigger them, as they could before.
