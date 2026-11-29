# Spell casting: flags and bridges (slice 5a, #555)

Three commands run through the C# API, each behind its own flag: cast the held Action card, name a cast's deferred target, and dispel an active effect (Detox). Merging changes nothing for players: with no row, or with the row off, every wrapper in `src/lib/supabase/spellCasts.ts` keeps its SQL `.rpc`.

| Flag (`port_flags.slice`) | Endpoint | SQL it replaces |
|---|---|---|
| `castSpellCard` | `POST /rounds/{id}/casts` | `cast_spell_card(uuid, text, text[], integer, text)` |
| `setSpellCastTarget` | `PUT /rounds/{id}/casts/{castId}/target` | `set_spell_cast_target(uuid, text)` |
| `endActiveEffect` | `POST /rounds/{id}/active-effects/{effectId}/end` | `end_active_effect(uuid, uuid)` |

Migration `0172` seeds all three rows off, globally and for the Test Room. The cast returns `{ castId, version }`, where `castId` is the cast's first row as SQL returned it (null for a card that writes none). The other two return `{ version }`. Every endpoint runs under the round-row lock, bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). If that send is dropped, the command rolls back (`Announce.Required`).

`setSpellCastTarget` now takes the round id, because the flag is round-scoped and the endpoint locks the round. The SQL path still ignores it. A cast id from another round is `cast_not_found`.

## What C# decides, and the bridges

`SpellCasting` (`api/src/RollForBrew.Domain/Commands/SpellCasting.cs`) decides over the round snapshot. The endpoint reads three things first: the caller's held card, the cards with an instance in the deck (for Genie in the Teapot), and the effect a dispel names. C# owns every branch of the three functions: the entry checks, the target rules, the Compelled Cast step, the by-name cards (the chosen-pair transforms, Bes-Tea / Tea Leaf / Spillage with their ward blocks, Chai-nge of Heart, Bitter Leech, Tea Heist), Wild Brew Surge's d6, Genie, and the generic effect-row loop.

These helpers are now C# copies:

| SQL helper | C# copy | Why it is safe to copy |
|---|---|---|
| `_owes_compelled_action_cast` | `LayerReadiness.OwesCompelledAction` | the same read the roll hold already uses (slice 3) |
| `_rr_active_ward_gate` | `WardGate.Find(…, domain: "modifier")` | the roll-domain copy, with the domain now a parameter |
| `_rr_ward_block_marker` | `SpellCasting.WardBlockMarker` | pure; pinned by a byte test |
| `_rr_emit_modifier_swap_pair` | `SpellCasting` (Wild Brew Surge branches 3 and 5) | `cast_spell_card` was its only caller |
| `get_held_card_effect` | the snapshot's `spell_card_effects` | pure read |

Three write helpers stay in SQL, called as bridges inside the API transaction, because unported SQL still calls them:

| Function | Grant | Called from | Still called by (SQL) | Goes when |
|---|---|---|---|---|
| `record_active_effect_if_persistent(uuid, text, text, uuid, text, jsonb, uuid)` | `0172` | the cast (generic rows, Bitter Leech), naming a target | `_fan_out_table_placeholder_casts`, `rebuild_active_effects_projection` | its last SQL caller is ported |
| `_rr_finish_compelled_cast(uuid, text, uuid, uuid)` | `0172` | every cast and dispel | `cast_reaction_spell_card` (slice 6) | slice 6 ports reactions |
| `attach_pre_roll_forced_reroll_casts(uuid, uuid)` | `0172` | naming a target while the layer-0 window is open | `open_reaction_window` (a bridge of AdvanceRound) | `open_reaction_window` is ported |

All three are security definer, so their own callees (`_rr_ward_wards_ward`, `_compelled_outstanding`, `_fan_out_table_placeholder_casts`) need no grant. Revoke each grant along with its bridge.

## Flip and rollback (human steps, outside play hours)

Preconditions: the API is deployed with this slice, `NEXT_PUBLIC_API_URL` is set, and the API's `CORS_ORIGINS` includes the app origin. Every flag here is round-scoped, so a room row beats the global row. The Test Room row is seeded off, so flip it on first. The global flip alone would leave the Test Room on SQL.

```sql
-- 1. Test Room first. Play a round there: cast an OPPONENT card at a target and one with no target,
--    then name that target after declarations close; a Detox on a live effect; a Wild Brew Surge.
update public.port_flags set enabled = true
 where slice in ('castSpellCard', 'setSpellCastTarget', 'endActiveEffect')
   and room_id in (select id from public.rooms where is_test);

-- 2. Then global.
update public.port_flags set enabled = true
 where room_id is null and slice in ('castSpellCard', 'setSpellCastTarget', 'endActiveEffect');
```

Rollback (instant, no deploy). It is safe mid-round because both paths write the same rows: a cast made by one path can have its target named by the other.

```sql
update public.port_flags set enabled = false
 where slice in ('castSpellCard', 'setSpellCastTarget', 'endActiveEffect');
```

## SQL-deletion list (#557, after the flip)

* The three entry points in the table above, and their three flag rows (global and Test Room).
* With them, `_rr_emit_modifier_swap_pair` (no other caller) and `_rr_ward_block_marker` (no other caller). `_owes_compelled_action_cast` has no other caller either. Check `sql-call-graph.md` again before dropping each one.
* `get_held_card_effect` stays while `get_dispellable_active_effects` (the Detox picker, a read) calls it. `_rr_active_ward_gate` stays for the SQL reaction appliers (`apply_forced_reroll`, `apply_roll_swap` and the rest).
* The three bridges stay. See their "Goes when" column.

## Known differences from the SQL path

* SQL raised most refusals as plain exceptions. They now have API codes (see `error-codes.md`), and `detail` carries SQL's sentence. The server actions show `detail` with its function prefix stripped, as they showed the RPC's message.
* On the SQL path a cast sent no `room-changed` of its own; the server action's `broadcastRoomChanged` sent an unversioned one. On the API path every command sends one, versioned, and the action's follow-up send still goes. Remove it with the `.rpc` branch at #557.
* Wild Brew Surge's d6, its random other player (branch 3) and a chosen-player die roll on `RandomDieRoller` rather than Postgres `random()`. Branch 5's tie-break orders player ids ordinally where SQL used the database collation, as the rest of the C# port does.
* A Chosen Players effect row with no chosen players emits nothing; SQL failed with `FOREACH expression must not be null`. No catalog card reaches it, because the target check already demands a pick.
