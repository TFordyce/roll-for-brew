# The last PostgREST callers move to the API (#663)

Part of [#570](https://github.com/TFordyce/roll-for-brew/issues/570). Before the Data API can close, the browser and the server components must use only `supabase.auth` and realtime. #663 moved every `.rpc` / `.from` caller to the C# API, except the Filler wrappers (orders, brewRatings, spellCardRatings, modifierAdjustments, actingAs, portFlags), which [#662](https://github.com/TFordyce/roll-for-brew/issues/662) retires.

No schema or grant changed. `rfb_api` already has `select` on every `public` table and view (migration 0157), and the `stats_*` views are `security_invoker`, which `rfb_api` satisfies because it bypasses RLS.

## Endpoints

| TS wrapper | Was | Now |
| --- | --- | --- |
| `getPlayer`, `getIsAdmin`, pages `/`, `/[playerId]`, `/[playerId]/collection`, `/admin/test-room` | `.from("players")` | `GET /players/{playerId}` (404 `player_not_found`) |
| `getRealPlayers`, `getTestPlayers`, `getPlayerAvatars` | `.from("players")` | `GET /players?isTest=&ids=` |
| `getUsualDrinks` | `.from("usual_drinks")` | `GET /players/{playerId}/usual-drinks` |
| `setUsualDrink` | `.from("usual_drinks").upsert` | `PUT /me/usual-drinks/{drinkType}` |
| `getRollInputMode` | `.from("player_settings")` | `GET /me/settings` |
| `setRollInputMode` | `.from("player_settings").upsert` | `PUT /me/settings` |
| `getRoomRoster` | `.from("room_players")` | `GET /rooms/{roomId}/roster` |
| `getTestRoomId` | `.from("rooms")` | `GET /rooms/test` |
| `getActiveRound` | `.from("rounds")` | `GET /rooms/{roomId}/active-round` |
| `getRoundRoomId` | `.from("rounds")` | `GET /rounds/{roundId}` (404 `round_not_found`) |
| `roundHasAnyRolls` | `round_has_any_rolls` | `GET /rounds/{roundId}/has-rolls` |
| `getLayerRollers` (replaces `getExpectedLayerRollerIds` + `getCurrentLayerRollerIds`; removed in #585) | `get_expected_layer_roller_ids`, `get_current_layer_roller_ids` | `GET /rounds/{roundId}/layers/{layer}/rollers` (superseded by `room.activeRound.expectedRollerIds` on `GET /rooms/{id}/view` in #585) |
| `listRecentRounds` | `.from("rounds")` | `GET /rounds/recent?limit=` |
| `getTodaysModifiers` | `get_todays_modifiers` | `GET /rooms/today/modifiers?ids=` |
| `getSpellCardCatalog` | `.from("spell_cards")` | `GET /spell-cards` |
| `getInDeckSpellCards` | `get_in_deck_spell_cards` | `GET /rooms/{roomId}/in-deck-spell-cards` |
| `getPlayerSpellCollection` | `get_player_spell_collection` | `GET /players/{playerId}/spell-collection` |
| `get*Leaderboard` | `.from("stats_*")` | `GET /stats/cups-made`, `/stats/rounds-lost`, `/stats/loss-percentage`, `/stats/modifier-peak` (`?window=all_time\|last_30_days`) |
| `getRoomHistory`, `getRoomRounds`, `getRoomAdjustments` | `.from("stats_room_*")` | `GET /stats/rooms`, `/stats/rooms/{roomId}/rounds`, `/stats/rooms/{roomId}/adjustments` |
| `getBrewRatingAverage` | `.from("stats_brew_rating_*")` | `GET /stats/brew-rating/{playerId}?window=` |

## Authorization kept

* `players`, `usual_drinks`, `rooms`, `room_players`, `rounds`, `spell_cards` and the `stats_*` views were readable by every signed-in player, so their reads are open to any valid token.
* `player_settings` was readable and writable only by `current_player_id()`; `usual_drinks` was writable only by it. With no round or room, `current_player_id()` is always the real caller and ignores the Acting As pointer, so the writes are `/me/...` and use the real caller. The TS wrappers no longer take a `playerId` for them.
* `round_has_any_rolls`: the caller must be in the round's room (403 `not_present_in_round_room`).
* `get_in_deck_spell_cards`: the real caller must be an admin (403 `admin_required_in_deck_cards`) and the room must be the Test Room (409 `in_deck_cards_test_room_only`). Admin is checked first, as in SQL.
* `get_player_spell_collection`: `myRating` is the viewer's own rating and `isCastEligible` is true only on the viewer's own collection.
* The value checks the table constraints made (drink type, milk, sugar, roll input mode) are now 400s before the write.

## SQL the app no longer calls

The app no longer calls these. [#664](https://github.com/TFordyce/roll-for-brew/issues/664) decides with its reachability check what to drop:

* `round_has_any_rolls`, `get_todays_modifiers`, `get_current_layer_roller_ids`, `get_player_spell_collection` and `get_in_deck_spell_cards`. The C# endpoints re-implement these.
* `get_expected_layer_roller_ids`. The room view's read bridge still calls it.
* `player_has_eligible_spell_cast`. `rate_spell_card` still calls it until #662 drops that function.
