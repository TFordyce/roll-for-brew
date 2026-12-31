# Room view read bridges (slice 1b, #538)

`GET /rooms/{roomId}/view` returns `{ version, room, viewer }` for the **effective player** (Acting As resolved in C# by `StoreSession.CurrentPlayerId(room)` from the validated JWT, since #665; nothing in the request can name another player). It is `Cache-Control: no-store`. This file is the bridge list the ticket asks for (the issue itself cannot be edited by the implementing agent). Keep it current: **revoke the `rfb_api` EXECUTE grant (migration `0160_rooms_version.sql` grants them) and delete the row as each function is ported to C#.**

## How the view is built (one READ ONLY transaction)

1. The actor: `StoreSession.CurrentPlayerId(room)` (#665). The real caller is the JWT's `user_metadata.sub`, else its `sub`; an admin's Acting As pointer replaces it in the Test Room only.
2. `RoundSnapshot` loaded for the viewer (`LoadForViewer`): the room's players and the viewer count as the room's players, so their hands and the effects carried onto them load before they declare. Also carries `rooms.version` (added by `0160`), so version and state come from one statement.
3. **Extras**: direct table / view reads that are not in the snapshot (`orders`, `round_menu`, `brew_ratings`, `player_settings`, `pending_round_replay`, `players`, the viewer's `is_admin`, and the real caller's oldest Pending Spell Draw).

`ViewerReadsBuilder` (Domain) computes the viewer's reads from those, and the pure `RoomViewProjector` turns everything into the view. All derivations and secrecy live there and are unit-tested.

## Read bridges: none left (#665)

The 15 SQL reads below were ported to C# in `ViewerReadsBuilder`, one method each. The #665 drop PR drops them with `current_player_id` and the helpers only they reached. `ViewerReadsTests` pins them on one scenario that reaches every read; until the drop, `ViewerReadsSqlParityTests` also checked them against the SQL for every viewer of every room in it.

| SQL read | Feeds | Gate in the projection |
|---|---|---|
| `get_my_spell_cards(room)` | `viewer.heldCards`, `heldReactionCard` | viewer-only |
| `get_my_pending_spell_draw()` | `viewer.pendingSpellDraw` | the real caller, never the Acting As player (an Extras read) |
| `get_my_pending_casts(round)` | `viewer.pendingCasts` | closed round |
| `get_my_pending_spell_dice(round)` | `viewer.pendingSpellDice` | active round |
| `get_my_compelled_cast(round)` | `viewer.compelledCast.mine`, `reaction.compelled` | closed layer 0 |
| `get_compelled_cast_step(round)` | `viewer.compelledCast.waitingOnOthers`, turn to roll, stall clock | closed |
| `get_tea_party_revolt_picker(round)` | `viewer.teaPartyRevoltPickerId` | closed layer 0 |
| `get_dispellable_active_effects(round)` | `viewer.dispellableEffects` | open round, or compelled Action cast |
| `get_heist_targets(round)` | `viewer.heistTargetIds` | as above, and Tea Heist in hand |
| `get_last_drip_preview(round)` | `viewer.castBlockedReason` since #715 | as above, and Last Drip in hand |
| `get_reaction_stack(round)` | `viewer.reaction.stack` | open window |
| `get_my_courage_tokens(round)` | `viewer.reaction.courageTokens` | layer-0 window |
| `get_expected_layer_roller_ids(round, layer)` | `isExpectedToRoll`, `isPlayersTurnToRoll` | closed round |
| `get_layer_zero_window_closed_at(round)` | stall clock | closed layer 0 |
| `get_room_active_effects(room)` | `room.roster[].effectBadges` | polarity not null; a caller who is not a player in the room (and not an admin in the Test Room) gets 403 `not_room_member` |

Where SQL left a list's order to the query plan, the C# order is the rules' order: held before pending swap, effects by `created_at`, casts by `seq`.

Ported to C# (#558): `viewer.reaction` itself, `viewer.reaction.pendingPlayers` and `viewer.reaction.skipVote` (and the stall clock it feeds) now come from the snapshot through `ReactionWindowView.For`. They no longer come from `get_open_reaction_window`, `get_reaction_window_pending_players` and `get_reaction_window_skip_vote`. The slice-6 drop PR revokes those functions' `rfb_api` grants (see `reaction-window-bridges.md`).

Not bridged, and not in the view: Round Recap bodies. The view carries only the **history entries** (round id, resolved at, cups, Tea Maker). `RoundRecapHistory` and `RoundReveal` fetch a body when they need one, from `GET /rounds/{id}/recap` behind the `getRoundRecap` flag or from the old rpc with it off. See `recap-backfill-bridges.md`.

## Mapping of today's page reads (src/app/page.tsx, admin/test-room/page.tsx)

| Page read | View field |
|---|---|
| `getCurrentPlayer`, Acting As (`getEffectiveTestRoomPlayerId`) | `viewer.playerId` |
| `getRoomRoster` (+ modifier) | `room.roster` |
| `getActiveRound`, `getRoundParticipants` | `room.activeRound` (+ `participants`) |
| `getRoundLayerParticipants`, `isTied` | `activeRound.tiedParticipants`, `viewer.isTied` |
| `getOwnRoll` (layers 0 / current) | `viewer.ownRoll`, `viewer.layerZeroOwnRoll` |
| `isExpectedLayerRoller`, `getRollInputMode` | `viewer.isPlayersTurnToRoll`, `needsRollInput`, `rollInputMode` |
| `roundHasAnyRolls` | `viewer.canDeclareLate` |
| `hasDeclared`, `isStarter`, `canClose` | `viewer.hasDeclared`, `isStarter`, `canClose`, `needMoreToClose`, `canDeclare`, `canWithdraw` |
| `getMyOrderableRound`, `getMyOrderForRound`, `getMyMostRecentOrder` | `viewer.orderRoundId`, `myOrderForRound`, `myMostRecentOrder`, `orderCue` |
| `getRoundMenu` (+ menu participants) | `viewer.menu`, `menuParticipants` |
| `getMyRateableRound` | `viewer.rateableRound` (own score only) |
| `getRoomPendingRoundReplay` | `viewer.pendingRoundReplay` |
| `getRoomRounds` | `room.history` (empty for the Test Room, like `stats_room_rounds`) |
| `getSpellCardCatalog` (draw choice) | `viewer.pendingSpellDraw.catalogNames` |
| every other bridge above | see the table above |
| which panels render | `viewer.panels` |
| `enforceStallTimeout` clocks | `room.nextStallDeadline` (pure `StallDeadline.Next`) |

## Not in the view (chrome stays a server-component prop)

Profile / sign-out name, admin flags and admin mode, roll input mode picker settings, the Test Room switcher options.

## Known gaps handed off

* **StallCheck** (closed by #561/#562): the GET enforces stalls itself, so an already-overdue clock is applied on load. `nextStallDeadline` is the earliest clock strictly in the future, for the client's deadline timer. The interim `enforceStall` server action is gone.
* **The replay auto-decline** (closed by #561/#562): the GET clears this room's stalled decision as one of its stall actions. `auto_decline_stalled_round_replays` is dropped (`0181`).
* **Rolls of a scrapped Replay generation** are filtered by `rounds.replay_generation`.
* Reads with no room (`get_my_pending_spell_draw`, `player_settings`) resolve the real caller, exactly as today's test-room page does.
