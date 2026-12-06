# Spell casting: flags and bridges (slice 5a, #555)

> **#672:** every write bridge still listed below was ported to C# at #672, and the #672 drop PR (migration `0188`) drops it, with every helper only it reached. The tables are kept as history; see the #672 section of `slice-2b-parity-audit.md`.

Three commands run through the C# API: cast the held Action card, name a cast's deferred target, and dispel an active effect (Detox). Since #557 the wrappers in `src/lib/supabase/spellCasts.ts` call the API only and read no flag. Migration `0180` deleted the SQL functions below. The flag rows stay as a race guard until a later migration deletes them (the release after the drop), but nothing in the app reads them.

| Flag (`port_flags.slice`) | Endpoint | SQL it replaces |
|---|---|---|
| `castSpellCard` | `POST /rounds/{id}/casts` | `cast_spell_card(uuid, text, text[], integer, text)` |
| `setSpellCastTarget` | `PUT /rounds/{id}/casts/{castId}/target` | `set_spell_cast_target(uuid, text)` |
| `endActiveEffect` | `POST /rounds/{id}/active-effects/{effectId}/end` | `end_active_effect(uuid, uuid)` |

Migration `0172` seeded all three rows off, globally and for the Test Room. The cast returns `{ castId, version }`, where `castId` is the cast's first row as SQL returned it (null for a card that writes none). The other two return `{ version }`. Every endpoint runs under the round-row lock, bumps `rooms.version` and sends `room-changed` in the same transaction (ADR 0011, ADR 0012). If that send is dropped, the command rolls back (`Announce.Required`).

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
| `record_active_effect_if_persistent(uuid, text, text, uuid, text, jsonb, uuid)` | `0172`, `0180` (service_role) | the cast (generic rows, Bitter Leech), naming a target | `_fan_out_table_placeholder_casts`, `rebuild_active_effects_projection` | its last SQL caller is ported. **Ported at #672** (`record_active_effect_if_persistent` → `ActiveEffectPersistence.Record`); dropped in `0188` |
| `_rr_finish_compelled_cast(uuid, text, uuid, uuid)` | `0172`, `0180` (service_role) | every cast and dispel | none (`0179` dropped `cast_reaction_spell_card`) | **ported at #664**: `LayerReadiness.FinishCompelledCast`, which still calls `_fan_out_table_placeholder_casts` as a bridge |
| `attach_pre_roll_forced_reroll_casts(uuid, uuid)` | `0172`, `0180` (service_role) | naming a target while the layer-0 window is open | `open_reaction_window` (a bridge of AdvanceRound) | **ported at #664**: the `AttachPreRollForcedRerolls` write |

All three are security definer, so their own callees (`_rr_ward_wards_ward`, `_compelled_outstanding`, `_fan_out_table_placeholder_casts`) need no grant. Revoke each grant along with its bridge.

## Flip history

Flipped on 29 Nov 2026: the Test Room rows at about 17:25 UTC, then global at about 22:07 UTC (recorded on #557). Tom waived the 5-play-day soak for this slice and the rest of spec #533. There is no rollback: the SQL is gone (`0180`), and the flag rows left as a race guard switch nothing. Bringing the SQL path back means re-adding the old definitions by hand.

## SQL deleted at #557 (migration `0180`)

* The three entry points in the table above, but not their six flag rows (see `port-flags.md`: kept as a race guard, deleted in the next release).
* With them, every helper only they reached: `_rr_emit_modifier_swap_pair`, `_rr_ward_block_marker`, `_owes_compelled_action_cast`, and `_rr_active_ward_gate` with its one callee `_rr_ward_blocks_row`. The SQL reaction appliers that also called `_rr_active_ward_gate` went at slice 3, so `cast_spell_card` was its last caller.
* `get_held_card_effect` stays while `get_dispellable_active_effects` (the Detox picker, a read) calls it.
* The three bridges stay. See their "Goes when" column. `0180` also grants them to `service_role`, so the integration suite can cast through them (`castCardAs`, `setCastTargetAs`).

## Known differences from the SQL path

* SQL raised most refusals as plain exceptions. They now have API codes (see `error-codes.md`), and `detail` carries SQL's sentence. The server actions show `detail` with its function prefix stripped, as they showed the RPC's message.
* On the SQL path a cast sent no `room-changed` of its own; the server action's `broadcastRoomChanged` sent an unversioned one. On the API path every command sends one, versioned. #557 removed the action's follow-up send along with the `.rpc` branch.
* Wild Brew Surge's d6, its random other player (branch 3) and a chosen-player die roll on `RandomDieRoller` rather than Postgres `random()`. Branch 5's tie-break orders player ids ordinally where SQL used the database collation, as the rest of the C# port does.
* A Chosen Players effect row with no chosen players emits nothing; SQL failed with `FOREACH expression must not be null`. No catalog card reaches it, because the target check already demands a pick.
