# Spell dice, Revolt pick and Courage Token: flags and bridges (slice 5b, #556)

Four commands run through the C# API, each behind its own flag: roll a Pending Spell Die in-app, enter one by hand, make the Tea Party Revolt pick, and spend a Courage Token. Merging changes nothing for players: with no row, or with the row off, every wrapper keeps its SQL `.rpc`.

| Flag (`port_flags.slice`) | Wrapper | Endpoint | SQL it replaces |
|---|---|---|---|
| `resolvePendingSpellDieInApp` | `spellCasts.ts` | `POST /rounds/{id}/casts/{castId}/die/roll` | `resolve_pending_spell_die_in_app(uuid)` |
| `resolvePendingSpellDieManual` | `spellCasts.ts` | `PUT /rounds/{id}/casts/{castId}/die` | `resolve_pending_spell_die_manual(uuid, integer)` |
| `setTeaPartyRevoltTarget` | `spellCasts.ts` | `PUT /rounds/{id}/revolt-pick` | `set_tea_party_revolt_target(uuid, text)` |
| `spendCourageToken` | `reactionWindow.ts` | `POST /rounds/{id}/courage-tokens/spend` | `spend_courage_token(uuid)` |

Migration `0173` seeds all four rows off, globally and for the Test Room. The in-app roll returns `{ value, version }`. The spend returns `{ castId, version }`, where `castId` is the spend's own cast row, which is itself a Pending Spell Die. The other two return `{ version }`. Every endpoint runs under the round-row lock, bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). The spend also row-locks the round's newest open Reaction Window, as SQL did. That way it serialises with the SQL Reaction casts and passes, which take only that lock.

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

## Flip and rollback (human steps, outside play hours)

Preconditions: the API is deployed with this slice, `NEXT_PUBLIC_API_URL` is set, and the API's `CORS_ORIGINS` includes the app origin. Every flag here is round-scoped, so a room row beats the global row. The Test Room row is seeded off, so flip it on first. The global flip alone would leave the Test Room on SQL.

```sql
-- 1. Test Room first. Play a round there: roll one Pending Spell Die in-app and enter one by
--    hand; have the lowest roller make a Tea Party Revolt pick; spend a Liquid Courage token in
--    the Layer-0 window, then roll its die.
update public.port_flags set enabled = true
 where slice in ('resolvePendingSpellDieInApp', 'resolvePendingSpellDieManual', 'setTeaPartyRevoltTarget', 'spendCourageToken')
   and room_id in (select id from public.rooms where is_test);

-- 2. Then global.
update public.port_flags set enabled = true
 where room_id is null
   and slice in ('resolvePendingSpellDieInApp', 'resolvePendingSpellDieManual', 'setTeaPartyRevoltTarget', 'spendCourageToken');
```

Rollback is instant and needs no deploy. It is safe mid-round because both paths write the same rows: a token spent by one path can have its die rolled by the other.

```sql
update public.port_flags set enabled = false
 where slice in ('resolvePendingSpellDieInApp', 'resolvePendingSpellDieManual', 'setTeaPartyRevoltTarget', 'spendCourageToken');
```

## SQL-deletion list (#557, after the flip)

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
* On the SQL path these commands sent no `room-changed` of their own; the server action's `broadcastRoomChanged` sent an unversioned one. On the API path every command sends its own versioned one, and the action's follow-up send still goes. Remove that follow-up send with the `.rpc` branch at #557.
