# Reaction Window lifecycle: flags and bridges (slice 6a, #558)

Four Reaction Window commands run through the C# API, each behind its own flag: pass, Skip vote, the stall backstop's time-out, and stall recovery's close. Merging changes nothing for players. With no row, or with the row off, every wrapper keeps its SQL `.rpc`. The room view's window reads moved to C# unflagged, like every other read in `GET /rooms/{id}/view`.

| Flag (`port_flags.slice`) | Wrapper (`reactionWindow.ts`) | Endpoint | SQL it replaces |
|---|---|---|---|
| `passReactionWindow` | `passReactionWindow` | `POST /rounds/{id}/reaction-window/pass` | `pass_reaction_window(uuid)` |
| `voteSkipReactionWindow` | `voteSkipReactionWindow` | `POST /rounds/{id}/reaction-window/skip-vote` | `vote_skip_reaction_window(uuid)` |
| `timeOutReactionWindow` | `timeOutReactionWindow` | `POST /rounds/{id}/reaction-window/time-out` | `time_out_reaction_window(uuid)` |
| `closeReactionWindow` | `closeReactionWindow` | `POST /rounds/{id}/reaction-windows/{windowId}/close` | `close_reaction_window(uuid)` (stall recovery) |

Migration `0174` seeds all four rows off, globally and for the Test Room. Pass, Skip vote and close return `{ closed, version }`. The time-out returns `{ playerIds, version }`, where `playerIds` lists who was auto-passed. Every endpoint takes the round-row lock, then the window's own row lock (`for update`), as SQL did. That way each one serialises with the SQL Reaction casts, which take only the window lock. The C# Reaction cast and card swap (slice 6b, `reaction-cast-bridges.md`) take both locks in the same order. A call that writes bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). A call that writes nothing, such as a repeat pass or vote, or a time-out with no open window, bumps nothing.

`closeReactionWindow` now takes the round id, because the flag is round-scoped. The SQL path still ignores it.

## What C# decides

`ReactionWindows` (`api/src/RollForBrew.Domain/Commands/ReactionWindows.cs`) decides over the round snapshot. The snapshot now carries `spell_reaction_passes` and `spell_reaction_skip_votes` for the room's windows, plus each window's `poll_round`, `opened_at` and `poll_round_started_at`. The endpoint reads only the actor (`current_player_id`, an existing bridge) and the locked window.

**Reaction Source eligibility is one C# predicate**, `ReactionWindows.IsReactionSource` (with `Sources` for a whole round), a port of `_is_reaction_source`. Every C# eligibility read goes through it: pass, Skip vote, time-out, close, the chaining bump after a Courage Token spend, and the room view.

These SQL helpers now have C# copies:

| SQL helper | C# copy |
|---|---|
| `_is_reaction_source` | `ReactionWindows.IsReactionSource`, `Sources` |
| `holds_usable_reaction_card` | inside `Sources` (a held instance of an `R` card) |
| `count_eligible_reaction_holders` | `ReactionWindows.EligibleCount` |
| `has_passed_reaction_poll` | `ReactionWindows.HasPassed` |
| `_reaction_window_waiting_on` | `ReactionWindows.WaitingOn` |
| `_reaction_skip_threshold` | `ReactionWindows.SkipThreshold` |
| `_auto_pass_reaction_window` | `ReactionWindows.AutoPass` (private) |
| `_compelled_outstanding` (casting time R) | `LayerReadiness.OwesCompelledReaction` |
| `_rr_reopen_or_close_reaction_poll` | `ReactionWindows.ReopenOrClosePoll` |
| `get_open_reaction_window`, `get_reaction_window_pending_players`, `get_reaction_window_skip_vote` (room view) | `ReactionWindowView.For` |

## Bridges

**Added.** One write helper stays in SQL. C# calls it as a bridge inside the API transaction, because unported SQL still calls it too:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `_forfeit_compelled_card(uuid, text, text)` | `0166` | an auto-pass (Skip vote, time-out), once per waited-on player | `_forfeit_untargetable_compelled_reactions`, `forfeit_stalled_compelled_casts` (stall, slice 7) | slice 7 ports stall |

It was already a bridge from stall exclusion (#550). This slice adds the auto-pass as a second caller.

**Kept on purpose (a deliberate carry-over, not dead SQL):** `open_reaction_window(uuid, integer)` (grant `0164`) stays a bridge from `AdvanceRound`. Its only live caller is the C# advance, which has no flag since slice 2b retired. C# has no `port_flags` reader, so porting the open there would leave no flag rollback. The bridge calls `count_eligible_reaction_holders` → `_is_reaction_source` in SQL, so its open-and-maybe-close-at-once check reads the same rows as the C# predicate. **The drop slice (#560) must not count it as dead.** Port it at #560 or at the #570 end-state sweep, together with `attach_pre_roll_forced_reroll_casts` and `attach_pre_roll_roll_pair_transform_casts`, which it calls.

**Removed:**

| Bridge | Was | Now |
|---|---|---|
| `get_open_reaction_window(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `get_reaction_window_pending_players(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `get_reaction_window_skip_vote(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `_rr_reopen_or_close_reaction_poll(round, window)` | slice 5b (#556), after a Courage Token spend | `ReactionWindows.ReopenOrClosePoll`, judged with the spend in place |

The removed bridges keep their `rfb_api` EXECUTE grants (`0160`, `0173`) until the drop PR. Revoking them in `0174` would break the API revision that is still serving until this one deploys. The SQL functions themselves stay: TS still calls `get_open_reaction_window` (stall enforcement), and `cast_reaction_spell_card` still calls `_rr_reopen_or_close_reaction_poll`.

## Flip and rollback (human steps, outside play hours)

Preconditions: the API is deployed with this slice, `NEXT_PUBLIC_API_URL` is set, and the API's `CORS_ORIGINS` includes the app origin. Every flag here is round-scoped, so a room row beats the global row. The Test Room row is seeded off, so flip it on first. The global flip alone would leave the Test Room on SQL.

```sql
-- 1. Test Room first. Play a round there with a Reaction card held and pass with it. In another
--    round, wait 30 s and Skip-vote past a silent holder. Let one window time out (5 minutes).
update public.port_flags set enabled = true
 where slice in ('passReactionWindow', 'voteSkipReactionWindow', 'timeOutReactionWindow', 'closeReactionWindow')
   and room_id in (select id from public.rooms where is_test);

-- 2. Then global.
update public.port_flags set enabled = true
 where room_id is null
   and slice in ('passReactionWindow', 'voteSkipReactionWindow', 'timeOutReactionWindow', 'closeReactionWindow');
```

Rollback is instant and needs no deploy. It is safe mid-window because both paths write the same rows: passes, votes, window status and poll round.

```sql
update public.port_flags set enabled = false
 where slice in ('passReactionWindow', 'voteSkipReactionWindow', 'timeOutReactionWindow', 'closeReactionWindow');
```

## SQL-deletion list (#560, after the flip)

* Drop `pass_reaction_window`, `vote_skip_reaction_window` and `time_out_reaction_window`, and the four flags' eight rows (global and Test Room).
* `close_reaction_window` stays while SQL calls it: `open_reaction_window`, `_rr_reopen_or_close_reaction_poll` and `resolve_card_swap` (6b). Revoke its `authenticated` grant once no TS `.rpc` calls it.
* `get_reaction_window_pending_players` and `get_reaction_window_skip_vote` have no caller left now that the view has moved. Drop them, and revoke `rfb_api`'s grants.
* `get_open_reaction_window` stays while `stallEnforcement.ts` reads it (slice 7). Revoke `rfb_api`'s grant.
* `_auto_pass_reaction_window` and `_reaction_skip_threshold` are dead once the vote and the time-out go.
* `_reaction_window_waiting_on` and `has_passed_reaction_poll` are dead once the functions above go.
* `_is_reaction_source` and `count_eligible_reaction_holders` stay while these call them: `open_reaction_window` (the kept bridge), `cast_reaction_spell_card` and `resolve_card_swap` (6b), and TS `countEligibleReactionHolders` (stall).
* Revoke `rfb_api` on `_rr_reopen_or_close_reaction_poll` (`0173`). The function stays for `cast_reaction_spell_card`.
* `open_reaction_window` stays. See "Kept on purpose" above.

Check `sql-call-graph.md` again before dropping each one.

## Known differences from the SQL path

* SQL ordered auto-passed and waited-on players with the database collation. C# orders them by ordinal player id, and orders pending players' display names case-insensitively, then by id. The rest of the port does the same.
* A pass on a round that does not exist is `round_not_found` (404). SQL answered `RFB04`, because it found no window.
* A repeat pass or vote is a no-op that bumps no version. On the SQL path the server action's follow-up `broadcastRoomChanged` sent an unversioned `room-changed`, and it still does.
* Stall recovery's close checks, under the lock, that the window is still open in this round and that nobody has a Reaction Source. SQL closed unconditionally and left that check to the caller. When two stall enforcers raced, SQL also re-stamped `closed_at`.
* The time-out does not check that the stall timeout has passed, exactly as SQL did not: `enforceStallTimeout` decides that. Any signed-in caller can reach it, as any could reach the SQL function.
* The Skip-vote action now treats the API's `skip_vote_too_early` and `skip_vote_not_allowed` codes like `RFB51` and `RFB52`.
