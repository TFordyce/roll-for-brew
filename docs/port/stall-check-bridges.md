# Stall enforcement: bridges (slice 7, #561; retired #562)

> **#672:** every write bridge still listed below was ported to C# at #672, and the #672 drop PR (migration `0188`) drops it, with every helper only it reached. The tables are kept as history; see the #672 section of `slice-2b-parity-audit.md`.

Stalls are enforced when a room loads, with no scheduler. `GET /rooms/{id}/view` reads the room as before. When the stall clock fires, it opens a write transaction on that round, applies the action, bumps `rooms.version`, sends `room-changed` and returns the fresh view. A stalled room moves on when anyone's deadline timer (`nextStallDeadline`) refetches the view, or when anyone opens the page.

Since #562 this is the only stall enforcement, in every room. The client's interim `enforceStall` server action, `roomStall.ts`, `stallEnforcement.ts` and the SQL stall sweeps are deleted (migration `0181`), and neither C# nor TS reads the `stallCheck` flag any more.

| Flag (`port_flags.slice`) | Status |
|---|---|
| `stallCheck` | Retired at #562, read by nothing. Migration `0177` seeded the global row and the Test Room row off. The Test Room row went on on 1 Dec 2026. `0181` leaves both rows as they are (race guard, see `port-flags.md`), and a later migration deletes them. |

## What C# decides

`StallCheck.Check(RoundSnapshot, dbNow) -> StallAction?` (`api/src/RollForBrew.Domain/Commands/StallCheck.cs`) is pure. It ports `enforceStallTimeout` (`src/app/rounds/stallEnforcement.ts`, deleted at #562) and the room's share of `auto_decline_stalled_round_replays`, and it answers at most one action, in the TS order:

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
| `_forfeit_compelled_card(uuid, text, text)` | `0166` | `ForfeitStalledCompelledCasts` (reason `stall`), and Layer-0 `ExcludeStalledRollers` (reason `excluded`) | `_forfeit_untargetable_compelled_reactions`, `forfeit_stalled_compelled_casts`, `_auto_pass_reaction_window` | #570 sweep, once the compelled-card SQL goes. **Ported at #672** (`_forfeit_compelled_card` → `Compelled.Forfeit`); dropped in `0188` |
| `_forfeit_untargetable_compelled_reactions(uuid)`, `open_reaction_window(uuid, integer)` | `0164` | `AdvanceRound`, after an action that advances | — | #560 / #570 (see `reaction-window-bridges.md`). **Ported at #672** (`_forfeit_untargetable_compelled_reactions` → `Compelled.ForfeitUntargetableReactions`); dropped in `0188` |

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

## Rollback

There is no flag to turn off now. Recovering the SQL path means reverting the #562 PR and re-creating the functions `0181` dropped in a new migration, because reverting a migration file does not undo it. Check the Cloud Run logs (service `rfb-api`) for `rfb-stall-check-failed`.

## SQL deleted at #562 (migration 0181)

* **TS:** `enforceStall` (`src/app/rounds/enforceStall.ts`), `roomStall.ts`, `stallEnforcement.ts` and `src/lib/game/stallTimeout.ts` are deleted, and so are the `RoomViewProvider` call (a resync only refetches now), the stall wrappers in `src/lib/supabase/stall.ts`, `autoDeclineStalledRoundReplays` and the reaction-window reads and commands only stall enforcement used (`getOpenReactionWindow`, `getReactionSkipVote`, `countEligibleReactionHolders`, `timeOutReactionWindow`, `closeReactionWindow`). `stall.ts` kept `getExpectedLayerRollerIds` and `getCurrentLayerRollerIds` for the Test Room's roll-for-others panel; #663 replaced both with `getLayerRollers` over the API, and #585 later removed `stall.ts` and `getLayerRollers` once `room.activeRound.expectedRollerIds` moved into the room view.
* **C#:** `StallEnforcer` no longer reads the flag. It was the only caller of `PortFlags.PortFlagOn`, so that is deleted too.
* **Dropped:** `resolve_stalled_pending_spell_dice`, `resolve_stalled_pending_forced_reroll_casts`, `resolve_stalled_revolt_picks`, `forfeit_stalled_compelled_casts`, `auto_decline_stalled_round_replays`, `get_open_reaction_window` and `get_reaction_window_skip_vote`, plus the helpers left with no caller: `_reaction_window_waiting_on`, `_reaction_skip_threshold` and `has_passed_reaction_poll`.
* **Kept**, because reachability over the live bodies (comments and strings stripped), TS `.rpc` calls and C# string literals still reaches them:
  * `get_current_layer_roller_ids` and `get_expected_layer_roller_ids`: `LiveRollForOthers.tsx` read them through `.rpc`. The deletion list here once named `get_current_layer_roller_ids`, but that panel still called it. #663 moved the panel to `GET /rounds/{id}/layers/{layer}/rollers` (`LayerReadiness`), and #585 later folded that into `GET /rooms/{id}/view` (`room.activeRound.expectedRollerIds`) and removed the standalone endpoint; see [postgrest-callers.md](postgrest-callers.md).
  * `get_compelled_cast_step`, `get_layer_zero_window_closed_at` and `get_expected_layer_roller_ids`: the view's read bridges.
  * `count_eligible_reaction_holders`, `_is_reaction_source` and `holds_usable_reaction_card`: `open_reaction_window` calls the first.
  * `_rr_mark_replay_cast_scrapped`: `_rr_scrap_round` still calls it.
  * `open_reaction_window`, `close_reaction_window`, `_forfeit_compelled_card` and `_forfeit_untargetable_compelled_reactions`: C# bridges, deferred to #570.
* **Grants left for the #570 sweep:** `authenticated` EXECUTE on functions that no TS `.rpc` calls now: `count_eligible_reaction_holders`, `holds_usable_reaction_card`, `get_compelled_cast_step`, `get_layer_zero_window_closed_at`, `open_reaction_window` and `close_reaction_window`. No table grant is revoked: the dropped functions bar `has_passed_reaction_poll` were SECURITY DEFINER, and that one was only reached through them.

## Known differences from the SQL path

* The replay auto-decline is room-scoped: loading a room clears only that room's stalled decision. `auto_decline_stalled_round_replays` cleared every room's. `POST /rounds` still sweeps every room first, as before.
* One load applies one action at a time and then reads again, at most 3 times. `enforceStall` ran the replay sweep and one round action per resync.
* Forfeited players are the players `LayerReadiness` says owe a compelled Action cast. SQL listed only those whose `_forfeit_compelled_card` returned true. Nothing reads that list.
* Stall writes are made by the viewer's request, and the actor GUC is the viewer, as it was for the SQL RPCs. Spectators can trigger them, as they could before.
* Since #562 every room enforces, with no flag. Before, a room whose `stallCheck` row was off left the job to `enforceStall`.
