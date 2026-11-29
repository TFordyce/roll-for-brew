# Spell dice, Revolt pick and Courage Token: flags and bridges (slice 5b, #556)

Four commands run through the C# API: roll a Pending Spell Die in-app, enter one by hand, make the Tea Party Revolt pick, and spend a Courage Token. Since #557 the wrappers call the API only and read no flag. The SQL functions below stay until the #557 drop PR, and the flag rows a release longer as a race guard, but nothing in the app reads or calls them.

| Flag (`port_flags.slice`) | Wrapper | Endpoint | SQL it replaces |
|---|---|---|---|
| `resolvePendingSpellDieInApp` | `spellCasts.ts` | `POST /rounds/{id}/casts/{castId}/die/roll` | `resolve_pending_spell_die_in_app(uuid)` |
| `resolvePendingSpellDieManual` | `spellCasts.ts` | `PUT /rounds/{id}/casts/{castId}/die` | `resolve_pending_spell_die_manual(uuid, integer)` |
| `setTeaPartyRevoltTarget` | `spellCasts.ts` | `PUT /rounds/{id}/revolt-pick` | `set_tea_party_revolt_target(uuid, text)` |
| `spendCourageToken` | `reactionWindow.ts` | `POST /rounds/{id}/courage-tokens/spend` | `spend_courage_token(uuid)` |

Migration `0173` seeded all four rows off, globally and for the Test Room. The in-app roll returns `{ value, version }`. The spend returns `{ castId, version }`, where `castId` is the spend's own cast row, which is itself a Pending Spell Die. The other two return `{ version }`. Every endpoint runs under the round-row lock, bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). The spend also row-locks the round's newest open Reaction Window, as SQL did. That way it serialises with the SQL Reaction casts and passes, which take only that lock.

Both die wrappers now take the round id, because the flag is round-scoped and the endpoint locks the round. The SQL path still ignores it. A cast id from another round is `cast_not_found`.

## What C# decides, and the bridge

`SpellDice` (`api/src/RollForBrew.Domain/Commands/SpellDice.cs`) decides over the round snapshot. The endpoint reads only the actor (`current_player_id`, an existing bridge) and, for a spend, the open window. These SQL helpers are now C# copies:

| SQL helper | C# copy | Why it is safe to copy |
|---|---|---|
| `_revolt_outstanding_casts`, `_revolt_pick_outstanding` | `SpellDice.PickRevoltTarget`, over the stored `spell_casts` rows as SQL read them | a pure read; `LayerReadiness` already holds Layer 0 on the same rows |
| `_revolt_picker` | `SpellDice.RevoltPicker`, with the expected count from `LayerReadiness` | a pure read |
| `_unspent_courage_tokens` | `ActiveEffects.AsOf`, kind `courage_token` | the projection (`_rr_active_effects_as_of`) is already C# |

One write helper stayed in SQL, and C# called it as a bridge. **Since #558 it is C#** (`ReactionWindows.ReopenOrClosePoll`, judged with the spend in place), so the spend calls no bridge. The SQL function stays for `cast_reaction_spell_card` (slice 6b), and the slice-6 drop PR revokes its `rfb_api` grant. See `reaction-window-bridges.md`. As it was:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `_rr_reopen_or_close_reaction_poll(uuid, uuid)` | `0173` | the spend, after its cast row | `cast_reaction_spell_card` (slice 6) | slice 6 ports reactions |

It is security definer, so its own callees (`count_eligible_reaction_holders`, `close_reaction_window`) need no grant. Revoke the grant along with the bridge.

## Flip history

Flipped on 29 Nov 2026: the Test Room rows at about 17:25 UTC, then global at about 22:07 UTC (recorded on #557). Tom waived the 5-play-day soak for this slice and the rest of spec #533. There is no rollback now: the wrappers no longer read the flags, so turning a row off changes nothing. Recovering the SQL path means reverting the #557 code-half PR and deploying.

## SQL-deletion list (#557)

* The four entry points in the table above, and their eight flag rows (global and Test Room).
* `_unspent_courage_tokens` stays: `_is_reaction_source` (slice 6) and `get_my_courage_tokens` (a read) still call it.
* `_revolt_outstanding_casts`, `_revolt_pick_outstanding` and `_revolt_picker` stay while `resolve_stalled_revolt_picks` (stall, slice 7) and `get_tea_party_revolt_picker` (a read) call them.
* `resolve_stalled_pending_spell_dice` is stall recovery (slice 7), not this slice.
* The bridge stays. See its "Goes when" column.

Check `sql-call-graph.md` again before dropping each one.

## Known differences from the SQL path

* SQL raised most refusals as plain exceptions. They now have API codes (see `error-codes.md`), and `detail` carries SQL's sentence. The server actions show `detail` with its function prefix stripped, as they showed the RPC's message.
* The in-app die rolls on `RandomDieRoller` rather than Postgres `random()`. When the lowest Layer-0 roll is tied, the Revolt picker goes to the smallest player id in ordinal order, where SQL used the database collation. The rest of the C# port does the same.
* A die cast whose effect kind is not `dice_modifier`, null included, is `no_pending_spell_die`. SQL let a null kind through its `<>` check and then failed on the missing dice spec. A die cast with no target still passes the affected-player check, because SQL's `<>` let it through too.
* On the SQL path these commands sent no `room-changed` of their own; the server action's `broadcastRoomChanged` sent an unversioned one. On the API path every command sends its own versioned one. #557 removed the action's follow-up send along with the `.rpc` branch.
