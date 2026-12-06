# Reaction Window lifecycle: flags and bridges (slice 6a, #558)

> **#672:** every write bridge still listed below was ported to C# at #672, and the #672 drop PR (migration `0188`) drops it, with every helper only it reached. The tables are kept as history; see the #672 section of `slice-2b-parity-audit.md`.

Four Reaction Window commands run through the C# API: pass, Skip vote, the stall backstop's time-out, and stall recovery's close. Since #560 the wrappers call the API only and read no flag. The #560 drop (migration 0179) deleted the SQL functions below. The flag rows stayed for one release as a race guard; `0180` (the #557 drop) deletes them. The room view's window reads moved to C# unflagged, like every other read in `GET /rooms/{id}/view`.

| Flag (`port_flags.slice`) | Wrapper (`reactionWindow.ts`) | Endpoint | SQL it replaces |
|---|---|---|---|
| `passReactionWindow` | `passReactionWindow` | `POST /rounds/{id}/reaction-window/pass` | `pass_reaction_window(uuid)` |
| `voteSkipReactionWindow` | `voteSkipReactionWindow` | `POST /rounds/{id}/reaction-window/skip-vote` | `vote_skip_reaction_window(uuid)` |
| `timeOutReactionWindow` | `timeOutReactionWindow` | `POST /rounds/{id}/reaction-window/time-out` | `time_out_reaction_window(uuid)` |
| `closeReactionWindow` | `closeReactionWindow` | `POST /rounds/{id}/reaction-windows/{windowId}/close` | `close_reaction_window(uuid)` (stall recovery) |

Migration `0174` seeded all four rows off, globally and for the Test Room. Pass, Skip vote and close return `{ closed, version }`. The time-out returns `{ playerIds, version }`, where `playerIds` lists who was auto-passed. Every endpoint takes the round-row lock, then the window's own row lock (`for update`), as SQL did. That way each one serialises with the SQL Reaction casts, which take only the window lock. The C# Reaction cast and card swap (slice 6b, `reaction-cast-bridges.md`) take both locks in the same order. A call that writes bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). A call that writes nothing, such as a repeat pass or vote, or a time-out with no open window, bumps nothing.

`closeReactionWindow` takes the round id, because the endpoint is addressed by round.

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
| `_forfeit_compelled_card(uuid, text, text)` | `0166` | an auto-pass (Skip vote, time-out), once per waited-on player | `_forfeit_untargetable_compelled_reactions` (`forfeit_stalled_compelled_casts`, the stall caller, was dropped at #562) | slice 7 ports stall. **Ported at #672** (`_forfeit_compelled_card` → `Compelled.Forfeit`); dropped in `0188` |

It was already a bridge from stall exclusion (#550). This slice adds the auto-pass as a second caller.

**Ported at #664:** `open_reaction_window` is now C#. `AdvanceRound` writes `OpenReactionWindow` (the insert, plus at Layer 0 the attach of targeted, unattached, unnegated `forced_reroll` and `roll_pair_transform` casts), reloads, and closes the window at once when `ReactionWindows.EligibleCount` is 0, then reloads again and finalizes. That is one more decide pass, so `RoomStore` allows four (a stall action that advances runs one before them). The history below is how it stood before.

**Kept on purpose until #664 (a deliberate carry-over, not dead SQL):** `open_reaction_window(uuid, integer)` (grant `0164`) stayed a bridge from `AdvanceRound`. Its only live caller is the C# advance, which has no flag since slice 2b retired. C# has no `port_flags` reader, so porting the open there would leave no flag rollback. The bridge calls `count_eligible_reaction_holders` → `_is_reaction_source` in SQL, so its open-and-maybe-close-at-once check reads the same rows as the C# predicate. **The drop slice (#560) must not count it as dead.** Port it at #560 or at the #570 end-state sweep, together with `attach_pre_roll_forced_reroll_casts` and `attach_pre_roll_roll_pair_transform_casts`, which it calls.

**Removed:**

| Bridge | Was | Now |
|---|---|---|
| `get_open_reaction_window(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `get_reaction_window_pending_players(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `get_reaction_window_skip_vote(round)` | slice 1b room-view read | `ReactionWindowView.For` |
| `_rr_reopen_or_close_reaction_poll(round, window)` | slice 5b (#556), after a Courage Token spend | `ReactionWindows.ReopenOrClosePoll`, judged with the spend in place |

The removed bridges keep their `rfb_api` EXECUTE grants (`0160`, `0173`) until the drop PR. Revoking them in `0174` would break the API revision that is still serving until this one deploys. The SQL functions themselves stay: TS still calls `get_open_reaction_window` (stall enforcement), and `cast_reaction_spell_card` still calls `_rr_reopen_or_close_reaction_poll`.

## Flip history

Flipped on 29 Nov 2026: Test Room rows at about 21:30 UTC, global at about 22:07 UTC (recorded on #560). Tom waived the 5-play-day soak for this slice and the rest of spec #533. There is no rollback now: the wrappers no longer read the flags, so turning a row off changes nothing. Recovering the SQL path means reverting the #560 code-half PR and deploying.

## SQL deleted at #560 (migration 0179)

* **Dropped:** `pass_reaction_window`, `vote_skip_reaction_window`, `time_out_reaction_window`, `_auto_pass_reaction_window` and `get_reaction_window_pending_players`, but not the four flags' eight rows (see `port-flags.md`: kept as a race guard, deleted in the next release).
* **Kept**, because reachability over the live bodies still reaches them:
  * `open_reaction_window`: the deliberate bridge (see "Kept on purpose"), port deferred to #570.
  * `close_reaction_window`: called by `open_reaction_window` and `_rr_reopen_or_close_reaction_poll`.
  * `get_open_reaction_window`, `get_reaction_window_skip_vote` and `count_eligible_reaction_holders`: TS stall enforcement (`stallEnforcement.ts`) still read them. #562 (migration `0181`) dropped the first two with `enforceStall`, and with them `_reaction_window_waiting_on`, `_reaction_skip_threshold` and `has_passed_reaction_poll`. `count_eligible_reaction_holders`, `_is_reaction_source` and `holds_usable_reaction_card` stay, because `open_reaction_window` calls the first.
  * `_forfeit_compelled_card` and `_forfeit_untargetable_compelled_reactions`: C# bridges (stall, AdvanceRound).
* **Grants left for the #570 sweep:** `authenticated` EXECUTE on `close_reaction_window` (no TS `.rpc` calls it now). The `rfb_api` EXECUTE grants on `get_open_reaction_window` and `get_reaction_window_skip_vote` (C# stopped calling them at #558) went with their functions at #562 (`0181`), and `0180` revokes the grant on `_rr_reopen_or_close_reaction_poll` and drops it (#557).

## Known differences from the SQL path

* SQL ordered auto-passed and waited-on players with the database collation. C# orders them by ordinal player id, and orders pending players' display names case-insensitively, then by id. The rest of the port does the same.
* A pass on a round that does not exist is `round_not_found` (404). SQL answered `RFB04`, because it found no window.
* A repeat pass or vote is a no-op that bumps no version. On the SQL path the server action's follow-up `broadcastRoomChanged` sent an unversioned `room-changed`, and it still does.
* Stall recovery's close checks, under the lock, that the window is still open in this round and that nobody has a Reaction Source. SQL closed unconditionally and left that check to the caller. When two stall enforcers raced, SQL also re-stamped `closed_at`.
* The time-out does not check that the stall timeout has passed, exactly as SQL did not: the stall clock decides that (the TS `enforceStallTimeout` until #562, then C# `StallCheck`, which writes the time-out itself rather than calling this endpoint). Any signed-in caller can reach it, as any could reach the SQL function.
* The Skip-vote action now treats the API's `skip_vote_too_early` and `skip_vote_not_allowed` codes like `RFB51` and `RFB52`.
