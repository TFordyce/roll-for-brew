# Slice 2b parity audit: TS integration tests against C# (#547, #548)

Spec #533's exit 1 asks that each existing TS integration test for a slice's RPCs has an equivalent C# test. Slice 2b ports `advance_layer`, `finalize_layer`, `resolve_round`, `get_round_recap` and `admin_backfill_round`.

**Which tests count.** A title search would be wrong both ways, because many tests reach an RPC through a helper. So the whole integration suite ran once with `fetch` logged: 416 tests in 43 files called one of the five RPCs over REST. A test that reaches one only inside another SQL function (for example a stall path) is not listed.

**Result.**

| Kind | Tests | Meaning |
|---|---|---|
| `golden` | 245 | A corpus scenario pins the same behaviour through both engines |
| `test` | 123 | A named C# test pins it, or the named tests pin the same branch |
| `elsewhere` | 48 | The test's point is another RPC from a later slice, and the slice 2b RPC is only how the round ends |
| `GAP` | 0 | No C# equivalent yet. The 13 the audit left open are closed, listed below |

The mapping is a reading of each test's title and seed, not a mechanical proof. `test` rows that name a sibling branch are the weakest and say so.

**What the audit added.** 31 corpus scenarios for branches only the TS suite reached, taking the corpus from 72 to 103. 19 came from reading the tests and 12 from C# line coverage after a full run, which showed that some title-based mappings were wrong: `roll_frozen`, carried advantage and carried modifiers, the block_copy and countered-seize branches, and the polarity arms had run in no C# test. Each scenario passed through C# `Evaluate`, both advance entry points and the Recap, and the audit found no rule difference between the engines. It found one stored-byte difference: with a fractional multiplier, SQL stores `2.0` in `resolution_trace` where C# stores `2`. JSON parsing reads both as 2, and the only catalog multiplier is Double Shot's 2, so play can't reach it today. The scenario uses a multiplier of 0 to stay exact. It also added `A_recap_read_does_not_wait_on_a_round_being_finalized` and `A_resolved_round_with_no_stored_summary_reads_the_same`.

**Regenerating a scenario.** Until #549, `tests/integration/trace-snapshot.test.ts` wrote a new golden through SQL and `EMIT_INPUT_FIXTURES=1` wrote its input. Both went with the SQL resolver (see *Retired at #549* below), so the goldens are fixed fixtures now.

## Closed gaps (13)

Each gap is now a handwritten case in `AdvanceRoundParityTests.Gaps.cs`. Each one seeds the rows the TS test seeds, runs them through SQL and C# from identical databases with `Parity`, and asserts the TS test's own outcome on the C# side. For the three ward-transfer cards, the seed is the rows `cast_spell_card` wrote for that cast, ward block included, captured once from a live stack. None of them found a difference between the engines.

| TS file | Test | C# equivalent |
|---|---|---|
| `brew-iou.test.ts` | no debt when Brew IOU's target goes on to a Loose Leaf roll-off | `Brew_IOU_whose_target_goes_to_a_Loose_Leaf_roll_off_ties_without_a_debt` and `Brew_IOU_target_who_loses_the_Loose_Leaf_roll_off_brews_with_no_debt` |
| `brew-iou.test.ts` | a debt from a real room is not paid in the Test Room | `A_brew_debt_from_a_real_room_is_not_paid_in_the_Test_Room` |
| `effect-invocation.test.ts` | a block_copy ward blocks the seize -- card burned, source resolves normally | `A_block_copy_ward_blocks_a_seize_and_the_source_resolves_on_its_target` |
| `effect-invocation.test.ts` | a Brew-merang seizing a Brew-merang terminates and resolves coherently | `A_Brew_merang_seizing_a_Brew_merang_terminates_with_the_inner_one_seized` |
| `last-drip.test.ts` | reads the most recent resolved round, ignoring older and cancelled ones | `Last_Drip_reads_the_most_recent_resolved_round_ignoring_older_and_cancelled_ones` |
| `last-drip.test.ts` | breaks a full tie (roll and snapshot) on the lowest player id | `Last_Drip_breaks_a_full_tie_on_roll_and_snapshot_on_the_lowest_player_id` |
| `last-drip.test.ts` | an immune fall-through target is still handled by Brewer Immunity: the default pick stands | `Last_Drip_falling_through_to_an_immune_player_leaves_the_default_pick` |
| `last-drip.test.ts` | Genie in the Teapot can invoke it: the previous winner brews with no gain | `Genie_invoking_Last_Drip_makes_the_previous_winner_brew_with_no_gain` |
| `tea-heist.test.ts` | lands the loot as a keep-or-swap choice when the thief picked up a card mid-round | `A_heist_lands_as_keep_or_swap_when_the_thief_picked_up_a_card_mid_round` |
| `tea-maker-override-modifier-gain.test.ts` | a reserved mode (no card slice yet) stays out of the override contest instead of failing the round | `A_prev_round_highest_override_with_no_previous_round_stays_out_of_the_contest`. The test seeds `prev_round_highest`, which Last Drip has since shipped, so what it pins now is an inert override with no earlier round |
| `ward-transfer-interaction.test.ts` | a ward on the losing side blocks both sides of a Chai-nge swap; the card is still spent | `A_ward_on_the_losing_side_blocks_both_sides_of_a_Chai_nge_swap`. That the card is spent is decided at cast time, outside slice 2b |
| `ward-transfer-interaction.test.ts` | a warded Tea Leaf target keeps their modifier and the caster gets no roll bonus | `A_warded_Tea_Leaf_target_keeps_their_modifier_and_the_caster_gets_no_bonus` |
| `ward-transfer-interaction.test.ts` | a warded Spillage target keeps their modifier; an unwarded Spillage still moves floor(m/2) | `A_warded_Spillage_target_keeps_their_modifier` and `An_unwarded_Spillage_still_moves_half_the_targets_modifier` |

The audit also dropped `6-heist-already-moved-reads-moved` after it failed in the TS corpus run, undiagnosed, and its seed was not kept. It was rebuilt from its name: a Tea Heist cast with `cast_inputs.heist_moved` and the loot already in the thief's hand. The first rebuild failed in the seed, not the resolver. It force-held the loot for the thief before `seedCast` force-held Tea Heist for the same thief as donor, which breaks `spell_deck_instances_one_held_per_player`. That is the likely cause of the original failure, though it is not proven. Seeding the loot with the victim and moving it to the thief after the cast fixes it. The scenario passes in both engines and takes the corpus to 104.

## Retired at #549 (migration 0168)

The SQL these tests called is gone, so they were deleted from the TS integration suite with it (spec #533: retired by behaviour, once an equivalent C# test exists). A test went if it called a dropped function, directly or through a helper, or called `advanceRound`, `enforceStallTimeout` or `getRoundRecap`, which reach the C# API since #622 and so can't pass in a local run without it.

- **`golden` and `test` rows below:** deleted. The named C# test or corpus scenario is the equivalent.
- **The goldens themselves stay.** `tests/snapshots/*.json` and the input fixtures are fixed C# fixtures now. The SQL runner that wrote them (`trace-snapshot.test.ts`) is deleted, so a new scenario is written for C# directly.
- **`elsewhere` rows, plus 11 tests the audit didn't list:** also deleted, because each one ended its round through the dropped SQL. What they actually check belongs to a later slice. **Each later slice's Exit 1 parity check must show C# coverage for its rows here**, as well as for the TS tests still on master.

### Later-slice tests deleted here (59)

| Slice | TS file | Test |
|---|---|---|
| 3 (#552) | `admin-proxy-roll.test.ts` | folds an absent player into an open round as a full participant |
| 3 (#552) | `brew-iou.test.ts` | scrapping the paying round (Round replay) makes the debt owed again |
| 3 (#552) | `brew-iou.test.ts` | scrapping the Brew IOU round erases the debt |
| 3 (#552) | `brewer-immunity.test.ts` | lasts the rest of the day and survives a Round replay of a later round |
| 3 (#552) | `carried-effects.test.ts` | a Round replay of a round in the new room re-applies the carried effect and counts the round once |
| 3 (#552) | `earl-of-earl-grey.test.ts` | a Round replay of the round that moved the title hands it back |
| 3 (#552) | `liquid-courage.test.ts` | a Time for Brew replay restores a token spent in the scrapped attempt |
| 3 (#552) | `loaf-of-lipton.test.ts` | replay: the clean slate wipes the exemption, and the caster rolls normally |
| 3 (#552) | `manual-roll-and-settings.test.ts` | allows a mix of in-app and manual rolls to complete the same layer |
| 3 (#552) | `marked-for-brew.test.ts` | a Time for Brew replay keeps the redirected draw and does not restore the spent mark |
| 3 (#552) | `round-replay.test.ts` | decline keeps the resolved round standing and clears the pending decision |
| 3 (#552) | `round-replay.test.ts` | auto_decline_stalled_round_replays clears a decision left past the 5-minute window |
| 3 (#552) | `tea-cosy.test.ts` | replay: the cast is gone -- the caster rolls normally and has no immunity |
| 3 (#552) | `tea-heist.test.ts` | a Time for Brew replay returns the stolen card to the victim; Tea Heist stays spent |
| 3 (#552) | `tea-heist.test.ts` | a replay sends the card back to the deck when the victim's hand has refilled both slots |
| 3 (#552) | `tea-heist.test.ts` | a replay leaves the card alone once the thief no longer holds it |
| 5 (#555/#557) | `brewer-immunity.test.ts` | Greater Detox can't dispel it: never offered, refused directly, and a dispel naming it is ignored |
| 5 (#555/#557) | `chosen-pair-roll-transform.test.ts` | Brew-tal Swap (Reaction) emits a swap roll_pair_transform cast over caster + target |
| 5 (#555/#557) | `chosen-pair-roll-transform.test.ts` | Steaming Mug Bond (Action, min) links caster + target and needs an explicit target |
| 5 (#555/#557) | `yorkshire-terror.test.ts` | cast pre-roll at a declared-in target rerolls that target's roll in place |
| 5 (#555/#557) | `yorkshire-terror.test.ts` | deferred target set after the window opens is still attached |
| 5 (#556) | `spell-cards-compound.test.ts` | layer 0 stays incomplete until the pending die is rolled |
| 5–6 (cast or reaction) | `brewer-immunity.test.ts` | a Last Cuppa countered in the layer-0 Reaction Window grants no immunity |
| 5–6 (cast or reaction) | `brewmageddon.test.ts` | a compelled Reaction holder cannot pass the Layer-0 window, and their cast counts |
| 5–6 (cast or reaction) | `brewmageddon.test.ts` | does not re-fire on a Time for Brew replay |
| 5–6 (cast or reaction) | `earl-of-earl-grey.test.ts` | a countered Earl cast takes nothing from the sitting Earl |
| 5–6 (cast or reaction) | `liquid-courage.test.ts` | the gift round resolves normally; the recipient may spend the new token in that round's window |
| 5–6 (cast or reaction) | `liquid-courage.test.ts` | refuses a spend outside a Layer-0 window or without a token |
| 5–6 (cast or reaction) | `liquid-courage.test.ts` | a Skip vote counts an unspent token holder as someone being waited on |
| 5–6 (cast or reaction) | `liquid-courage.test.ts` | a spend is invisible to card-targeting Reactions |
| 5–6 (cast or reaction) | `liquid-courage.test.ts` | two tokens are independent: each is spent on its own |
| 6 (#558/#560) | `reaction-window-skip-vote.test.ts` | rejects a vote inside the 30-second grace period |
| 6 (#558/#560) | `reaction-window-skip-vote.test.ts` | the player being waited on, a spectator and a stall-excluded participant can't vote |
| 6 (#558/#560) | `reaction-window-skip-vote.test.ts` | 4 participants, 1 being waited on: the 1st vote doesn't skip, the 2nd does; a repeat vote is a no-op |
| 6 (#558/#560) | `reaction-window-skip-vote.test.ts` | a chained Reaction cast discards the votes so far and restarts the grace period |
| 7 (#561/#562) | `brewmageddon.test.ts` | stall: forfeits outstanding compelled Action casts, excludes nobody, then restarts the roll clock |
| 7 (#561/#562) | `brewmageddon.test.ts` | a compelled Reaction holder skipped by vote forfeits their card |
| 7 (#561/#562) | `brewmageddon.test.ts` | a compelled Reaction holder timed out by the stall backstop forfeits their card |
| 7 (#561/#562) | `brewmageddon.test.ts` | a compelled Reaction holder excluded for never rolling forfeits their card |
| 7 (#561/#562) | `loaf-of-lipton.test.ts` | countered: the late roller's stall clock starts when the window closes, then a no-show is excluded |
| 7 (#561/#562) | `loaf-of-lipton.test.ts` | stall: excluding one no-show leaves the round alive while the exempt caster is still a Participant |
| 7 (#561/#562) | `reaction-window-close-on-last-cast.test.ts` | enforceStallTimeout recovers a window some earlier code already stranded |
| 7 (#561/#562) | `round-advancement.test.ts` | a stall-resolved Pending Spell Die at Layer 0 opens the reaction window instead of resolving directly |
| 7 (#561/#562) | `round-advancement.test.ts` | a stall-abandoned Deferred Forced-Reroll Target at Layer 0 opens the reaction window instead of resolving directly |
| 7 (#561/#562) | `round-advancement.test.ts` | stall exclusion at Layer 0 leads into the reaction window |
| 7 (#561/#562) | `round-advancement.test.ts` | stall exclusion at a Tie-Break Reroll Layer finalizes it with no window |
| 7 (#561/#562) | `stall-timeout.test.ts` | excludes a declared player who never rolls and resolves the round off the rest |
| 7 (#561/#562) | `stall-timeout.test.ts` | a stall-excluded Reaction-card holder doesn't hold a reaction window open (issue #463) |
| 7 (#561/#562) | `stall-timeout.test.ts` | cancels an open round whose starter never closes declarations |
| 7 (#561/#562) | `stall-timeout.test.ts` | does not cancel an open round before the timeout has elapsed |
| 7 (#561/#562) | `stall-timeout.test.ts` | cancels the round instead of resolving when a stall exclusion drops active participants below 2 |
| 7 (#561/#562) | `tea-party-revolt.test.ts` | stall enforcement abandons an outstanding pick and the round resolves |
| 7 (#561/#562) | `yorkshire-terror.test.ts` | never-resolvable deferred target is force-negated by the stall timer as a recorded no-op (issue #325) |
| 8 (#563/#564) | `admin-delete-drain-origin-round.test.ts` | Bitter Leech: deleting the origin round succeeds, later ticks stay applied, the drain stops |
| 8 (#563/#564) | `admin-delete-drain-origin-round.test.ts` | Calami-Tea: deleting the origin round succeeds, later dice ticks stay, the drain stops |
| 8 (#563/#564) | `admin-delete-round.test.ts` | reverts the brewer's cups-made modifier gain when deleting a resolved round |
| 8 (#563/#564) | `brew-iou.test.ts` | admin-deleting the paying round makes the debt owed again |
| 8 (#563/#564) | `brew-iou.test.ts` | admin-deleting the Brew IOU round erases the debt |
| 8 (#563/#564) | `resolve-round.test.ts` | admin_delete_round recomputes the cache with no bespoke revert |

### Slice 5a coverage (#555 Exit 1)

The rows above whose subject is `cast_spell_card`, `set_spell_cast_target` or `end_active_effect`, and where C# now covers each. The Pending Spell Die row is #556 (slice 5b), and Brew-tal Swap is a Reaction, so it is `cast_reaction_spell_card` (slice 6).

| TS file | Test | C# coverage |
|---|---|---|
| `brewer-immunity.test.ts` | Greater Detox can't dispel it: refused directly | `SpellCastingHttpTests.Greater_Detox_cannot_dispel_The_Last_Cuppa_and_keeps_the_card`, `SpellCastingTests.Greater_Detox_cannot_dispel_an_undispellable_effect` |
| `brewer-immunity.test.ts` | Greater Detox can't dispel it: never offered | not 5a: the picker is `get_dispellable_active_effects`, a read `RoomViewLoader` still calls in SQL |
| `brewer-immunity.test.ts` | Greater Detox can't dispel it: a dispel naming it is ignored | `ActiveEffectsTests.Dispel_ends_the_effect_from_the_dispelling_round_on_unless_undispellable_or_negated` |
| `chosen-pair-roll-transform.test.ts` | Steaming Mug Bond (Action, min) links caster + target and needs an explicit target | `SpellCastingTests.Steaming_Mug_Bond_needs_an_explicit_target_and_links_caster_and_target_on_the_lower_die`, `SpellCastingHttpTests.Steaming_Mug_Bond_needs_an_explicit_target_and_a_refusal_keeps_the_card` |
| `yorkshire-terror.test.ts` | cast pre-roll at a declared-in target (the cast half; the reroll is the resolver's) | `SpellCastingHttpTests.Yorkshire_Terror_cast_pre_roll_at_a_declared_in_target_spends_the_card_and_announces_it` |
| `yorkshire-terror.test.ts` | deferred target set after the window opens is still attached | `SpellCastingHttpTests.A_deferred_target_named_after_the_layer_0_window_opens_is_still_attached`, `SpellCastingTests.Naming_a_deferred_target_attaches_it_to_the_open_layer_0_window_and_records_its_effect` |
| `brewmageddon.test.ts` | a compelled ... cast counts (the Action half) | `SpellCastingHttpTests.A_compelled_Action_cast_in_the_Compelled_Cast_step_counts_toward_Brewmageddon`; the Reaction half is slice 6 |

The other `5–6 (cast or reaction)` rows are a Reaction counter or a Courage Token spend (slices 6 and 5b); their pre-roll cast is the generic effect-row path `SpellCastingTests` covers.


### Slice 5b coverage (#556 Exit 1)

The rows above whose subject is a Pending Spell Die, the Tea Party Revolt pick or a Courage Token spend, and where C# now covers each.

| TS file | Test | C# coverage |
|---|---|---|
| `spell-cards-compound.test.ts` | layer 0 stays incomplete until the pending die is rolled | `SpellDiceHttpTests.Layer_0_stays_incomplete_until_the_pending_die_is_rolled` (the API's advance holds, then opens the window once the die is in), `SpellDiceTests.Layer_0_stays_incomplete_until_the_pending_die_is_rolled` |
| `liquid-courage.test.ts` | the gift round resolves normally; the recipient may spend the new token in that round's window (the spend half) | `SpellDiceTests.The_recipient_may_spend_a_token_gifted_in_this_round`, `SpellDiceHttpTests.A_spend_writes_a_pending_die_on_the_gift_and_the_bridge_bumps_or_closes_the_poll` |
| `liquid-courage.test.ts` | refuses a spend outside a Layer-0 window or without a token | `SpellDiceHttpTests.A_spend_refuses_outside_a_Layer_0_window_or_without_a_token`, `SpellDiceTests.A_spend_refuses_outside_a_Layer_0_window_without_a_roll_or_without_a_token` |
| `liquid-courage.test.ts` | two tokens are independent: each is spent on its own | `SpellDiceTests.Two_tokens_are_spent_oldest_first_each_on_its_own` |
| `liquid-courage.test.ts` | a Skip vote counts an unspent token holder as someone being waited on | not 5b: the Skip vote is slice 6 |
| `liquid-courage.test.ts` | a spend is invisible to card-targeting Reactions | not 5b: the targeting check is `cast_reaction_spell_card` (slice 6). The spend row carries `courage_token_cast_id`, which the resolver reads as `IsCourageSpend` |
| `tea-party-revolt.test.ts` (rows already covered above) | holds layer 0 while the pick is outstanding; after the pick the chosen player brews (the pick half) | `SpellDiceHttpTests.The_lowest_roller_picks_who_brews_and_the_SQL_hold_releases`, `SpellDiceTests.The_lowest_roller_picks_and_the_pick_fills_every_outstanding_Revolt`. Who then brews is golden `05-tea-party-revolt-picked` |

The `tea-party-revolt.test.ts` stall row and the `round-advancement.test.ts` stall-resolved Pending Spell Die row belong to slice 7 (stall).

### Slice 6a coverage (#558 Exit 1)

The logged rows whose subject is a Reaction Window pass, Skip vote, time-out or close, and where C# now covers each. Reaction casts, the card-targeting check and Brew-tal Swap are slice 6b (#559).

| TS file | Test | C# coverage |
|---|---|---|
| `reaction-window-skip-vote.test.ts` | rejects a vote inside the 30-second grace period | `ReactionWindowHttpTests.Rejects_a_vote_inside_the_30_second_grace_period`, `ReactionWindowsTests.Rejects_a_vote_inside_the_30_second_grace_period` |
| `reaction-window-skip-vote.test.ts` | the player being waited on, a spectator and a stall-excluded participant can't vote | `ReactionWindowHttpTests.The_player_being_waited_on_a_spectator_and_a_stall_excluded_participant_cant_vote`, `ReactionWindowsTests` (same name) |
| `reaction-window-skip-vote.test.ts` | 4 participants, 1 being waited on: the 1st vote doesn't skip, the 2nd does; a repeat vote is a no-op | `ReactionWindowsTests.Four_participants_one_waited_on_the_first_vote_does_not_skip_the_second_does_and_a_repeat_is_a_no_op`, `ReactionWindowHttpTests.The_threshold_skips_the_waited_on_a_repeat_is_a_no_op_and_a_compelled_holder_forfeits` (3 participants, threshold 2) |
| `reaction-window-skip-vote.test.ts` | a chained Reaction cast discards the votes so far and restarts the grace period | `ReactionWindowHttpTests.A_chained_Reaction_bump_discards_the_votes_so_far_and_restarts_the_grace_period` (the SQL bump a Reaction cast runs, then the C# vote), `ReactionWindowsTests.A_chained_bump_discards_the_votes_so_far_and_restarts_the_grace_period` |
| `liquid-courage.test.ts` | a Skip vote counts an unspent token holder as someone being waited on | `ReactionWindowHttpTests.A_Skip_vote_counts_an_unspent_token_holder_as_someone_being_waited_on`, `ReactionWindowsTests` (same name) |
| `brewmageddon.test.ts` | a compelled Reaction holder cannot pass the Layer-0 window, and their cast counts (the pass half) | `ReactionWindowHttpTests.A_compelled_Reaction_holder_cannot_pass_the_Layer_0_window`, `ReactionWindowsTests` (same name). The cast half is `cast_reaction_spell_card` (6b) |
| `brewmageddon.test.ts` (slice 7 row) | a compelled Reaction holder skipped by vote forfeits their card (the command half) | `ReactionWindowHttpTests.The_threshold_skips_the_waited_on_a_repeat_is_a_no_op_and_a_compelled_holder_forfeits`. Stall enforcement itself stays slice 7 |
| `stall-timeout.test.ts` (slice 7 row) | a stall-excluded Reaction-card holder doesn't hold a reaction window open (issue #463) (the predicate half) | `ReactionWindowsTests.A_stall_excluded_holder_or_a_spectator_is_never_a_Reaction_Source` |

Still not 6a: the `5–6` rows for a countered Last Cuppa, a countered Earl, Brewmageddon not re-firing on a replay, and a spend invisible to card-targeting Reactions. Each one asserts `cast_reaction_spell_card` (6b).

### Slice 6b coverage (#559 Exit 1)

These are the logged rows that slices 5a and 6a left for the Reaction cast, and where C# now covers each. In the original TS tests, the countered Last Cuppa and countered Earl rows faked the counter with an admin `negated = true`. Here a real CARD Reaction (Saving Steep) is cast through the new endpoint. Its d20 is then rewritten to a hit, because the API's die is random.

| TS file | Test | C# coverage |
|---|---|---|
| `chosen-pair-roll-transform.test.ts` | Brew-tal Swap (Reaction) emits a swap roll_pair_transform cast over caster + target | `ReactionCastingTests.Brew_tal_Swap_emits_a_swap_roll_pair_transform_cast_over_caster_and_target`, `ReactionCastHttpTests.Brew_tal_Swap_emits_a_swap_over_caster_and_target_and_the_round_resolves_on_the_swapped_rolls` (the round then resolves on the swapped rolls) |
| `brewer-immunity.test.ts` | a Last Cuppa countered in the layer-0 Reaction Window grants no immunity | `ReactionCastHttpTests.A_Last_Cuppa_countered_in_the_layer_0_Reaction_Window_grants_no_immunity` |
| `earl-of-earl-grey.test.ts` | a countered Earl cast takes nothing from the sitting Earl | `ReactionCastHttpTests.A_countered_Earl_cast_takes_nothing_from_the_sitting_Earl` |
| `brewmageddon.test.ts` | a compelled Reaction holder cannot pass the Layer-0 window, and their cast counts (the cast half) | `ReactionCastHttpTests.A_compelled_Reaction_holders_cast_counts_toward_Brewmageddon` (the bridge tags every row `compelled_by`, and the round resolves) |
| `brewmageddon.test.ts` | does not re-fire on a Time for Brew replay | `ReactionCastHttpTests.Brewmageddon_does_not_re_fire_on_a_Time_for_Brew_replay`. No Reaction cast is involved: Brewmageddon and the compelled cast go through the 5a endpoint, and the replay through slice 3's confirm |
| `liquid-courage.test.ts` | a spend is invisible to card-targeting Reactions | `ReactionCastingTests.A_spend_is_invisible_to_card_targeting_Reactions`, `ReactionCastHttpTests` (same name) |
| `reaction-window-close-on-swap.test.ts`, `reaction-window-close-on-last-cast.test.ts` (not in the audit; the SQL path keeps them) | a swap or a last cast that leaves no Reaction Source closes the window | `ReactionCastHttpTests.Swapping_away_the_last_Reaction_card_closes_the_window_and_names_the_round`, `Keeping_the_Reaction_card_leaves_the_window_open`, `ReactionCastingTests.Swapping_away_the_last_Reaction_card_closes_the_window`, `Another_Reaction_Source_keeps_the_window_open_with_a_new_poll_round` |

That clears every logged `5–6` and `6` row. The `7` rows are stall (#561/#562).

### Slice 7 coverage (#561/#562 Exit 1)

The rows above logged for slice 7, and where C# now covers each. `StallCheckTests` is the pure clock and the write under the lock; `StallCheckHttpTests` runs the view against real Postgres. "Then advances" means the same transaction runs `AdvanceRound`, so what the round does next is `AdvanceRoundScenarioTests` and the goldens.

| TS file | Test | C# coverage |
|---|---|---|
| `brewmageddon.test.ts` | stall: forfeits outstanding compelled Action casts, excludes nobody, then restarts the roll clock | `StallCheckTests.An_owed_compelled_action_cast_is_forfeited_five_minutes_after_close_before_anyone_is_excluded`, `A_stalled_compelled_step_forfeits_each_owed_player_with_the_stall_reason`, `The_layer_zero_clock_runs_from_the_end_of_the_compelled_step` |
| `brewmageddon.test.ts` | a compelled Reaction holder skipped by vote forfeits their card | `ReactionWindowHttpTests.The_threshold_skips_the_waited_on_a_repeat_is_a_no_op_and_a_compelled_holder_forfeits` (a Skip vote, not a stall: covered at 6a) |
| `brewmageddon.test.ts` | a compelled Reaction holder timed out by the stall backstop forfeits their card | `StallCheckTests.An_open_window_times_out_five_minutes_into_its_poll_round`, `A_timed_out_window_auto_passes_through_the_locked_window`, `StallCheckHttpTests.A_stalled_reaction_window_times_out_with_a_timeout_pass`; the forfeit per auto-passed player is `ReactionWindowsTests.The_backstop_auto_passes_everyone_still_waited_on_in_ordinal_order_and_closes` |
| `brewmageddon.test.ts` | a compelled Reaction holder excluded for never rolling forfeits their card | `StallCheckTests.An_exclusion_that_leaves_one_player_cancels_and_does_not_advance` (each Layer-0 exclusion writes `_forfeit_compelled_card` with reason `excluded`) |
| `loaf-of-lipton.test.ts` | countered: the late roller's stall clock starts when the window closes, then a no-show is excluded | `StallCheckTests.A_closed_layer_zero_window_restarts_the_roll_clock` |
| `loaf-of-lipton.test.ts` | stall: excluding one no-show leaves the round alive while the exempt caster is still a Participant | `StallCheckTests.Layer_zero_excludes_the_players_who_never_rolled`, `LayerReadinessTests.A_roll_exempt_caster_is_not_expected` (the exempt caster is neither expected nor excluded) |
| `reaction-window-close-on-last-cast.test.ts` | enforceStallTimeout recovers a window some earlier code already stranded | `StallCheckTests.An_open_window_with_no_reaction_source_left_is_recovered`, `ReactionWindowHttpTests.Stall_recovery_closes_a_window_only_while_nobody_has_a_Reaction_Source` |
| `round-advancement.test.ts` | a stall-resolved Pending Spell Die at Layer 0 opens the reaction window instead of resolving directly | `StallCheckTests.Released_holds_roll_the_die_abandon_the_casts_then_advance_on_the_reloaded_snapshot` (the advance after the release writes the `open_reaction_window` bridge) |
| `round-advancement.test.ts` | a stall-abandoned Deferred Forced-Reroll Target at Layer 0 opens the reaction window instead of resolving directly | `StallCheckTests.Released_holds_roll_the_die_abandon_the_casts_then_advance_on_the_reloaded_snapshot`, `StallCheckHttpTests.A_stalled_deferred_reroll_target_is_abandoned` |
| `round-advancement.test.ts` | stall exclusion at Layer 0 leads into the reaction window | `StallCheckTests.Layer_zero_excludes_the_players_who_never_rolled` (`Advances`), `AdvanceRoundScenarioTests.Pre_roll_transforms_attach_to_the_window_the_bridge_opens_and_are_shimmed` (a complete Layer 0 opens the window) |
| `round-advancement.test.ts` | stall exclusion at a Tie-Break Reroll Layer finalizes it with no window | `StallCheckTests.A_tie_layer_excludes_its_non_rollers_from_when_it_was_entered_and_never_cancels`, `AdvanceRoundScenarioTests.The_tie_break_layer_resolves_with_a_late_heist_moving_the_card` |
| `stall-timeout.test.ts` | excludes a declared player who never rolls and resolves the round off the rest | `StallCheckHttpTests.A_stalled_roller_is_excluded_and_the_round_then_resolves` |
| `stall-timeout.test.ts` | a stall-excluded Reaction-card holder doesn't hold a reaction window open (issue #463) | `ReactionWindowsTests.A_stall_excluded_holder_or_a_spectator_is_never_a_Reaction_Source` (covered at 6a) |
| `stall-timeout.test.ts` | cancels an open round whose starter never closes declarations | `StallCheckHttpTests.A_stalled_open_round_is_cancelled_announced_and_gone_from_the_fresh_view` |
| `stall-timeout.test.ts` | does not cancel an open round before the timeout has elapsed | `StallCheckTests.An_open_round_is_cancelled_five_minutes_after_it_started_and_not_before`, `StallCheckHttpTests.Nothing_stalled_means_a_read_only_load` |
| `stall-timeout.test.ts` | cancels the round instead of resolving when a stall exclusion drops active participants below 2 | `StallCheckTests.Layer_zero_cancels_when_fewer_than_two_would_be_left`, `An_exclusion_that_leaves_one_player_cancels_and_does_not_advance` |
| `tea-party-revolt.test.ts` | stall enforcement abandons an outstanding pick and the round resolves | `StallCheckTests.Everyone_rolled_releases_every_layer_zero_hold_in_one_action`, `Released_holds_roll_the_die_abandon_the_casts_then_advance_on_the_reloaded_snapshot`; how the round resolves is golden `05-tea-party-revolt-pick-abandoned` |
| `yorkshire-terror.test.ts` | never-resolvable deferred target is force-negated by the stall timer as a recorded no-op (issue #325) | `StallCheckHttpTests.A_stalled_deferred_reroll_target_is_abandoned` |

That clears every logged `7` row.

### Slice 8 coverage (#563 Exit 1)

The rows above logged for slice 8, and where C# now covers each. `AdminDeleteRoundDomainTests` removes the round from the snapshot the way the foreign keys do (cascade, and `source_cast_id` set null, 0116), then evaluates the next round.

| TS file | Test | C# coverage |
|---|---|---|
| `admin-delete-drain-origin-round.test.ts` | Bitter Leech: deleting the origin round succeeds, later ticks stay applied, the drain stops | `AdminHttpTests.Deleting_a_drains_origin_round_keeps_later_ticks_and_ends_the_drain`, `AdminDeleteRoundDomainTests.Bitter_Leech_deleting_the_origin_round_stops_the_drain` |
| `admin-delete-drain-origin-round.test.ts` | Calami-Tea: deleting the origin round succeeds, later dice ticks stay, the drain stops | `AdminDeleteRoundDomainTests.Calami_Tea_deleting_the_origin_round_stops_the_dice_tick`. The foreign-key half is the Bitter Leech HTTP test, which uses the same `source_cast_id` path |
| `admin-delete-round.test.ts` | reverts the brewer's cups-made modifier gain when deleting a resolved round | `AdminHttpTests.Deleting_a_resolved_round_reverts_the_brewers_cups_made_gain` |
| `brew-iou.test.ts` | admin-deleting the paying round makes the debt owed again | `AdminDeleteRoundDomainTests.Brew_IOU_deleting_the_paying_round_makes_the_debt_owed_again` |
| `brew-iou.test.ts` | admin-deleting the Brew IOU round erases the debt | `AdminDeleteRoundDomainTests.Brew_IOU_deleting_the_IOU_round_erases_the_debt` |
| `resolve-round.test.ts` | admin_delete_round recomputes the cache with no bespoke revert | `AdminHttpTests.Deleting_a_round_recomputes_every_persistent_modifier_target_from_base_plus_other_deltas` |

The TS suites `admin-card-allocation.test.ts`, `admin-card-allocation-draw-redirect.test.ts` and `admin-delete-round.test.ts` tested the SQL path until #564 deleted them (see *Retired at #564* below). Each of their cases has a twin in `AdminHttpTests`: allocation, unassign, the assignments list, the Stale Biscuit choices, RFB16–RFB18, and the audit row and cascade. End Test Session had no TS test, and `AdminHttpTests.End_test_session_clears_the_test_room_and_only_the_callers_pointer` now covers it.

### Not in the audit, already covered in C#

| TS file | Test | C# equivalent |
|---|---|---|
| `room-auto-creation.test.ts` | 4 tests of `enter_todays_room` (creates the room, no duplicate, keeps the modifier, two players share it) | `RoomEntryHttpTests` (`Entry_creates_todays_room_and_seats_the_caller_idempotently`, `Entry_keeps_an_existing_seats_modifier`) |
| `spell-cards-table-wild.test.ts` | `apply_roll_swap` / `apply_roll_flip` | `AdvanceRoundScenarioTests.An_unapplied_swap_exchanges_high_and_low` / `An_unapplied_flip_is_recorded_and_flips_every_roll` |
| `tie-break-and-reroll.test.ts` | an advantage or disadvantage cast is ignored on a tie-break reroll | `RollSubmissionTests.A_tie_break_layer_roll_ignores_advantage_and_goes_in_the_current_layer` |
| `tie-break-and-reroll.test.ts` | `advance_round_layer` rejects a player who didn't roll the current layer | Round Backfill's stranger check (`RoundBackfillRules`) |
| `ward-phase.test.ts` | a roll-domain ward blocks a forced_reroll | golden `2-ward-blocks-roll-transform` |
| `tie-break-and-reroll.test.ts` | `get_round_layer_history` returns completed layers to a spectator | none: nothing in TS or C# calls `get_round_layer_history` any more. It is dead SQL, left for the #570 sweep |

## Retired at #552 (migration 0169)

Slice 3's SQL (round lifecycle and roll submission) is gone, so tests that called it changed one of two ways:

- **Setup only:** a test that only started, declared into or closed a round to reach later-slice SQL now does it with `startRoundAs`, `declareInAs` and `closeRoundAs` (`tests/integration/setup.ts`). These write the same rows as the service role, and `closeRoundAs` runs the same close-time bridges the API does. Nothing is lost.
- **Slice 3 was the subject:** the test is deleted. Each has the C# equivalent below. Where a test had later-slice assertions too, those stay in TS and only the slice-3 part went.

### Slice-3 tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `round-lifecycle.test.ts` | starting a round auto-enrolls the starter as its first participant | `RoundLifecycleHttpTests.Start_opens_a_round_with_the_caller_declared_and_announces_it` |
| `round-lifecycle.test.ts` | rejects a second start attempt while a round is already open | `RoundLifecycleHttpTests.Start_while_a_round_is_active_is_409_and_leaves_one_round` (the `rounds_one_active_per_room` constraint test stays in TS) |
| `round-lifecycle.test.ts` | lets another present player declare in while the round is open | `RoundLifecycleHttpTests.Declare_in_adds_the_caller_and_announces_a_version` |
| `round-lifecycle.test.ts` | rejects a close attempt from anyone other than the starter | `RoundLifecycleHttpTests.Close_refuses_a_non_starter_a_lone_player_and_a_round_already_closed` |
| `round-lifecycle.test.ts` | blocks close until at least 2 players have declared in | same |
| `round-lifecycle.test.ts` | lets the starter close once at least 2 players have declared in | `RoundLifecycleHttpTests.Close_locks_the_round_and_announces_it` |
| `round-lifecycle.test.ts` | does not retroactively add a player who logs in mid-day to an open round | `RoundLifecycleHttpTests.Start_opens_a_round_with_the_caller_declared_and_announces_it` (only the starter is declared) |
| `declare-in-late.test.ts` | lets a player join a closed round with no rolls yet | `RoundLifecycleHttpTests.Late_declare_works_on_a_closed_round_nobody_has_rolled_in` |
| `declare-in-late.test.ts` | is idempotent on repeat calls | same |
| `declare-in-late.test.ts` | fails once a roll has already landed (RFB31) | `RoundLifecycleHttpTests.Late_declare_after_a_roll_or_on_an_open_round_is_409` |
| `declare-in-late.test.ts` | fails while the round is still open | same |
| `roll-and-resolve.test.ts` | submit_roll rejects a caller who is not a declared participant | `RollSubmissionHttpTests.A_player_who_is_not_a_participant_is_not_an_expected_roller` |
| `roll-and-resolve.test.ts` | submit_roll rejects rolling before the round is closed | `RollSubmissionHttpTests.A_round_still_open_for_declarations_is_not_open_for_rolling` |
| `manual-roll-and-settings.test.ts` | records a manual roll with input_mode = 'manual' and enforces the 1-20 range | `RollSubmissionHttpTests.Manual_roll_records_the_number_read_off_the_die`, `Manual_roll_outside_1_to_20_is_400_and_writes_nothing` |
| `manual-roll-and-settings.test.ts` | submit_manual_roll rejects a caller who is not a declared participant | `RollSubmissionTests.Rolling_before_the_round_closes_or_out_of_turn_is_refused` |
| `manual-roll-and-settings.test.ts` | records input_mode for each roll_input_mode preference (4 cases) | `RollSubmissionTests.A_plain_roll_is_one_die_with_the_modifier_snapshot` (`in_app`), `A_manual_roll_records_the_number_as_entered` (`manual`). The preference never reached the server. |
| `admin-proxy-roll.test.ts` | folds an absent player into a closed round with no rolls yet | `RollSubmissionHttpTests.Proxy_roll_seats_and_declares_the_target_and_records_an_admin_entered_roll` |
| `admin-proxy-roll.test.ts` | rejects a non-admin caller | `RollSubmissionHttpTests.Proxy_roll_needs_an_admin_and_a_known_player` |
| `admin-proxy-roll.test.ts` | fails once a roll has already landed (RFB32) | `RollSubmissionHttpTests.Proxy_roll_after_someone_has_rolled_is_the_stale_round_refusal` |
| `admin-proxy-roll.test.ts` | records a pending spell draw for the proxied player on a nat 20 | `RollSubmissionHttpTests.Proxy_crit_records_a_pending_spell_draw_for_the_target` |
| `discarded-advantage-roll.test.ts` | persists the discarded roll when disadvantage applies | `RollSubmissionTests.Disadvantage_keeps_the_lower_die` |
| `discarded-advantage-roll.test.ts` | persists the discarded roll when advantage applies | `RollSubmissionTests.Advantage_keeps_the_higher_die_and_records_both` |
| `discarded-advantage-roll.test.ts` | records the advantage roll transform into cast_inputs | same |
| `discarded-advantage-roll.test.ts` | records the disadvantage roll transform into cast_inputs | `RollSubmissionTests.Disadvantage_keeps_the_lower_die` |
| `discarded-advantage-roll.test.ts` | advantage + disadvantage on one player cancel to a single d20 | `RollSubmissionTests.Advantage_and_disadvantage_cancel_to_the_single_first_die` |
| `discarded-advantage-roll.test.ts` | submit_roll records the conditional-advantage branch (the cast half stays, in `gamblers-infusion-cast.test.ts`) | `RollSubmissionTests.A_conditional_advantage_takes_a_second_die_only_when_the_first_clears_the_threshold` |
| `discarded-advantage-roll.test.ts` | records the branch the first die selected, consistently, across many rounds | same (scripted dice cover each branch) |
| `discarded-advantage-roll.test.ts` | a conditional-advantage cast leaves an existing advantage+disadvantage pair to cancel | `RollSubmissionTests.Advantage_and_disadvantage_cancel_to_the_single_first_die` |
| `ward-phase.test.ts` | a positive roll-domain ward blocks a static advantage at submit_roll | `RollSubmissionTests.A_roll_ward_of_the_matching_polarity_stops_the_second_die_and_marks_the_cast_warded` (added here) |
| `ward-phase.test.ts` | submit_roll_as blocks a static advantage the same way | same; `RollSubmission.As` shares the roll path |
| `brewmageddon.test.ts` | the roll-hold and advantage-roll half of "holds all rolling until every compelled Action cast is in" (the Compelled Cast step half stays) | `RollSubmissionTests.An_owed_compelled_cast_holds_rolling_for_everyone`, `Advantage_keeps_the_higher_die_and_records_both` |

### Later-slice tests deleted here (2)

Both drove the Marked for Brew / Stale Biscuit redirect through a Proxy Roll crit. The redirect itself is the `_apply_crit_redirect` bridge, which the other crit entry points still exercise in TS.

| Slice | TS file | Test | C# coverage (slice 4 Exit 1, #553) |
|---|---|---|---|
| 4 (#553/#554) | `marked-for-brew.test.ts` | admin_proxy_roll: a proxied nat 20 for the target is the caster's draw | `SpellDrawHttpTests.A_proxied_nat_20_for_a_marked_player_is_the_casters_draw` |
| 4 (#553/#554) | `stale-biscuit.test.ts` | admin_proxy_roll: a proxied nat 20 for the target, drawn by the target, goes to the caster | `SpellDrawHttpTests.A_proxied_nat_20_drawn_by_a_player_under_stale_biscuit_goes_to_the_caster` |

## Retired at #564 (migration 0182)

Slice 8's SQL (`admin_get_card_assignments`, `admin_allocate_spell_card`, `admin_unassign_spell_card`, `admin_delete_round` and `end_test_session`) is gone. Every TS test that called it had slice 8 as its subject, so each is deleted; none was setup-only. `admin-card-allocation.test.ts`, `admin-card-allocation-draw-redirect.test.ts` and `admin-delete-round.test.ts` are gone as files. The slice's later-slice rows (Round Deletion in `admin-delete-drain-origin-round`, `brew-iou`, `resolve-round` and `admin-delete-round`) were already deleted at #549 and are covered under *Slice 8 coverage* above. End Test Session had no TS test.

### Slice-8 tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `admin-card-allocation.test.ts` | rejects a non-admin caller | `AdminHttpTests.Every_admin_endpoint_refuses_a_non_admin_and_changes_nothing` |
| `admin-card-allocation.test.ts` | admin_allocate_spell_card assigns the card, held_by_player, and a spell_draws row | `AdminHttpTests.Allocation_assigns_the_card_and_records_an_admin_allocation_draw` |
| `admin-card-allocation.test.ts` | appears in the assigned player's spell collection as discovered | `AdminHttpTests.Allocation_assigns_the_card_and_records_an_admin_allocation_draw` (the `spell_draws` row is what `get_player_spell_collection` counts; that read is not slice 8 and is unchanged) |
| `admin-card-allocation.test.ts` | rejects assigning a card that's already held by someone else (RFB07) | `AdminHttpTests.Allocation_refuses_bad_input_in_sql_order`, `CardAllocationTests` |
| `admin-card-allocation.test.ts` | rejects assigning to a player who already holds a different card (RFB08) | `AdminHttpTests.Allocation_to_a_player_already_holding_a_card_is_refused_and_names_it` |
| `admin-card-allocation.test.ts` | admin_unassign_spell_card returns a held card to in_deck without touching spell_draws | `AdminHttpTests.Unassign_returns_the_card_to_the_deck_keeps_the_draw_and_the_card_can_go_again` |
| `admin-card-allocation.test.ts` | rejects unassigning a card that's already in_deck (RFB09) | `AdminHttpTests.Unassign_refuses_a_card_in_the_deck_and_an_unknown_card` |
| `admin-card-allocation.test.ts` | after unassign, the card can be reassigned to a different player | `AdminHttpTests.Unassign_returns_the_card_to_the_deck_keeps_the_draw_and_the_card_can_go_again` |
| `admin-card-allocation.test.ts` | admin_get_card_assignments reports every catalog card with its holder | `AdminHttpTests.Card_assignments_list_every_instance_with_its_holder_by_tier_then_name` |
| `admin-card-allocation-draw-redirect.test.ts` | refuses with RFB57 naming the beneficiary, and changes nothing | `AdminHttpTests.A_live_mark_is_refused_with_the_beneficiary_and_changes_nothing` (the API names the beneficiary by id; see `admin-command-bridges.md`, *Known differences*) |
| `admin-card-allocation-draw-redirect.test.ts` | 'target': allocates to the target anyway and the mark stays live | `AdminHttpTests.Target_allocates_anyway_and_the_mark_stays_live` |
| `admin-card-allocation-draw-redirect.test.ts` | 'beneficiary': the card goes to the marker and the mark is spent | `AdminHttpTests.Beneficiary_sends_the_card_to_the_marker_and_spends_the_mark` |
| `admin-card-allocation-draw-redirect.test.ts` | 'beneficiary' with a card already held: it lands as their keep-or-swap choice | `AdminHttpTests.Beneficiary_holding_a_card_gets_it_as_a_keep_or_swap_choice` |
| `admin-card-allocation-draw-redirect.test.ts` | 'beneficiary' with a full hand fizzles: the target gets the card and the mark is spent | `AdminHttpTests.Beneficiary_with_a_full_hand_fizzles_to_the_target_and_spends_the_mark` |
| `admin-card-allocation-draw-redirect.test.ts` | a fizzle onto a target already holding a card is refused (RFB08) and the mark stays live | `AdminHttpTests.A_fizzle_onto_a_target_holding_a_card_is_refused_and_the_mark_stays_live` |
| `admin-card-allocation-draw-redirect.test.ts` | without a mark, a plain allocation is unchanged | `AdminHttpTests.Allocation_assigns_the_card_and_records_an_admin_allocation_draw` |
| `admin-card-allocation-draw-redirect.test.ts` | 'beneficiary' when the target has no live mark is refused (RFB58) | `AdminHttpTests.Beneficiary_without_a_live_mark_is_refused` |
| `admin-delete-round.test.ts` | rejects a non-admin caller (RFB16) | `AdminHttpTests.Every_admin_endpoint_refuses_a_non_admin_and_changes_nothing` |
| `admin-delete-round.test.ts` | rejects a blank reason (RFB17) | `AdminHttpTests.Delete_round_refuses_a_blank_reason_and_a_missing_round` |
| `admin-delete-round.test.ts` | rejects a round that doesn't exist (RFB18) | `AdminHttpTests.Delete_round_refuses_a_blank_reason_and_a_missing_round` |
| `admin-delete-round.test.ts` | deletes the round, cascades its participants, and logs an audit row with the reason | `AdminHttpTests.Delete_round_cascades_logs_the_audit_row_and_announces_the_room` |

C# test `TestCopyHttpTests.The_SQL_end_test_session_deletes_copies_too` (#644, called `end_test_session` directly) is deleted too. Its C# equivalent is `TestCopyHttpTests.End_test_session_deletes_every_copy_and_its_draws_and_leaves_real_instances`, which goes through `POST /test-room/end-session`. `RfbApiRoleTests` now asserts the five functions are gone.

No later-slice test was deleted here.

## Retired at #560 (migration 0179)

Slice 6's SQL (Reaction Window pass, Skip vote and time-out, the Reaction cast and the card swap) is gone. Every TS test that called it had slice 6 as its subject, or reached it only to read SQL with no app caller, so each is deleted; none was setup-only. `reaction-window-close-on-last-cast`, `reaction-window-close-on-swap`, `reaction-window-pending-players`, `spell-cards-reaction-modifiers` and `persistent-modifier-cards` (its one remaining test) are gone as files.

### Slice-6 tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `reaction-window-close-on-last-cast.test.ts` | closes the window when the sole eligible holder casts their Reaction card (generic effect-loop path) | `ReactionWindowsTests.The_chaining_bump_closes_the_window_when_nobody_is_left` (every cast judges the poll with its card spent through `ReactionWindows.ReopenOrClosePoll`) |
| `reaction-window-close-on-last-cast.test.ts` | closes the window when the sole eligible holder casts a by-name early-return Reaction card | `ReactionCastHttpTests.Brew_tal_Swap_emits_a_swap_over_caster_and_target_and_the_round_resolves_on_the_swapped_rolls` (Brew-tal Swap is the by-name branch; the round resolving means the window closed), `ReactionWindowsTests.The_chaining_bump_closes_the_window_when_nobody_is_left` |
| `reaction-window-close-on-last-cast.test.ts` | leaves the window open while another eligible Reaction-card holder remains | `ReactionCastHttpTests.A_chained_cast_with_another_Reaction_Source_left_opens_a_new_poll_round`, `ReactionCastingTests.Another_Reaction_Source_keeps_the_window_open_with_a_new_poll_round` |
| `reaction-window-close-on-swap.test.ts` | closes the window and hands back the round id when the sole eligible holder swaps their Reaction card away | `ReactionCastHttpTests.Swapping_away_the_last_Reaction_card_closes_the_window_and_names_the_round`, `ReactionCastingTests.Swapping_away_the_last_Reaction_card_closes_the_window` |
| `reaction-window-close-on-swap.test.ts` | leaves the window open when the resolving player keeps a Reaction card through the swap | `ReactionCastHttpTests.Keeping_the_Reaction_card_leaves_the_window_open` |
| `reaction-window-close-on-swap.test.ts` | does not close the window while another eligible holder remains | `ReactionCastingTests.Swapping_away_the_last_Reaction_card_closes_the_window` (the close turns on `ReactionWindows.EligibleCount`), `ReactionWindowsTests.A_Reaction_card_holder_is_a_Reaction_Source_and_an_Action_card_holder_is_not` |
| `reaction-window-pending-players.test.ts` | returns nothing when no reaction window is open | `ReactionWindowsTests.The_view_has_no_window_once_it_closes_or_while_the_round_is_open` (`get_reaction_window_pending_players` had no caller since #558) |
| `reaction-window-pending-players.test.ts` | lists every eligible holder who hasn't passed yet, and drops each as they pass | `ReactionWindowsTests.The_view_shows_the_viewers_eligibility_their_pass_who_is_waited_on_and_the_Skip_vote`, `ReactionWindowHttpTests.The_room_view_reads_the_window_from_the_snapshot` |
| `reaction-window-pending-players.test.ts` | resets to the new poll round's eligible holders once a cast reopens the window | `ReactionWindowsTests.A_pass_from_an_earlier_poll_round_does_not_count`, `ReactionCastingTests.Another_Reaction_Source_keeps_the_window_open_with_a_new_poll_round` |
| `spell-cards-reaction-modifiers.test.ts` | Six Sugars (dice_modifier, Reaction/Self) resolves 1d6 through the reaction window | the cast's rows: `ReactionCastingTests.A_table_wide_Reaction_die_fans_out_over_every_participant_and_rolls_now` (the effect-row loop and its dice); the resolution: `AdvanceRoundScenarioTests` (Six Sugars) |
| `spell-cards-reaction-modifiers.test.ts` | Mug Shot (set_modifier, Reaction/Opponent) negates a target's modifier through the reaction window | the cast's rows: `ReactionCastingTests.A_redirect_records_nothing_of_its_own_and_points_the_target_cast_at_itself` and the effect-row loop; `set_modifier` resolution: `SpellCastingTests` / `AdvanceRoundScenarioTests.Gaps` |
| `chosen-pair-roll-transform.test.ts` | Brew-tal Swap cannot target yourself | `ReactionCastingTests.Brew_tal_Swap_needs_an_opponent_who_is_in_the_round` |
| `effect-invocation.test.ts` | an invocation card cannot invoke another invocation card (RFB49) | `ReactionCastingTests.Invocation_refuses_your_own_cast_for_Brew_merang_and_another_invocation_for_both` |
| `persistent-modifier-cards.test.ts` | Tea-tally Spent refuses a caster with nothing to spend (RFB44) and a missing amount (RFB45) | `ReactionCastingTests.Tea_tally_Spent_needs_an_amount_and_a_modifier_to_spend` |
| `spell-cards.test.ts` | resolve_card_swap keeping the new card reshuffles the old one back to in_deck | `ReactionCastingTests.Keeping_the_new_card_returns_the_held_one_and_holds_the_pending_one`, `ReactionCastHttpTests.A_swap_with_no_live_round_only_changes_the_hand` |
| `spell-cards.test.ts` | resolve_card_swap keeping the old card reshuffles the new one back to in_deck | `ReactionCastHttpTests.Keeping_the_Reaction_card_leaves_the_window_open` (asserts held / in_deck), `ReactionCastingTests.A_swap_with_no_live_round_or_no_open_window_only_changes_the_hand` |
| `spell-cards-table-wild.test.ts` | Drip Tray (tea_maker_override/highest_modifier) surfaces its mode via get_tea_maker_override | the subject, `get_tea_maker_override`, has no app caller (dead SQL, left for #570); Drip Tray's resolution: `AdvanceRoundScenarioTests.Gaps` (Drip Tray seeded cast) |

C# test `ReactionWindowActingAsTests` (#591, called `pass_reaction_window` directly) is deleted too. Its C# equivalent is `ReactionWindowHttpTests.An_admin_passing_under_acting_as_passes_as_the_test_player`.

No later-slice test was deleted here.

## Retired at #562 (migration 0181)

Slice 7's SQL stall sweeps and the interim `enforceStall` server action are gone, and the C# room view is the only stall enforcement. Most stall tests were already deleted at #549 (logged above, now covered by "Slice 7 coverage"). Only two TS tests still called a dropped function.

### Slice-7 tests deleted here (2)

| TS file | Test | C# equivalent |
|---|---|---|
| `tea-party-revolt.test.ts` | stall recovery is a no-op when no pick is outstanding | `StallCheckTests.A_resolved_die_an_abandoned_target_and_a_made_pick_hold_nothing` |
| `tea-party-revolt.test.ts` | nobody can abandon the pick before the stall clock runs out | `StallCheckTests.Layer_zero_waits_five_minutes_from_close` (the Layer-0 clock gates every hold release), `Applying_decides_again_and_writes_nothing_when_the_clock_no_longer_fires` |

The unit tests of the deleted TS (`roomStall.test.ts`, `stallTimeout.test.ts`) and the API-only wrapper cases for `cancelRound`, `excludeRoundParticipant`, `timeOutReactionWindow` and `closeReactionWindow` went with the code they tested. No later-slice test was deleted here.

## Retired at #554 (migration 0171)

Slice 4's SQL (the spell draws) is gone, so tests that called it changed one of two ways:

- **Setup only:** a test that only recorded or drew a crit's card to reach later-slice SQL now does it with `recordPendingDrawAs`, `drawPendingAs` and `drawCardAs` (`tests/integration/setup.ts`). These write the same rows as the service role through the same Draw Redirect bridges the API calls (`_apply_crit_redirect`, `_land_drawn_instance`), so the Marked for Brew and Stale Biscuit suites still drive the real redirect rules. Converted: `marked-for-brew`, `stale-biscuit` (including its manual-draw test), `pending-spell-draw-gate`, `spell-draws-read-policy`, the two `resolve_card_swap` tests in `spell-cards`, and the corpus's `marked-for-brew` scenarios. Nothing is lost.
- **Slice 4 was the subject:** the test is deleted. Each has the C# equivalent below. `draw-spell-card-as-forced-nat1.test.ts` is gone; `manual-spell-card-draw.test.ts` keeps only its `get_pending_spell_draw` read-back.

### Slice-4 tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `manual-spell-card-draw.test.ts` | record_pending_spell_draw is idempotent for a repeat call on the same round | `SpellDrawHttpTests.Recording_twice_keeps_one_pending_draw` |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card draws in-app and clears the pending row | `SpellDrawHttpTests.Drawing_lands_a_card_in_an_empty_hand_logs_it_and_clears_the_pending_draw` |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card forces the swap on nat1 when the player already holds a card (#267) | `SpellDrawHttpTests.A_nat_1_with_a_card_in_hand_forces_the_swap` |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card rejects when there is no pending draw for the round | `SpellDrawHttpTests.Drawing_with_no_pending_draw_or_an_open_swap_decision_is_409` |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card_manual forces the swap on nat1 when the player already holds a card (#267) | `SpellDrawHttpTests.A_nat_1_with_a_card_in_hand_forces_the_swap` (the manual draw shares `Land`) |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card_manual draws the named card and clears the pending row | `SpellDrawHttpTests.A_manual_draw_claims_the_named_card` |
| `manual-spell-card-draw.test.ts` | draw_pending_spell_card_manual rejects a card with no in-deck instance (RFB06) and leaves the pending row intact | `SpellDrawHttpTests.A_manual_draw_of_a_card_not_in_the_deck_is_409_and_keeps_the_pending_draw` |
| `spell-cards.test.ts` | draw_spell_card gives a player holding nothing an immediate held card | `SpellDrawHttpTests.Drawing_lands_a_card_in_an_empty_hand_logs_it_and_clears_the_pending_draw` (`draw_spell_card` had no app caller and no endpoint) |
| `spell-cards.test.ts` | draw_spell_card parks a new draw as pending_swap when the player already holds a card | `SpellDrawHttpTests.A_nat_20_with_a_card_in_hand_parks_the_new_one_for_keep_or_swap` |
| `spell-cards.test.ts` | draw_spell_card forces the swap on nat1 when the player already holds a card (#267) | `SpellDrawHttpTests.A_nat_1_with_a_card_in_hand_forces_the_swap` |
| `draw-spell-card-as-forced-nat1.test.ts` | forces the swap on nat1 for the target player, same as the in-app path | `SpellDrawHttpTests.An_admin_draws_now_for_a_test_room_player`, `A_nat_1_with_a_card_in_hand_forces_the_swap` (the puppet draw shares `Land`) |
| `draw-spell-card-as-forced-nat1.test.ts` | still parks as pending_swap on nat20, unaffected by the nat1 forced path | `SpellDrawHttpTests.A_nat_20_with_a_card_in_hand_parks_the_new_one_for_keep_or_swap` (same) |
| `draw-hooks-and-participation.test.ts` | draw_spell_card_as: draws for the rolled-for player and rejects a round from another room | `SpellDrawHttpTests.An_admin_draws_now_for_a_test_room_player`. The room check is gone: the API takes no room id (`spell-draws-bridges.md`, *Known differences*) |
| `bench-nonworking-spell-cards.test.ts` | never draws a benched card across many draws | `DrawEndpoints.Claim` selects only `location = 'in_deck'`; `BENCHED_SPELL_CARDS` is empty, so the loop had no benched card left to miss. The location-constraint tests stay |
| `marked-for-brew.test.ts` | draw_spell_card_as (Test-room puppet): the crit's card lands in the caster's hand | `SpellDrawHttpTests.A_puppet_crit_for_a_marked_player_goes_to_the_marks_caster` |
| `stale-biscuit.test.ts` | draw_spell_card_as (Test-room puppet): the target's card lands in the caster's hand | `SpellDrawHttpTests.Drawing_for_a_player_under_stale_biscuit_lands_the_card_with_the_caster` (the puppet draw shares `Land`, so `_land_drawn_instance` fires the mark the same way) |

The two Proxy Roll crit-redirect rows logged against slice 4 at #552 (above) are covered by `SpellDrawHttpTests.A_proxied_nat_20_for_a_marked_player_is_the_casters_draw` and `A_proxied_nat_20_drawn_by_a_player_under_stale_biscuit_goes_to_the_caster`.

No later-slice test was deleted here.

## Retired at #557 (migration 0180)

Slice 5's SQL (casting, the Pending Spell Dice, the Revolt pick and the Courage Token spend) is gone, so tests that called it changed one of three ways:

- **Setup only:** a test that only cast a card, or named its target, to reach SQL that is still live now does it with `castCardAs` and `setCastTargetAs` (`tests/integration/setup.ts`). They write the rows the API's generic effect-row loop writes, as the service role and through the same bridges (`record_active_effect_if_persistent`, `_rr_finish_compelled_cast`, `attach_pre_roll_forced_reroll_casts`). So the active-effect projection, the ward-blocks-ward check, Brewmageddon's compelled bookkeeping and the close-time fan-out still run the real SQL. They do no rule checks and handle only generic cards, so a test of a by-name card or a refusal can't use them. Converted: `brewer-immunity`, `brewmageddon` (the step and forfeit tests), `carried-effects`, `earl-of-earl-grey`, `last-drip`, `liquid-courage`, `marked-for-brew`, `persistent-advantage`, `spell-active-effects` (negation and rebuild), `spell-cards` (the deferred-target test, for `get_my_pending_casts`), `spell-cards-table-wild` (Boil Over, Scalding Pour), `stale-biscuit`, `targeting-skip`, `tea-cosy`, `tea-party-revolt` (the stall and picker-read tests, with the pick seeded as the API writes it) and `ward-phase`.
- **Trimmed:** two tests kept their `get_dispellable_active_effects` half and lost the dispel: `carried-effects` ("Lesser Detox held on day 2 is offered a day-1 carried effect") and `liquid-courage` ("Greater Detox is offered an unspent token").
- **Slice 5 was the subject:** the test is deleted. Each one has the C# equivalent below. Where none existed, this PR added it to `SpellCastingTests`: Bes-Tea's copy and its block_copy ward, Spillage's floor, Kettle Crash, a CHOSEN_PLAYERS tick, a compound card, Wild Brew Surge branches 2 and 4, and Inscribed Saucer with no number. These files are gone: `calami-tea-dice-tick`, `declare-in-late`, `gamblers-infusion-cast`, `regression-net-working-cards`, `spell-cards-compound`, `spell-cast-action-errors` and `ward-transfer-interaction`.

### Slice-5 tests deleted here (44)

| TS file | Test | C# equivalent |
|---|---|---|
| `gamblers-infusion-cast.test.ts` | cast_spell_card copies the condition param onto the cast row | `SpellCastingTests.A_self_card_targets_the_caster_and_records_its_persistent_effect` (the generic loop copies each row's `effect_params`) |
| `yorkshire-terror.test.ts` | rejects casting Yorkshire Terror on yourself | `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (an OPPONENT card naming the caster) |
| `brewmageddon.test.ts` | refuses a compelled cast with a deferred target, and accepts one naming its target now | `SpellCastingTests.A_player_who_owes_a_compelled_cast_may_cast_while_the_round_is_closed_but_must_name_the_target` |
| `brewmageddon.test.ts` | a player who owes nothing still cannot cast while the round is closed | `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (`round_not_open_for_casting`), `SpellCastingHttpTests.Casting_refuses_a_closed_round_and_a_missing_one` |
| `calami-tea-dice-tick.test.ts` | rejects more chosen players than the card's max_targets | `SpellCastingTests.A_chosen_player_die_rolls_at_cast_time_for_each_pick` (three picks over `max_targets` 2 is `invalid_cast_target`) |
| `chosen-pair-roll-transform.test.ts` | Stir the Pot rejects choosing the caster, and rejects not-exactly-two | `SpellCastingTests.Stir_the_Pot_swaps_two_other_players_and_never_the_caster` |
| `declare-in-late.test.ts` | lets a still-deferred opponent-targeted cast target a newly Late-Declared player | `SpellCastingTests.Naming_a_target_refuses_with_its_codes` (the target check reads the round's participants when the target is named), `DeclarationHttpTests.Late_declare_works_on_a_closed_round_nobody_has_rolled_in` |
| `declare-in-late.test.ts` | leaves an already-targeted cast unaffected by a later Late Declare | `SpellCastingTests.Naming_a_target_refuses_with_its_codes` (`cast_not_awaiting_target`); a late declare writes only `round_participants` |
| `effect-invocation.test.ts` | names an in_deck non-Epic Action card, resolves it, and does not move the instance | `SpellCastingTests.Genie_resolves_the_named_card_and_tags_every_row_with_it`, `SpellCastingHttpTests.Genie_tags_its_rows_with_the_card_it_invoked` |
| `effect-invocation.test.ts` | two Genies naming the same card both resolve; the named instance never moves | `SpellCastingTests.Genie_resolves_the_named_card_and_tags_every_row_with_it` (the named instance is only read, never written) |
| `effect-invocation.test.ts` | rejects a name whose sole edition instance is not in_deck (RFB50) | `SpellCastingTests.Genie_refuses_what_it_cannot_invoke` |
| `effect-invocation.test.ts` | rejects naming an Epic card / Genie itself (RFB50) | `SpellCastingTests.Genie_refuses_what_it_cannot_invoke` |
| `tea-heist.test.ts` | cast_spell_card rejects a Tea Heist on a target holding no card (RFB53) or with no target (RFB46) | `SpellCastingTests.Tea_Heist_pins_the_victims_held_card_and_refuses_an_empty_hand` |
| `tea-heist.test.ts` | never pins a pending_swap card -- only the victim's held one | `SpellCastingTests.Tea_Heist_pins_the_victims_held_card_and_refuses_an_empty_hand` (the pin reads `location = 'held'` only) |
| `round-scoped-modifier-cards.test.ts` | Bes-Tea emits one round-scoped set_modifier on the caster snapshotting the target's modifier | `SpellCastingTests.Bes_Tea_copies_the_targets_modifier_onto_the_caster_for_the_round_and_needs_another_target` (added here) |
| `round-scoped-modifier-cards.test.ts` | Spillage floors toward negative infinity for a negative target modifier | `SpellCastingTests.Spillage_moves_half_the_targets_modifier_flooring_toward_negative_infinity` (added here) |
| `round-scoped-modifier-cards.test.ts` | rejects a Bes-Tea cast with no target and does not consume the card | `SpellCastingTests.Bes_Tea_copies_the_targets_modifier_onto_the_caster_for_the_round_and_needs_another_target`; a refusal writes nothing (`SpellCastingHttpTests.Steaming_Mug_Bond_needs_an_explicit_target_and_a_refusal_keeps_the_card`) |
| `round-scoped-modifier-cards.test.ts` | rejects casting Bes-Tea on yourself | `SpellCastingTests.Bes_Tea_copies_the_targets_modifier_onto_the_caster_for_the_round_and_needs_another_target` |
| `spell-cards-table-wild.test.ts` | Calami-Tea (CHOSEN_PLAYERS) resolves immediately at cast time, not deferred to close_round | `SpellCastingTests.A_chosen_player_tick_writes_one_anchor_per_pick_at_cast_time_without_rolling` (added here) |
| `spell-cards-table-wild.test.ts` | Calami-Tea rejects more chosen players than the card's max_targets | `SpellCastingTests.A_chosen_player_tick_writes_one_anchor_per_pick_at_cast_time_without_rolling` (added here), `A_chosen_player_die_rolls_at_cast_time_for_each_pick` |
| `spell-cards-table-wild.test.ts` | Wild Brew Surge (WILD) rolls a d6 and dispatches to a structurally-consistent outcome | `SpellCastingTests.Wild_Brew_Surge_branch_1_resets_every_modifier_in_the_room`, `…branch_3…`, `…branch_5…`, `…branch_6…`, `…branch_2_arms_three_for_the_caster_and_branch_4_a_table_reroll_placeholder` (added here), `SpellCastingHttpTests.Wild_Brew_Surge_logs_its_d6_branch` |
| `spell-cards-table-wild.test.ts` | Inscribed Saucer (declared_number_tea_maker) records its number as a duration-1 sentinel (#310) | `SpellCastingTests.A_declared_number_card_writes_a_one_round_sentinel_effect`, `SpellCastingHttpTests.A_declared_number_writes_its_one_round_sentinel` |
| `spell-cards-table-wild.test.ts` | cast_spell_card rejects a declared_number_tea_maker card cast without a number | `SpellCastingTests.A_declared_number_card_writes_a_one_round_sentinel_effect` (no number is `invalid_declared_number`, added here) |
| `spell-cards-table-wild.test.ts` | Kettle Crash (TABLE/reset_persistent_modifier) zeroes every room modifier at cast time (#285) | `SpellCastingTests.Kettle_Crash_zeroes_every_room_modifier_at_cast_time_and_logs_one_table_row` (added here) |
| `spell-cards.test.ts` | casting a self-targeted flat-modifier card composes into roundModifierEffects and discards the card | `SpellCastingTests.A_self_card_targets_the_caster_and_records_its_persistent_effect`, `An_opponent_card_with_a_target_spends_the_card_and_emits_one_target_row` (the card goes back to the deck) |
| `spell-cards.test.ts` | rejects casting a Reaction card pre-roll | `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (`not_an_action_card`) |
| `spell-cards.test.ts` | rejects casting when the caller is not a participant in the round (issue #244) | `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (`not_round_participant`) |
| `spell-cards.test.ts` | rejects casting once the round has closed (RFB03) | `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (`round_not_open_for_casting`), `SpellCastingHttpTests.Casting_refuses_a_closed_round_and_a_missing_one` |
| `spell-cards-compound.test.ts` | Cold Tea applies both the opponent's -3 penalty and the caster's 1d4 bonus | `SpellCastingTests.A_compound_card_emits_one_row_per_effect_in_order_and_leaves_the_caster_die_pending` (added here), `SpellDiceTests.Rolling_a_pending_die_records_the_raw_total_and_returns_it` |
| `spell-cards-compound.test.ts` | Slipped Spoon applies both the opponent's disadvantage and the caster's 1d4 bonus | same two tests (one row per effect row; the caster's die is rolled through the Pending Spell Die) |
| `carried-effects.test.ts` | Lesser Detox cast on day 2 lists and ends a day-1 carried effect, for every later room (the dispel half; the picker half stays as "Lesser Detox held on day 2 is offered a day-1 carried effect") | `SpellCastingTests.A_dispel_spends_the_card_and_logs_which_effect_it_ended`, `ActiveEffectsTests.Dispel_ends_the_effect_from_the_dispelling_round_on_unless_undispellable_or_negated`, `Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only` |
| `liquid-courage.test.ts` | Greater Detox ends an unspent token; Lesser Detox can't (the dispel half; the picker half stays as "Greater Detox is offered an unspent token") | `SpellCastingTests.A_dispel_refuses_with_its_codes` (a tier the card cannot end), `A_dispel_spends_the_card_and_logs_which_effect_it_ended`, `SpellCastingHttpTests.Greater_Detox_ends_a_rare_effect_and_logs_the_dispel` |
| `regression-net-working-cards.test.ts` | Lesser Detox ends a common-tier active effect and logs a dispel cast; rejects a rare-tier one | `SpellCastingTests.A_dispel_spends_the_card_and_logs_which_effect_it_ended`, `A_dispel_refuses_with_its_codes` |
| `regression-net-working-cards.test.ts` | Greater Detox ends a rare-tier active effect and logs a dispel cast; rejects a common-tier one | `SpellCastingHttpTests.Greater_Detox_ends_a_rare_effect_and_logs_the_dispel`, `SpellCastingTests.A_dispel_refuses_with_its_codes` (Greater Detox on a common effect) |
| `regression-net-working-cards.test.ts` | Wild Brew Surge dispatches every one of its six d6 branches to a consistent outcome | `SpellCastingTests.Wild_Brew_Surge_branch_1_resets_every_modifier_in_the_room`, `…branch_3_swaps_with_a_random_other_player_as_a_transfer_pair`, `…branch_5_swaps_the_highest_and_lowest_participant`, `…branch_6_defers_the_tea_maker_choice_and_returns_the_override`, `…branch_2_arms_three_for_the_caster_and_branch_4_a_table_reroll_placeholder` (added here), `SpellCastingHttpTests.Wild_Brew_Surge_logs_its_d6_branch` |
| `spell-active-effects.test.ts` | Lesser Detox ends a Common-tier active effect early, but is rejected against a Rare one | `SpellCastingTests.A_dispel_spends_the_card_and_logs_which_effect_it_ended`, `A_dispel_refuses_with_its_codes`. The `get_dispellable_active_effects` picker read stays covered by `brewer-immunity`, `tea-cosy`, `carried-effects` and `liquid-courage` |
| `spell-active-effects.test.ts` | Greater Detox (issue #70) ends a Rare-tier active effect early, but is rejected against a Common one | `SpellCastingHttpTests.Greater_Detox_ends_a_rare_effect_and_logs_the_dispel`, `SpellCastingTests.A_dispel_refuses_with_its_codes` |
| `tea-party-revolt.test.ts` | only the lowest roller can record the pick; anyone else is rejected | `SpellDiceTests.The_lowest_roller_picks_and_the_pick_fills_every_outstanding_Revolt`, `The_pick_refuses_with_the_SQL_order_of_checks` |
| `tea-party-revolt.test.ts` | a tie for lowest goes to the tied roller with the smallest player id | `SpellDiceTests.A_tied_lowest_roll_goes_to_the_smallest_player_id` |
| `tea-party-revolt.test.ts` | can't pick before layer 0 is fully rolled | `SpellDiceHttpTests.The_pick_waits_for_every_roll_and_a_closed_round`, `SpellDiceTests.The_pick_refuses_with_the_SQL_order_of_checks` |
| `tea-party-revolt.test.ts` | the pick must name a participant of the round | `SpellDiceTests.The_pick_refuses_with_the_SQL_order_of_checks` |
| `tea-party-revolt.test.ts` | the pick can't name a participant who was excluded | `SpellDiceTests.An_excluded_player_neither_holds_up_the_pick_nor_can_be_picked` |
| `ward-transfer-interaction.test.ts` | Bes-Tea against a negated / dispelled block_copy ward copies normally (issue #464), both cases | `SpellCastingTests.A_live_block_copy_ward_blocks_Bes_Tea_and_a_countered_one_does_not` (added here); a dispelled ward is not live: `ActiveEffectsTests.Dispel_ends_the_effect_from_the_dispelling_round_on_unless_undispellable_or_negated`, which the gate reads through `ActiveEffects.AsOf` |
| `spell-cast-action-errors.test.ts` | castSpellCardAction returns a typed error, rather than throwing, for a non-stale-round precondition failure | `spellCasts.test.ts` "a refused cast's message" (the action shows the API's `detail`, prefix stripped), `SpellCastingTests.The_entry_checks_refuse_with_their_codes` (no chosen player is `invalid_cast_target`). The action now calls the API only, which a local integration run has no server for |

No later-slice test was deleted here. The Six Sugars Reaction test in `spell-cards-reaction-modifiers` went at #560 (above).


## Retired at #662 (migration 0184)

The Filler slice's SQL is gone: `submit_order`, `get_acting_as`, `submit_brew_rating`, `withdraw_brew_rating`, `rate_spell_card`, `withdraw_spell_card_rating`, `log_modifier_adjustment`, `delete_modifier_adjustment`, `admin_delete_modifier_adjustment` and `get_modifier_breakdown`. The `port_flags` table stays one more release as a race guard (#664 drops it). The drop set came from a reachability check over the latest body of every live function (comments and string literals stripped), rooted at the remaining TS `.rpc` calls, C# string literals (each hit checked by hand: they call 20 SQL functions plus the `rfb_broadcast` wrapper, and none names a dropped function), triggers, policies, views and cron jobs (there are none). No other function calls any of the ten. Their callees stay reachable, so no helper goes: `current_player_id` (the Acting As bridge), `player_has_eligible_spell_cast` (called by `get_player_spell_collection`, which `spellCards.ts` still calls) and `_rr_spell_modifier_delta` (called by the C# Round Deletion bridge `_rr_recompute_modifier_cache`). The rest of `db/sql` is #664's.

Tests changed three ways:

- **Setup only:** the RLS and collection tests kept their point and now seed the row the API writes, as the service role. `brew-ratings.test.ts` keeps its RLS test. `spell-card-ratings.test.ts` keeps its RLS test and the three `get_player_spell_collection` tests. `usual-order-menu.test.ts` keeps its `usual_drinks` and `round_menu` tests.
- **The Filler slice was the subject:** the test is deleted. Each one has the C# equivalent below. Where none existed, this PR added it: `ModifierAdjustmentsHttpTests.A_negative_delta_lowers_the_modifier` and the `ModifierAdjustmentReadsHttpTests` breakdown tests. These files are gone: `admin-delete-modifier-adjustment`, `brew-rating-wrappers`, `modifier-adjustments` and `modifier-breakdown`.
- **C#:** `ActingAsHttpTests` is now `ApiAuthHttpTests`. Its JWT cases probe `GET /rooms/{roomId}/modifier-adjustments`, its spoofed-header case moved to `PUT /acting-as`, and the two `GET /acting-as` cases went with the endpoint, as did `No_order_reads_as_null` with `GET /rounds/{roundId}/order`. `RfbApiRoleTests.The_port_flags_table_outlives_the_Filler_drop` pins the race guard, and `The_SQL_functions_the_API_replaced_are_gone` lists the ten.

### Filler tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `admin-delete-modifier-adjustment.test.ts` | rejects a non-admin caller (RFB19) | `ModifierAdjustmentsHttpTests.Admin_delete_errors_RFB19_RFB20_RFB21` |
| `admin-delete-modifier-adjustment.test.ts` | rejects a blank reason (RFB20) | `ModifierAdjustmentsHttpTests.Admin_delete_errors_RFB19_RFB20_RFB21` |
| `admin-delete-modifier-adjustment.test.ts` | rejects an adjustment that doesn't exist (RFB21) | `ModifierAdjustmentsHttpTests.Admin_delete_errors_RFB19_RFB20_RFB21` |
| `admin-delete-modifier-adjustment.test.ts` | deletes an adjustment logged by someone else, well outside the 5 minute undo window, reverses the bump, and logs an audit row | `ModifierAdjustmentsHttpTests.Admin_delete_ignores_actor_age_and_recency_and_writes_the_audit_row` |
| `brew-rating-wrappers.test.ts` | submits a rating and stores the score | `RatingsHttpTests.Submit_then_resubmit_overwrites_one_row` |
| `brew-rating-wrappers.test.ts` | withdraws a rating so no rating remains | `RatingsHttpTests.Withdraw_removes_only_own_rating_and_is_a_noop_when_absent` |
| `brew-rating-wrappers.test.ts` | rejects an out-of-range score, surfaced as a thrown error | `RatingsHttpTests.Score_out_of_range_is_RFB22` |
| `brew-ratings.test.ts` | submits a rating for a non-brewer participant of a resolved round | `RatingsHttpTests.Submit_then_resubmit_overwrites_one_row` |
| `brew-ratings.test.ts` | edits the same row on a second submit for the same round (upsert, no duplicate) | `RatingsHttpTests.Submit_then_resubmit_overwrites_one_row` |
| `brew-ratings.test.ts` | rejects the brewer rating themself (RFB25) | `RatingsHttpTests.Non_participant_is_RFB24_and_brewer_is_RFB25` |
| `brew-ratings.test.ts` | rejects a non-participant (RFB24) | `RatingsHttpTests.Non_participant_is_RFB24_and_brewer_is_RFB25` |
| `brew-ratings.test.ts` | rejects a score outside 1-5 (RFB22) | `RatingsHttpTests.Score_out_of_range_is_RFB22` |
| `brew-ratings.test.ts` | rejects a round that does not exist or is not resolved (RFB23) | `RatingsHttpTests.Unknown_or_unresolved_round_is_RFB23` |
| `brew-ratings.test.ts` | rejects rating a round that isn't the caller's most-recent non-brewer round (RFB26) | `RatingsHttpTests.Newer_own_non_brewer_round_elsewhere_is_RFB26` |
| `brew-ratings.test.ts` | rejects submit once a newer round in the same room has resolved (RFB27, window closed) | `RatingsHttpTests.Newer_resolved_round_in_same_room_closes_the_window_RFB27` |
| `brew-ratings.test.ts` | withdraws the caller's own rating, deleting the row | `RatingsHttpTests.Withdraw_removes_only_own_rating_and_is_a_noop_when_absent` |
| `brew-ratings.test.ts` | is a no-op to withdraw a rating that was never submitted | `RatingsHttpTests.Withdraw_removes_only_own_rating_and_is_a_noop_when_absent` |
| `brew-ratings.test.ts` | rejects withdraw once the rating window has closed (RFB27) | `RatingsHttpTests.Withdraw_after_window_closed_is_RFB27_and_unknown_round_RFB23` |
| `modifier-adjustments.test.ts` | applies the delta to the target's live modifier and logs a row | `ModifierAdjustmentsHttpTests.Log_inserts_a_trimmed_row_and_bumps_the_modifier` |
| `modifier-adjustments.test.ts` | supports negative deltas | `ModifierAdjustmentsHttpTests.A_negative_delta_lowers_the_modifier` (added here) |
| `modifier-adjustments.test.ts` | rejects a zero delta (RFB10) | `ModifierAdjustmentsHttpTests.Zero_delta_is_RFB10_and_blank_reason_is_RFB11_and_nothing_is_written` |
| `modifier-adjustments.test.ts` | rejects a blank reason (RFB11) | `ModifierAdjustmentsHttpTests.Zero_delta_is_RFB10_and_blank_reason_is_RFB11_and_nothing_is_written` |
| `modifier-adjustments.test.ts` | rejects a target not present in the caller's today's room (RFB12) | `ModifierAdjustmentsHttpTests.Target_outside_todays_room_is_RFB12` |
| `modifier-adjustments.test.ts` | records the actor as the caller's own identity, never a client value | `ModifierAdjustmentsHttpTests.Log_inserts_a_trimmed_row_and_bumps_the_modifier` (the actor is the token's player; the request has no actor field), `ApiAuthHttpTests.The_caller_is_never_client_supplied` |
| `modifier-adjustments.test.ts` | lets the actor undo their own most-recent adjustment within the window, reversing the modifier | `ModifierAdjustmentsHttpTests.Undo_reverses_the_bump_and_deletes_the_row` |
| `modifier-adjustments.test.ts` | rejects undo by a different player than the actor (RFB13) | `ModifierAdjustmentsHttpTests.Undo_by_non_actor_is_RFB13_and_unknown_id_is_not_found` |
| `modifier-adjustments.test.ts` | rejects undo of an entry that is not the actor's most-recent (RFB14) | `ModifierAdjustmentsHttpTests.Only_the_most_recent_can_be_undone_RFB14` |
| `modifier-adjustments.test.ts` | rejects undo once more than 5 minutes have elapsed (RFB15) | `ModifierAdjustmentsHttpTests.Undo_after_five_minutes_is_RFB15` |
| `modifier-breakdown.test.ts` | returns zero for both sums when a player has no history of either kind | `ModifierAdjustmentReadsHttpTests.A_player_with_nothing_breaks_down_to_zeros` (added here) |
| `modifier-breakdown.test.ts` | sums resolved-round applied gain as brewer, in that room | `ModifierAdjustmentReadsHttpTests.The_breakdown_sums_applied_brewer_gain_adjustments_and_live_spell_deltas_for_one_room` (added here) |
| `modifier-breakdown.test.ts` | sums modifier_adjustments.delta, in that room | the same |
| `modifier-breakdown.test.ts` | sums both kinds together when both exist | the same |
| `modifier-breakdown.test.ts` | scopes sums to the given room, excluding other rooms' history | the same (it seeds a second room with gain and an adjustment) |
| `modifier-breakdown.test.ts` | sums persistent_modifier_transfer / spend deltas into spell_effects | the same (a transfer, a spend, a negated cast and an old-generation cast; it also checks the sum against `_rr_spell_modifier_delta`) |
| `spell-card-ratings.test.ts` | rates a card the caller has a non-negated cast of, in a resolved non-test round | `RatingsHttpTests.Spell_card_rate_upserts_and_reads_back` |
| `spell-card-ratings.test.ts` | edits the same row on a second rate for the same card (upsert, no duplicate) | `RatingsHttpTests.Spell_card_rate_upserts_and_reads_back` |
| `spell-card-ratings.test.ts` | withdraws the caller's own rating, hard-deleting the row | `RatingsHttpTests.Spell_card_withdraw_needs_no_eligibility_and_is_own_only` |
| `spell-card-ratings.test.ts` | is a no-op to withdraw a rating that was never submitted | `RatingsHttpTests.Spell_card_withdraw_needs_no_eligibility_and_is_own_only` |
| `spell-card-ratings.test.ts` | rejects a score outside 1-5 (RFB41) | `RatingsHttpTests.Spell_card_errors_RFB41_42_43` |
| `spell-card-ratings.test.ts` | rejects a card that does not exist (RFB42) | `RatingsHttpTests.Spell_card_errors_RFB41_42_43` |
| `spell-card-ratings.test.ts` | rejects rating a card the caller has never cast (RFB43) | `RatingsHttpTests.Spell_card_errors_RFB41_42_43` |
| `spell-card-ratings.test.ts` | rejects rating a card only cast in a negated cast (RFB43) | `RatingsHttpTests.Negated_test_room_and_unresolved_casts_are_not_eligible` |
| `spell-card-ratings.test.ts` | rejects rating a card only cast in an unresolved round (RFB43) | `RatingsHttpTests.Negated_test_room_and_unresolved_casts_are_not_eligible` |
| `spell-card-ratings.test.ts` | rejects rating a card only cast in a test room (RFB43) | `RatingsHttpTests.Negated_test_room_and_unresolved_casts_are_not_eligible` |
| `usual-order-menu.test.ts` | submits an Order for the caller in an open round they started | `OrderHttpTests.Places_and_changes_one_order` |
| `usual-order-menu.test.ts` | upserts on re-pick instead of creating a second row | `OrderHttpTests.Places_and_changes_one_order` |
| `usual-order-menu.test.ts` | succeeds even when the caller has no matching Usual set | `OrderHttpTests.Places_and_changes_one_order` (it sets no Usual) |
| `usual-order-menu.test.ts` | rejects a drink_type other than tea/coffee (RFB28) | `OrderHttpTests.Invalid_drink_is_RFB28_400` |
| `usual-order-menu.test.ts` | rejects a round that does not exist (RFB29) | `OrderHttpTests.Missing_or_cancelled_round_is_RFB29` |
| `usual-order-menu.test.ts` | rejects a cancelled round (RFB29) | `OrderHttpTests.Missing_or_cancelled_round_is_RFB29` |
| `usual-order-menu.test.ts` | stays open through a round's own resolution | `OrderHttpTests.Window_stays_open_after_resolve_until_a_later_round_resolves` |
| `usual-order-menu.test.ts` | closes once the room's next round resolves (RFB30, Order Window) | `OrderHttpTests.Window_stays_open_after_resolve_until_a_later_round_resolves` |

## Retired at #664 (migration 0185)

Migration `0185` (EF-scripted) drops twelve functions nothing reaches and the `port_flags` table. The drop set came from the same reachability check as #662: the latest body of every live function, built from the Supabase stubs plus every migration in a throwaway `postgres:17`, with comments and string literals stripped. Roots: C# string literals (each hit checked by hand; the C# names 30 functions, counting the generic `Bridge` writes, `current_player_id` and `rfb_broadcast`, and every other hit is a comment), TS `.rpc` calls in the app (none since #663), the two triggers, the RLS policies (`current_player_id` only), the views (none call a function), the two Auth hooks and cron jobs (none). 60 of the 72 live functions are reachable. The twelve that are not:

| Function | Last caller |
|---|---|
| `round_has_any_rolls`, `get_todays_modifiers`, `get_current_layer_roller_ids`, `get_player_spell_collection`, `get_in_deck_spell_cards` | TS `.rpc`, moved to C# at #663 |
| `player_has_eligible_spell_cast` | `get_player_spell_collection` |
| `get_round_layer_history` | none (dead since the round-history reads moved to C#) |
| `_rr_effect_rounds_elapsed`, `get_pending_spell_draw`, `get_tea_maker_override`, `rebuild_active_effects_projection`, `round_layer_zero_reaction_window_exists` | none (the 6 known dead, with the one above) |

`port_flags` was the Filler race guard (`0184`). No app build since #662 reads it, and neither does C#. The `PortFlag` entity and its `NULLS NOT DISTINCT` correction went from the EF model, so the migration carries EF's own `DropTable`. `RfbApiRoleTests.The_port_flags_table_is_gone` replaces the race-guard check, and the five per-slice row checks (`ReactionCastHttpTests`, `ReactionWindowHttpTests`, `SpellCastingHttpTests`, `SpellDiceHttpTests`, `StallCheckHttpTests.The_retired_flag_no_longer_gates_the_view`) are deleted: there is no table to hold a row. `The_SQL_functions_the_API_replaced_are_gone` lists the twelve.

### TS tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `manual-spell-card-draw.test.ts` | reads back a recorded pending draw | `SpellDrawHttpTests.Recording_a_crit_leaves_a_pending_draw_for_the_roller_and_announces_it` (the room view's `pending_spell_draw` is the app's read) |
| `spell-player-collection.test.ts` | a fresh player's own collection has every catalog card undiscovered | `SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players` |
| `spell-player-collection.test.ts` | a drawn card's row flips to populated fields and draw_count increments on repeat draws | `SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players` (two draws, `drawCount` 2) |
| `spell-player-collection.test.ts` | a Test Player's id returns an all-undiscovered collection even with recorded draws | `SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players` |
| `spell-player-collection.test.ts` | any authenticated player can call this for any other player's id | `SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players` (a viewer reads the owner's) |
| `spell-card-ratings.test.ts` | get_player_spell_collection returns my_rating and is_cast_eligible per card | `SpellCardReadsHttpTests.Rating_and_eligibility_are_the_viewers_own` |
| `spell-card-ratings.test.ts` | get_player_spell_collection never exposes another player's rating or cast-eligibility | `SpellCardReadsHttpTests.Rating_and_eligibility_are_the_viewers_own` |
| `spell-card-ratings.test.ts` | a rating survives deletion of the round its qualifying cast belonged to; eligibility flips off | `SpellCardReadsHttpTests.A_rating_outlives_its_casts_round_but_eligibility_goes` (added here) |
| `spell-active-effects.test.ts` | rebuild_active_effects_projection reproduces the incremental projection (#310) | none: the function had no caller. C# derives liveness from the cast log (`ActiveEffects`) and never rebuilds the projection |

### Bridges ported at #664 (migration 0186)

The same PR ports three of the four named bridges to C#: `open_reaction_window` (`AdvanceRound` writes `OpenReactionWindow`, then closes the window on the reloaded snapshot when `ReactionWindows.EligibleCount` is 0), `_rr_finish_compelled_cast` (`LayerReadiness.FinishCompelledCast`) and Round Deletion's `_rr_recompute_modifier_cache` call (`ModAdjReads.Sums`). Naming a deferred target attaches through `AttachPreRollForcedRerolls`. Rerunning the reachability check with the new C# roots leaves eight functions unreachable, and `0186` drops them: `open_reaction_window`, `attach_pre_roll_forced_reroll_casts`, `attach_pre_roll_roll_pair_transform_casts`, `close_reaction_window`, `count_eligible_reaction_holders`, `_is_reaction_source`, `holds_usable_reaction_card` and `_rr_finish_compelled_cast`. `_rr_recompute_modifier_cache` stays for `_rr_scrap_round`, and `rfb_api` loses its grant. `_lock_next_draw_mark` stays a bridge: the SQL `_land_drawn_instance` still calls it, so it goes with that port.

`castCardAs` and `setCastTargetAs` (`tests/integration/setup.ts`) now do the compelled bookkeeping and the pre-roll attach as the API does, through `_compelled_outstanding` and `_fan_out_table_placeholder_casts` plus plain updates.

| TS file | Test | C# equivalent |
|---|---|---|
| `liquid-courage.test.ts` | a token is not a Reaction Source in a tie-break window | `ReactionWindowsTests.An_unspent_Courage_Token_counts_only_at_Layer_0_with_a_Layer_0_roll` |

## Retired at #665 (migration 0187)

The previous PR ported `current_player_id` and the room view's 15 SQL reads to C#: `Caller.PlayerId` (the JWT's `user_metadata.sub`, else `sub`) and `StoreSession.CurrentPlayerId` (Acting As, Test Room only) replace the SQL actor, and `ViewerReadsBuilder` replaces the reads over the view's `RoundSnapshot`. `ActorResolverSqlParityTests` (48 cases) and `ViewerReadsSqlParityTests` (21 cases) compared each against the live SQL until the drop. They are deleted with it, and `ActorResolverTests` and `ViewerReadsTests` pin the same values.

Migration `0187` (EF-scripted) drops the ten RLS policies that called `current_player_id` (RLS stays enabled, so `anon` and `authenticated` are denied by default; grant revokes are #666), then 25 functions. The drop set is the same reachability check as #664, rooted at the C# string literals (the ten write bridges #672 ports, plus `rfb_broadcast`), the two triggers and the two Auth hooks. With the policies gone, the views and cron reach nothing. 27 of the 52 live functions stay reachable.

| Function | Last caller |
|---|---|
| `current_player_id` | the ten policies, and the reads below |
| `get_my_spell_cards`, `get_my_pending_spell_draw`, `get_room_active_effects`, `get_my_pending_spell_dice`, `get_dispellable_active_effects`, `get_heist_targets`, `get_my_pending_casts`, `get_my_compelled_cast`, `get_compelled_cast_step`, `get_reaction_stack`, `get_my_courage_tokens`, `get_expected_layer_roller_ids`, `get_tea_party_revolt_picker`, `get_layer_zero_window_closed_at`, `get_last_drip_preview` | `RoomViewLoader`'s bridge SQL, moved to C# at #665 |
| `get_held_card_effect` | `get_dispellable_active_effects` |
| `_brew_debt_due` | `get_expected_layer_roller_ids` |
| `_rr_roll_exemptions` | `get_expected_layer_roller_ids`, `_last_drip_target` |
| `_last_drip_target` | `get_last_drip_preview` |
| `_revolt_picker`, `_revolt_pick_outstanding` | `get_tea_party_revolt_picker` |
| `count_expected_layer_rollers` | `_revolt_picker` |
| `_revolt_outstanding_casts` | `_revolt_pick_outstanding` |
| `_unspent_courage_tokens` | `get_my_courage_tokens` |

`_compelled_outstanding`, `_rr_active_effects_as_of`, `_rr_brewmageddon_negated`, `_rr_cast_log_resolution`, `_rr_participated_rounds_elapsed` and `_rr_tier_default_dc` stay: the #672 write bridges still reach them. `RfbApiRoleTests.The_SQL_functions_the_API_replaced_are_gone` lists the 25, and `The_current_player_id_policies_are_gone_and_rls_stays_on` checks the policies.

`tests/integration/setup.ts` now resolves the acting player in TS (the same reads the C# makes) and ports `_brew_debt_due` for `closeRoundAs`. `liveCourageTokens` reads tokens through `_rr_active_effects_as_of`. Tests that read their tables as a player now read or write them as the service role.

### TS tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `brew-ratings.test.ts` | RLS: a rater can read back their own row; a different player (including the brewer) cannot | `RatingsHttpTests.Brew_rating_secrecy_the_brewer_and_others_never_see_a_score`, `RoomViewHttpTests.Ratings_are_rater_only_and_rateable_is_the_latest_non_brewer_round` |
| `spell-card-ratings.test.ts` | RLS: a rater reads back their own row; a different player cannot | `RatingsHttpTests.Spell_card_secrecy_other_players_see_null` |
| `manual-roll-and-settings.test.ts` | defaults a player's roll_input_mode to in_app_only when they have no settings row yet | `PlayerReadsHttpTests.Settings_are_null_until_set_then_read_back` |
| `manual-roll-and-settings.test.ts` | lets a player set and read back their own roll_input_mode preference | `PlayerReadsHttpTests.Settings_are_null_until_set_then_read_back` |
| `manual-roll-and-settings.test.ts` | rejects writing another player's roll_input_mode row | `PlayerReadsHttpTests.Settings_are_null_until_set_then_read_back` (the API writes only the caller's row) |
| `manual-roll-and-settings.test.ts` | hides a manual roll from other players until they've personally rolled, same as an in-app roll | `RoomViewHttpTests.Closed_round_hides_other_players_roll_values` |
| `usual-order-menu.test.ts` | upserts and reads back the caller's own Usual row directly under RLS | `PlayerReadsHttpTests.Usual_drinks_are_world_readable_and_written_only_to_the_callers_own_row` |
| `usual-order-menu.test.ts` | is world-readable: a different player can read the row, but not write it (RLS) | `PlayerReadsHttpTests.Usual_drinks_are_world_readable_and_written_only_to_the_callers_own_row` |
| `pending-spell-draw-gate.test.ts` | all 8 (null with no draw, null while open or closed, appears once resolved or cancelled, oldest first with a count of the rest, an open round's draw not counted, never another player's) | `ViewerReadsTests.Pending_draw_is_the_oldest_of_a_resolved_round_with_the_rest_counted` |
| `brewer-immunity.test.ts` | a dispellable immunity row (no undispellable marker) can still be offered to Detox | `ViewerReadsTests.Dispel_holder_sees_the_dispellable_tiers_but_never_an_undispellable_effect` |
| `carried-effects.test.ts` | Lesser Detox held on day 2 is offered a day-1 carried effect | `ViewerReadsTests.Dispel_holder_sees_the_dispellable_tiers_but_never_an_undispellable_effect` |
| `liquid-courage.test.ts` | Greater Detox is offered an unspent token | `ViewerReadsTests.Dispel_holder_sees_the_dispellable_tiers_but_never_an_undispellable_effect` |
| `carried-effects.test.ts` | the room badge reader lists a carried effect with Participation Clock rounds-left that reaches 0 as it stops being live | `ViewerReadsTests.Badges_carry_in_with_the_rounds_each_target_has_left` |
| `marked-for-brew.test.ts` | the roster badge counts down the target's participated rounds after the cast (issue #464) | `ViewerReadsTests.Badges_carry_in_with_the_rounds_each_target_has_left` |
| `spell-active-effects.test.ts` | roster badges (get_room_active_effects) show a positive-polarity badge for the caster's own Cloud of Cream | `ViewerReadsTests.Badges_carry_in_with_the_rounds_each_target_has_left`, `RoomViewProjector` polarity |
| `tea-heist.test.ts` | get_heist_targets lists only other participants holding a card, and only for the Tea Heist holder | `ViewerReadsTests.Heist_targets_are_the_other_players_holding_a_card` |
| `last-drip.test.ts` | get_last_drip_preview: names the substitute, and who was passed over, while the previous winner is currently exempt | `ViewerReadsTests.Last_drip_passes_over_the_absent_and_the_exempt` |
| `last-drip.test.ts` | get_last_drip_preview: names the previous winner plainly when they qualify | `ViewerReadsTests.Last_drip_passes_over_the_absent_and_the_exempt` |
| `last-drip.test.ts` | get_last_drip_preview: is null for a player not holding Last Drip | `ViewerReadsTests.Last_drip_passes_over_the_absent_and_the_exempt` |
| `tea-party-revolt.test.ts` | get_tea_party_revolt_picker names the lowest roller only once layer 0 is rolled | `ViewerReadsTests.Pending_casts_compulsions_and_the_revolt_picker`, `SpellDiceTests.The_lowest_roller_picks_and_the_pick_fills_every_outstanding_Revolt` |

- **Trimmed:** `liquid-courage` lost its badge assertion, `tea-cosy` its `get_dispellable_active_effects` assertion and `brew-rating-stats` its RLS lines. `spell-cards`, `brewmageddon` and `tea-party-revolt` read the tables directly where they called a dropped read.

## Retired at #672 (migration 0188)

The previous PR ported the last write bridges to C#:

| SQL | C# |
|---|---|
| `_rr_scrap_round`, `_rr_recompute_modifier_cache` | `ReplayScrap.Scrap`, `ReplayScrap.ModifierCache` |
| `_apply_crit_redirect` | `DrawRedirects.ApplyCritRedirect` |
| `_land_drawn_instance` | `DrawRedirects.LandDrawnInstance` |
| `_lock_next_draw_mark` | `DrawRedirects.LockNextDrawMark` |
| `record_active_effect_if_persistent` | `ActiveEffectPersistence.Record` |
| `_fan_out_table_placeholder_casts` | `ActiveEffectPersistence.FanOut` |
| `_fix_compelled_set` | `Compelled.FixSet` |
| `_forfeit_compelled_card`, `_forfeit_untargetable_compelled_reactions` | `Compelled.Forfeit`, `Compelled.ForfeitUntargetableReactions` |

`WriteBridgesSqlParityTests` (8 cases) cloned one seeded database, ran the SQL on one copy and the C# on the other, and compared every row the bridges write, until the drop. It goes with the SQL. `WriteBridgePortTests`, `DrawRedirectsDbTests` and the HTTP suites pin the same behaviour. `DrawRedirectsDbTests` gained the two Draw Redirect parity scenarios as outcome tests: a crit that fizzles or retries, and a landing that fizzles on a full hand or forces a swap.

Migration `0188` (EF-scripted) drops 22 functions. The drop set is the same reachability check as #665, run over the latest live bodies with comments and strings stripped. It is rooted at the C# string literals (only `rfb_broadcast` now), the `_park_test_copy_out_of_deck` trigger, the three Auth hooks, and every view, policy, constraint and column default. None of the 22 is reachable from those roots; each was reachable only from the bridges below.

| Function | Last caller |
|---|---|
| `_rr_scrap_round`, `_apply_crit_redirect`, `_land_drawn_instance`, `record_active_effect_if_persistent`, `_fix_compelled_set`, `_forfeit_untargetable_compelled_reactions` | the C# API, ported here |
| `_lock_next_draw_mark` | the C# API (admin allocation), `_land_drawn_instance` |
| `_fan_out_table_placeholder_casts` | the C# API (close, compelled casts) |
| `_forfeit_compelled_card` | the C# API (exclude, auto-pass, stall), `_fix_compelled_set`, `_forfeit_untargetable_compelled_reactions` |
| `_rr_recompute_modifier_cache`, `_rr_mark_replay_cast_scrapped` | `_rr_scrap_round` |
| `_rr_base_modifier`, `_rr_spell_modifier_delta` | `_rr_recompute_modifier_cache` |
| `_rr_free_hand_slot` | `_land_drawn_instance`, `_rr_scrap_round` |
| `_rr_active_effects_as_of` | `_apply_crit_redirect`, `_lock_next_draw_mark`, `_rr_scrap_round`, `record_active_effect_if_persistent`, `_compelled_card_has_legal_target` |
| `_rr_participated_rounds_elapsed` | `_rr_active_effects_as_of` |
| `_rr_ward_wards_ward` | `record_active_effect_if_persistent` |
| `_compelled_outstanding` | `_fix_compelled_set`, `_forfeit_compelled_card`, `_forfeit_untargetable_compelled_reactions` |
| `_compelled_card_has_legal_target` | `_fix_compelled_set`, `_forfeit_untargetable_compelled_reactions` |
| `_rr_brewmageddon_negated` | `_compelled_outstanding` |
| `_rr_cast_log_resolution` | `_rr_brewmageddon_negated` |
| `_rr_tier_default_dc` | `_rr_cast_log_resolution` |

Five functions are left in `public`, and none of them is a rules function: the Auth hooks (`check_whitelist_before_user_created`, `enforce_whitelist_on_access_token`, `upsert_player_from_auth_user`), the broadcast wrapper `rfb_broadcast`, and the `_park_test_copy_out_of_deck` trigger. `RfbApiRoleTests.No_rules_SQL_is_left` pins that set exactly. `The_SQL_functions_the_API_replaced_are_gone` lists the 22. The `Bridge` write record and `WritePersister.CallBridge` are gone too, because nothing writes through SQL any more.

A known difference from SQL: where SQL left the order unspecified, C# orders by player id (ordinal), then `seq`. That covers fan-out participants, placeholder casts, compelled-set entries, and the affected players in the cache recompute. The same rows are written, but their insertion order and `seq` may differ.

`tests/integration/setup.ts` no longer calls SQL rules:
- `closeRoundAs` only closes the round.
- `recordPendingDrawAs` records the drawer's own Pending Spell Draw.
- Landing a draw places the card in TS, without Stale Biscuit.
- `castCardAs` and `setCastTargetAs` write the cast rows only, with no projection and no Brewmageddon bookkeeping.
- `roundModifierEffects` reads only the round's own casts.
- `brewDebtDue` and `liveCourageTokens` are gone.

The corpus input fixtures' capture code (`captureRawInput`, which called `_rr_active_effects_as_of` as the oracle) is deleted. Its runner had already gone at #549, so the committed fixtures and `GoldenLivenessTests` keep the frozen oracle.

### TS tests deleted here

| TS file | Test | C# equivalent |
|---|---|---|
| `brewmageddon.test.ts` | keeps the Compelled Cast step open until every compelled Action cast is in | `AdvanceRoundScenarioTests.An_owed_compelled_action_cast_holds_the_layer`, `SpellCastingHttpTests.A_compelled_Action_cast_in_the_Compelled_Cast_step_counts_toward_Brewmageddon` |
| `brewmageddon.test.ts` | forfeits a compelled Action card with no legal target when the set is fixed | `WriteBridgePortTests.The_compelled_set_lists_each_non_excluded_holders_card_and_forfeits_what_has_no_target_in_turn`, `Closing_a_round_with_a_Brewmageddon_reloads_to_fix_the_set_on_what_the_close_wrote` |
| `brewmageddon.test.ts` | forfeits Stir the Pot in a two-player round, and the Compelled Cast step ends at once | `WriteBridgePortTests.Each_card_kind_has_its_own_legal_target_check` |
| `brewmageddon.test.ts` | forfeits Tea Heist only when no other participant holds a card to steal (#438) | `WriteBridgePortTests.The_compelled_set_lists_each_non_excluded_holders_card_and_forfeits_what_has_no_target_in_turn`, `Each_card_kind_has_its_own_legal_target_check` |
| `marked-for-brew.test.ts` | the cast projects an unbounded Draw Redirect mark on the target, beneficiary = caster | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists` |
| `marked-for-brew.test.ts` | hands the target's first crit draw in the window to the caster and spends the mark | `SpellDrawHttpTests.A_marked_rollers_crit_is_recorded_for_the_marks_caster`, `DrawRedirectsDbTests.A_crit_goes_to_the_marks_caster_once_fizzles_when_the_caster_has_a_draw_and_ignores_an_unresolved_mark` |
| `marked-for-brew.test.ts` | a retried crit call in the same layer draws once, for the caster | `DrawRedirectsDbTests.A_crit_goes_to_the_marks_caster_once_…`, `Two_crits_racing_for_one_Marked_for_Brew_mark_spend_it_once` |
| `marked-for-brew.test.ts` | never fires in the cast round itself | `DrawRedirectsDbTests.A_crit_goes_to_the_marks_caster_once_…` (the unresolved mark), `ActiveEffectsTests.Participated_rounds_after_cast_counts_from_the_next_round_and_is_live_in_the_cast_round` |
| `marked-for-brew.test.ts` | counts only rounds the target took part in, including rounds they didn't roll in | `ActiveEffectsTests.Duration_runs_on_the_targets_participation_not_the_room`, `Clock_counts_the_source_round_inclusive_and_the_as_of_round_exclusive_and_only_resolved` |
| `marked-for-brew.test.ts` | expires silently after the target's 5th round of taking part | `ActiveEffectsTests.Participated_rounds_after_cast_counts_from_the_next_round_and_is_live_in_the_cast_round` |
| `marked-for-brew.test.ts` | fires the oldest live mark first; a later mark waits for the next crit | `DrawRedirectsDbTests.A_draw_waiting_on_a_mark_another_draw_spends_takes_the_next_live_mark` (the same oldest-first read) |
| `marked-for-brew.test.ts` | fizzles when the caster already has a pending draw that round: the mark is spent, the target keeps their draw | `DrawRedirectsDbTests.A_crit_goes_to_the_marks_caster_once_…`, `Two_crits_racing_for_one_Marked_for_Brew_mark_spend_it_once` |
| `marked-for-brew.test.ts` | a countered cast leaves no mark | `ActiveEffectsTests.Negated_source_cast_is_not_live` |
| `stale-biscuit.test.ts` | the cast projects an unbounded next_draw mark on the target, beneficiary = caster | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists` |
| `stale-biscuit.test.ts` | in-app draw: the target's drawn card lands in the caster's hand and the mark is spent | `SpellDrawHttpTests.Drawing_for_a_player_under_stale_biscuit_lands_the_card_with_the_caster`, `DrawRedirectsDbTests.A_landed_card_follows_a_stale_biscuit_mark_fizzles_on_a_full_hand_and_otherwise_lands_with_the_drawer` |
| `stale-biscuit.test.ts` | manual draw: the card the target names goes to the caster | `DrawRedirectsDbTests.A_landed_card_follows_…` (the landing is shared by every draw), `SpellDrawHttpTests.A_manual_draw_claims_the_named_card` |
| `stale-biscuit.test.ts` | a caster already holding a card gets the redirected card as a keep-or-swap choice | `DrawRedirectsDbTests.A_landed_card_follows_…` (the free-slot rule) |
| `stale-biscuit.test.ts` | a redirected nat 1 is no forced swap: the target keeps their card, the caster gets a keep-or-swap | `DrawRedirectsDbTests.A_landed_card_follows_…` |
| `stale-biscuit.test.ts` | fizzles when the caster's hand is full (held + keep-or-swap): the mark is spent, the target keeps the card | `DrawRedirectsDbTests.A_landed_card_follows_…` |
| `stale-biscuit.test.ts` | fires the oldest live mark first; a later mark waits for the next draw | `DrawRedirectsDbTests.A_draw_waiting_on_a_mark_another_draw_spends_takes_the_next_live_mark` |
| `stale-biscuit.test.ts` | does not fire before its cast round resolves | `DrawRedirectsDbTests.A_landed_card_follows_…` (the unresolved mark) |
| `stale-biscuit.test.ts` | a countered cast leaves no mark | `ActiveEffectsTests.Negated_source_cast_is_not_live` |
| `stale-biscuit.test.ts` | one crit fires both marks: Marked for Brew hands the draw to A, A's Stale Biscuit sends the card to B | `SpellDrawHttpTests.A_puppet_crit_for_a_marked_player_goes_to_the_marks_caster` with `A_proxied_nat_20_drawn_by_a_player_under_stale_biscuit_goes_to_the_caster` (each hop), `TestCopyHttpTests.Stale_Biscuit_warns_then_sends_a_copy_to_a_test_marker_and_spends_the_mark` |
| `carried-effects.test.ts` | an effect cast on day 1 applies on the target's day-2 rounds and expires after the right number of participated rounds | `ActiveEffectsTests.Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only`, `Duration_runs_on_the_targets_participation_not_the_room` |
| `carried-effects.test.ts` | a target who sits out rounds does not burn duration | `ActiveEffectsTests.Duration_runs_on_the_targets_participation_not_the_room` |
| `carried-effects.test.ts` | a joined-but-unrolled round counts on the clock | `ActiveEffectsTests.Clock_counts_the_source_round_inclusive_and_the_as_of_round_exclusive_and_only_resolved` |
| `carried-effects.test.ts` | a no-duration effect is not live in the next day's room | `ActiveEffectsTests.Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only` |
| `carried-effects.test.ts` | a later room's effect never leaks into an earlier as-of round | `ActiveEffectsTests.Carried_effect_never_leaks_back_to_an_earlier_room_or_across_test_kind` |
| `carried-effects.test.ts` | does not carry between a Test Room and a real room | `ActiveEffectsTests.Carried_effect_never_leaks_back_to_an_earlier_room_or_across_test_kind` |
| `carried-effects.test.ts` | Marked for Brew and the Courage Token carry on their participated-rounds windows | `ActiveEffectsTests.Participated_rounds_after_cast_counts_from_the_next_round_and_is_live_in_the_cast_round`, `Participated_rounds_from_cast_counts_the_cast_round_once_resolved` |
| `carried-effects.test.ts` | a rest-of-day effect (no round count) stays in its day's room | `ActiveEffectsTests.Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only` |
| `carried-effects.test.ts` | a Courage Token gifted on day 1 is unspent on day 2, a spend hides it, and removing the spend row (what a replay scrap does) restores it | `ActiveEffectsTests.Spent_courage_token_is_bounded_by_the_as_of_round`, `WriteBridgePortTests.Replay_scrap_writes_in_SQLs_order_keeps_a_negative_roll_ward_holders_roll_and_recomputes_the_cache` |
| `carried-effects.test.ts` | a duration ward gates in the target's next room; a no-duration ward is not visible there | `ActiveEffectsTests.Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only`, `WriteBridgePortTests.In_one_round_only_the_earlier_cast_ward_blocks_and_a_carried_ward_from_another_room_does_too` |
| `draw-hooks-and-participation.test.ts` | `_rr_participated_rounds_elapsed` skips rounds the player sat out and counts rounds they took part in without rolling | `ActiveEffectsTests.Duration_runs_on_the_targets_participation_not_the_room`, `Clock_counts_the_source_round_inclusive_and_the_as_of_round_exclusive_and_only_resolved` |
| `draw-hooks-and-participation.test.ts` | drops a draw_redirect mark once its source cast records consumed_by_round / consumed_by_draw (2) | `ActiveEffectsTests.Spent_one_shot_marks_are_dead_even_for_earlier_reads` |
| `draw-hooks-and-participation.test.ts` | keeps a mark live when cast_inputs carries unrelated keys | `ActiveEffectsTests.Spent_one_shot_marks_are_dead_even_for_earlier_reads`, `GoldenLivenessTests.Live_effects_match_the_sql_oracle_byte_for_byte` |
| `liquid-courage.test.ts` | is un-benched and the gift projects a Courage Token on the recipient | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists`; un-benched: `bench-nonworking-spell-cards.test.ts` |
| `liquid-courage.test.ts` | lives through the recipient's 3rd round of taking part, counting the gift round and a no-roll round | `ActiveEffectsTests.Participated_rounds_from_cast_counts_the_cast_round_once_resolved` |
| `liquid-courage.test.ts` | expires after the recipient's 3rd round of taking part | `ActiveEffectsTests.Participated_rounds_from_cast_counts_the_cast_round_once_resolved` |
| `liquid-courage.test.ts` | carries into the next day's room until the recipient has taken part in 3 rounds | `ActiveEffectsTests.Carried_effect_follows_the_target_into_a_later_room_of_the_same_kind_only`, `Participated_rounds_from_cast_counts_the_cast_round_once_resolved` |
| `spell-cards-table-wild.test.ts` | Boil Over (TABLE/set_modifier) fans out to every participant once declare-in closes | `WriteBridgePortTests.Placeholders_fan_out_to_every_participant_roll_their_dice_and_record_lasting_effects` |
| `spell-cards-table-wild.test.ts` | Scalding Pour (ALL_OTHER_PLAYERS/flat_modifier) excludes the caster | `WriteBridgePortTests.Placeholders_fan_out_to_every_participant_roll_their_dice_and_record_lasting_effects` |
| `spell-active-effects.test.ts` | negating the originating cast re-projects a persistent effect away (#310) | `ActiveEffectsTests.Negated_source_cast_is_not_live` |
| `brewer-immunity.test.ts` | is un-benched and casting it promotes an unbounded, undispellable brewer_immunity row | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists`, `ReactionCastHttpTests.A_Last_Cuppa_countered_in_the_layer_0_Reaction_Window_grants_no_immunity`; un-benched: `bench-nonworking-spell-cards.test.ts` |
| `earl-of-earl-grey.test.ts` | is un-benched and casting it promotes an unbounded, dispellable `earl` row | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists`, `ReactionCastHttpTests.A_countered_Earl_cast_takes_nothing_from_the_sitting_Earl`; un-benched: `bench-nonworking-spell-cards.test.ts` |
| `persistent-advantage.test.ts` | is un-benched and casting it promotes an unbounded advantage active effect | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists`; un-benched: `bench-nonworking-spell-cards.test.ts` |
| `tea-cosy.test.ts` | casting it promotes a one-round, dispellable brewer_immunity row on the caster | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists`, `SpellCastingTests` (the duration rows) |
| `targeting-skip.test.ts` | casting Cloud of Cream on SELF records a targeting_skip active effect with rounds_remaining 2 | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists` |
| `ward-phase.test.ts` | casting Jinxed Biscuit on an opponent records a ward active-effect (rounds_remaining 3) via record_active_effect_if_persistent | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists` |
| `ward-phase.test.ts` | casting Bag for Life on SELF records an unbounded ward (rounds_remaining null) | `WriteBridgePortTests.A_card_with_no_duration_records_nothing_unless_its_effect_persists` |
| `ward-phase.test.ts` | an earlier ward blocks a later overlapping ward: the later row is never created | `WriteBridgePortTests.A_ward_is_suppressed_by_an_earlier_ward_whose_domain_and_polarity_both_overlap`, `In_one_round_only_the_earlier_cast_ward_blocks_and_a_carried_ward_from_another_room_does_too` |
| `ward-phase.test.ts` | a non-overlapping earlier ward does NOT block a later ward | `WriteBridgePortTests.A_ward_is_suppressed_by_an_earlier_ward_whose_domain_and_polarity_both_overlap` |

- **Trimmed:** `tea-cosy`, `targeting-skip` and `ward-phase` keep only their catalog tests. `spell-cards`, `spell-draws-read-policy` and `tea-maker-override-modifier-gain` run unchanged on the rule-free seeds.
- **C# tests that read SQL:** `ReactionCastHttpTests.A_countered_Earl_cast_takes_nothing_from_the_sitting_Earl` now checks the live Earl with `ActiveEffects.AsOf` over a loaded snapshot. `ModifierAdjustmentReadsHttpTests` drops its `_rr_spell_modifier_delta` cross-check; the expected value was already asserted literally.

## Retired at #666 (migration 0189)

Migration `0189` (EF-scripted) closes `public` to the browser's roles (ADR 0013). It drops the last 13 policies, all of them `select` policies for `authenticated`. It revokes every `anon`, `authenticated` and PUBLIC grant on `public` tables, views, sequences and functions. That was 84 table and view grant rows, `spell_casts_seq_seq`, and PUBLIC execute on `upsert_player_from_auth_user`. It also closes the default privileges `postgres` applies to new objects in `public`, plus the built-in PUBLIC execute on new functions. The migration fails if either role can still use anything in `public` or if a policy is left. RLS stays enabled on every table. `rfb_api`, `service_role` and `supabase_auth_admin` keep their grants. `PublicSchemaClosedTests` is the CI guard. The harness stubs now grant new `public` objects to `anon`, `authenticated` and `service_role` the way Supabase does, so the guard sees the grants hosted makes on its own as well as the ones the migrations make.

The TS integration suite is cut to the smoke set, which is what only a real Supabase stack can show:

| File | What it shows |
|---|---|
| `whitelist-gate.test.ts` | The two Auth hooks on GoTrue's real sign-up and sign-in paths |
| `players-upsert.test.ts` | The `auth.users` trigger upserts `players`, with no execute grant on its function |
| `postgrest-closed.test.ts` (new) | A signed-in player and the anon key get `42501` from PostgREST on a table, `players`, `whitelist`, a stats view and `round_menu`, for a write, and for `rfb_broadcast` and an Auth hook |
| `realtime-broadcast.test.ts` (new) | A room-changed hint sent with the app's `broadcastRoomChanged` reaches another player's `subscribeToRoomChannel` |

The service-role client still seeds and cleans up the whitelist and players through PostgREST. That needs revisiting when the Data API goes off (#667). `trace-snapshot-coverage.test.ts` is no integration test (no database), so it moved to `tests/snapshots/corpus/coverage.test.ts`. The old `setup.ts` helpers moved to `tests/snapshots/corpus/seed.ts`, because the corpus still imports them. Nothing has run them since the corpus runner went at #549.

### TS tests deleted here

Every test below read or wrote `public` through PostgREST. The ones that read as a signed-in player fail after `0189`. The rest went with the cut. The catalog, constraint and view tests were ported to C# as they stood.

| TS file | Test | C# equivalent |
|---|---|---|
| `bench-nonworking-spell-cards.test.ts` | benches only cards from the documented non-working list | `SeededCatalogAndConstraintTests.The_catalog_is_71_cards_in_the_documented_tier_split_with_one_deck_instance_each`, `Yorkshire_Terror_is_the_only_benched_card` |
| `bench-nonworking-spell-cards.test.ts` | leaves the deck + bench partitioning all 71 instances | the same |
| `bench-nonworking-spell-cards.test.ts` | keeps all 71 cards visible in the catalog | the same, and `SpellCardReadsHttpTests.Catalog_is_every_card_by_tier_then_name` |
| `bench-nonworking-spell-cards.test.ts` | rejects an unknown location value now that the check constraint is rewritten | `SeededCatalogAndConstraintTests.A_deck_instance_location_outside_the_set_is_a_check_violation` |
| `spell-cards.test.ts` | seeds the catalog with all 71 cards across the documented tier split | `SeededCatalogAndConstraintTests.The_catalog_is_71_cards_…` |
| `spell-cards.test.ts` | seeds exactly one deck instance per catalog card | the same |
| `spell-cards.test.ts` | an opponent-targeted card can be armed with no target while the round is still open, then targeted after close | `SpellCastingHttpTests.A_deferred_target_named_after_the_layer_0_window_opens_is_still_attached`, `Naming_a_target_refuses_another_caster_an_open_round_and_a_missing_cast` |
| `brew-iou.test.ts` | is un-benched, with a `chosen` override row flagged as creating a Brew Debt | `SeededCatalogAndConstraintTests.The_card_carries_exactly_its_catalog_effect_rows("Brew IOU")`, none benched as above |
| `last-drip.test.ts` | is un-benched: the card is in the deck and carries a prev_round_highest override with no gain | `The_card_carries_exactly_its_catalog_effect_rows("Last Drip")` |
| `loaf-of-lipton.test.ts` | is un-benched, with one `chosen` self-override row: double gain, exempt from rolling | `The_card_carries_exactly_its_catalog_effect_rows("Loaf of Lipton")` |
| `loose-leaf.test.ts` | is un-benched: no Loose Leaf instance is left on the bench | `The_catalog_is_71_cards_…` (at the time, none benched) |
| `pg-tipped.test.ts` | is un-benched with a conditional_chosen effect row | `The_card_carries_exactly_its_catalog_effect_rows("PG Tipped")` |
| `tea-cosy.test.ts` | is un-benched, with one CASTER brewer_immunity row (tea_cosy, exempt from rolling) lasting one round | `The_card_carries_exactly_its_catalog_effect_rows("Tea Cosy")`, `The_card_lasts_its_catalog_duration("Tea Cosy", 1)` |
| `tea-party-revolt.test.ts` | is live: no longer benched, and casting it needs no target | `The_catalog_is_71_cards_…` (at the time, none benched); the target comes from the Revolt Pick, not the cast: `SpellDiceTests.The_lowest_roller_picks_and_the_pick_fills_every_outstanding_Revolt` |
| `targeting-skip.test.ts` | the Cloud of Cream catalog row maps to one CASTER targeting_skip effect with duration 2 | `The_card_carries_exactly_its_catalog_effect_rows("Cloud of Cream")`, `The_card_lasts_its_catalog_duration("Cloud of Cream", 2)` |
| `ward-phase.test.ts` | the four ward cards map to their spec §7 effect_params | `SeededCatalogAndConstraintTests.The_ward_card_carries_its_polarity_and_domain`, `The_card_lasts_its_catalog_duration` |
| `resolve-round.test.ts` | Saving Steep is a live catalog card with a contested_negate {dc:10, backfire} effect and a deck instance | `SeededCatalogAndConstraintTests.Saving_Steep_is_one_contested_negate_with_a_backfire` |
| `yorkshire-terror.test.ts` | has exactly one forced_reroll / TARGET effect row | `The_card_carries_exactly_its_catalog_effect_rows("Yorkshire Terror")` |
| `yorkshire-terror.test.ts` | its deck instance is drawable (location = 'in_deck', unheld) | `SeededCatalogAndConstraintTests.The_card_is_drawable_in_the_deck_and_unheld("Yorkshire Terror")` |
| `round-scoped-modifier-cards.test.ts` | Bes-Tea's / Tea Leaf's / Spillage's deck instance is drawable (location = 'in_deck', unheld) (3) | `The_card_is_drawable_in_the_deck_and_unheld` (one case each) |
| `tea-maker-override-modifier-gain.test.ts` | rejects a tea_maker_override cast with an unknown or missing mode | `SeededCatalogAndConstraintTests.A_tea_maker_override_mode_must_be_in_the_closed_set_on_a_cast_and_in_the_catalog` |
| `tea-maker-override-modifier-gain.test.ts` | accepts every mode in the closed set on a cast | the same |
| `tea-maker-override-modifier-gain.test.ts` | rejects a catalog tea_maker_override effect with an unknown mode | the same |
| `manual-roll-and-settings.test.ts` | rejects an out-of-range roll_input_mode value | `SeededCatalogAndConstraintTests.Player_settings_and_usual_drinks_reject_values_outside_their_sets`, `PlayerReadsHttpTests.Settings_mode_is_checked` |
| `room-auto-creation.test.ts` | keeps modifiers scoped to their own room, independent of other days | `SeededCatalogAndConstraintTests.Rooms_are_one_per_date_and_a_room_keeps_its_own_modifiers` |
| `room-auto-creation.test.ts` | enforces one room per date | the same, and `RoomEntryHttpTests.Concurrent_first_entries_all_land_in_one_room` |
| `rounds-one-active-per-room.test.ts` | allows only one open-or-closed round per room at a time | `SeededCatalogAndConstraintTests.A_room_has_at_most_one_open_or_closed_round` |
| `usual-order-menu.test.ts` | tea and coffee Usuals are independent rows for the same player, including decaf | `RoundMenuViewTests.Tea_and_coffee_usuals_are_independent_rows_for_one_player` |
| `usual-order-menu.test.ts` | rejects an invalid milk/sugar enum value | `SeededCatalogAndConstraintTests.Player_settings_and_usual_drinks_reject_values_outside_their_sets`, `PlayerReadsHttpTests.Usual_drink_values_are_checked` |
| `usual-order-menu.test.ts` | returns each participant's Order with their current Usual's milk/sugar/decaf | `RoundMenuViewTests.Each_participants_order_carries_their_current_usual` |
| `usual-order-menu.test.ts` | excludes players who ordered without declaring into the round | `RoundMenuViewTests.Only_declared_participants_who_ordered_are_on_the_menu` |
| `usual-order-menu.test.ts` | excludes declared participants who never placed an Order | the same |
| `usual-order-menu.test.ts` | surfaces no_preference_set when the ordering player has no matching Usual | `RoundMenuViewTests.No_usual_for_the_ordered_drink_is_no_preference_set` |
| `usual-order-menu.test.ts` | only matches a Usual for the same drink_type the player ordered | the same |
| `usual-order-menu.test.ts` | live-joins Usual: editing it after the round resolves changes the Menu (ADR 0003) | `RoundMenuViewTests.The_usual_is_a_live_join_so_editing_it_after_resolve_changes_the_menu`, `OrderTests.Milk_and_sugar_stay_a_live_join_not_stored_on_the_order` |
| `stats.test.ts` | stats_cups_made_{all_time,last_30_days} sum a brewer's cups_made, filtered by resolved_at | `StatsViewTests.Cups_made_sums_a_brewers_cups_filtered_by_resolved_at` |
| `stats.test.ts` | stats_rounds_lost_{all_time,last_30_days} counts brewer occurrences, includes zero-loss participants, and filters by resolved_at | `StatsViewTests.Rounds_lost_counts_brewer_occurrences_keeps_zero_loss_participants_and_filters_by_resolved_at` |
| `stats.test.ts` | stats_loss_percentage_{all_time,last_30_days} divides rounds_lost by rounds_played per player, filtered by resolved_at | `StatsViewTests.Loss_percentage_divides_rounds_lost_by_rounds_played_filtered_by_resolved_at` |
| `stats.test.ts` | stats_modifier_peak_{all_time,last_30_days} is the running sum of a brewer's cups_made within one room, filtered by resolved_at | `StatsViewTests.Modifier_peak_is_the_running_sum_of_cups_made_in_one_room_filtered_by_resolved_at` |
| `stats.test.ts` | stats_modifier_peak_{all_time,last_30_days} interleaves round losses and adjustments chronologically, not adjustments-on-top (issue #185) | `StatsViewTests.Modifier_peak_interleaves_losses_and_adjustments_in_time_order` |
| `stats.test.ts` | stats_modifier_peak_last_30_days filters round losses and adjustments independently by their own timestamp | `StatsViewTests.Modifier_peak_filters_losses_and_adjustments_each_by_its_own_timestamp` |
| `stats.test.ts` | stats_room_adjustments exposes a room's adjustments (actor, target, delta, reason, timestamp) | `StatsViewTests.Room_adjustments_lists_actor_target_delta_and_reason`, `StatsHttpTests.Room_history_rounds_and_adjustments` |
| `stats.test.ts` | stats_room_history and stats_room_rounds expose per-room resolved-round drill-down | `StatsViewTests.Room_history_and_rounds_drill_down_into_a_rooms_resolved_rounds`, `StatsHttpTests.Room_history_rounds_and_adjustments` |
| `brew-rating-stats.test.ts` | stats_brew_rating_{all_time,last_30_days} average a brewer's scores across multiple raters | `StatsViewTests.Brew_rating_averages_every_raters_score` |
| `brew-rating-stats.test.ts` | aggregates across raters despite RLS hiding individual rows from the brewer (view runs unrestricted, not security_invoker) | None needed: no player reads the view any more. The API reads it as `rfb_api`, which bypasses RLS (`StatsHttpTests.Brew_rating_average_or_null`) |
| `brew-rating-stats.test.ts` | excludes ratings from a test room | `StatsViewTests.Brew_rating_leaves_out_test_rooms_and_old_ratings_and_has_no_row_without_ratings` |
| `brew-rating-stats.test.ts` | stats_brew_rating_last_30_days excludes a rating backdated past the 30-day window | the same |
| `brew-rating-stats.test.ts` | returns no row (not a zero) for a brewer with no ratings | the same, and `StatsHttpTests.Brew_rating_average_or_null` |
| `brew-rating-stats.test.ts` | exposes no count column at all | `StatsViewTests.Brew_rating_exposes_no_count_column` |
| `spell-draws-read-policy.test.ts` | a second signed-in player can read a player's spell_draws rows | None needed: the policy is dropped here, and players read draws only through the API's collection (`SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players`) |
| `spell-draws-read-policy.test.ts` | excludes a Test Player's spell_draws rows from what any caller sees | `SpellCardReadsHttpTests.Collection_hides_undrawn_details_and_skips_test_players` |

## Every test

The RPC column names what the test really called. `golden` names a corpus scenario, which runs through `GoldenEvaluateTests`, `AdvanceRoundParityTests` (both entry points) and `RoundRecapParityTests`.

### `admin-backfill-round.test.ts` (11)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| rejects a non-admin caller (RFB33) | backfill | test | RoundBackfillParityTests.A_non_admin_is_refused |
| rejects fewer than 2 participants (RFB34) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| rejects zero layers (RFB35) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| rejects backfilling while another round is already live in today's room (RFB36) | backfill | test | RoundBackfillParityTests.A_live_round_in_todays_room_is_refused |
| rejects a layer whose roster doesn't match the expected tied set (RFB37) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| rejects an out-of-range roll value (RFB38) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| rejects supplying an extra layer once the round already resolved (RFB39) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| rejects a still-tied final layer with no further layer supplied (RFB40) | backfill | test | RoundBackfillParityTests.A_bad_backfill_fails_the_same_way_and_leaves_nothing |
| resolves a straightforward two-player round with no tie, flagging provenance throughout | backfill | test | RoundBackfillParityTests.A_round_resolves_the_same_in_both_engines |
| implicitly creates room_players rows for participants who never logged in today | backfill | test | RoundBackfillParityTests.Nobody_needs_to_have_logged_in_today |
| resolves a round that ties at layer 0 and is decided by a layer-1 reroll | backfill | test | RoundBackfillParityTests.A_round_resolves_the_same_in_both_engines |

### `admin-delete-drain-origin-round.test.ts` (2)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Bitter Leech: deleting the origin round succeeds, later ticks stay applied, the drain stops | resolve | elsewhere | Asserts `admin_delete_round`, not slice 2b; ticks: `4b-pre-bitter-leech-tick-synthesis`, `3-pre-calami-tea-tick-warded` |
| Calami-Tea: deleting the origin round succeeds, later dice ticks stay, the drain stops | resolve | elsewhere | Asserts `admin_delete_round`, not slice 2b; ticks: `4b-pre-bitter-leech-tick-synthesis`, `3-pre-calami-tea-tick-warded` |

### `brew-iou.test.ts` (21)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the target brews this round with normal gain, and the caster owes a Brew Debt | advance | golden | `05-brew-iou-creates-debt` |
| no debt when the override didn't pick the Tea Maker > countered (negated): the default pick brews, no debt | advance | test | `05-pg-tipped-redirected-onto-caster`-style ladder goldens; `Phase5BrewDebtTests` for the debt read |
| no debt when the override didn't pick the Tea Maker > out-ranked by a later override: no debt | advance | test | `05-pg-tipped-redirected-onto-caster`-style ladder goldens; `Phase5BrewDebtTests` for the debt read |
| no debt when the override didn't pick the Tea Maker > an immune target: the override falls through to the default pick, no debt | advance | test | `05-pg-tipped-redirected-onto-caster`-style ladder goldens; `Phase5BrewDebtTests` for the debt read |
| the Debtor's next round resolves at close to them: no rolls, no window, normal gain | advance | golden | `05-brew-debt-round-paid` |
| active effects still age through a debt round | advance | test | `Phase5BrewDebtTests`, `05-brew-debt-round-paid` |
| no debt when Brew IOU's target goes on to a Loose Leaf roll-off | advance | test | `Brew_IOU_whose_target_goes_to_a_Loose_Leaf_roll_off_ties_without_a_debt` and `Brew_IOU_target_who_loses_the_Loose_Leaf_roll_off_brews_with_no_debt` in `AdvanceRoundParityTests.Gaps.cs` |
| nobody can roll in a debt round | advance | golden | `05-brew-debt-round-paid` |
| the debt survives into another room (another day), and is paid there | advance | test | AdvanceRoundParityTests.A_brew_debt_from_another_room_makes_this_a_debt_round |
| a debt from a real room is not paid in the Test Room | advance | test | `A_brew_debt_from_a_real_room_is_not_paid_in_the_Test_Room` in `AdvanceRoundParityTests.Gaps.cs` |
| an immune Debtor plays the round normally and still owes | advance | test | `Phase5BrewDebtTests.An_immune_debtor_plays_normally_and_the_debt_stays_owed` |
| targeting the Earl: the title passes to the caster, the debt is created and waits | advance | golden | `05-earl-override-transfers-title`, `05-brew-iou-creates-debt` |
| several Debtors: the oldest debt pays, the others stay owed; an immune Debtor is skipped | advance | test | `Phase5BrewDebtTests.An_immune_debtor_plays_normally_and_the_debt_stays_owed` |
| several Debtors with the oldest immune: the next debt pays instead | advance | test | `Phase5BrewDebtTests.An_immune_debtor_plays_normally_and_the_debt_stays_owed` |
| owing twice: one debt per round, oldest first | advance | test | `Phase5BrewDebtTests.A_debt_round_pays_the_oldest_due_debt_and_skips_the_ladder` |
| a Debtor's Late Declare turns the round into a debt round only while nobody has rolled | advance | test | `Phase5BrewDebtTests.A_round_that_has_started_rolling_is_not_a_debt_round`; `declare_in_late` itself is slice 3 |
| once someone has rolled, a Debtor can't declare in late and the round stays normal | advance | test | `Phase5BrewDebtTests.A_round_that_has_started_rolling_is_not_a_debt_round`; `declare_in_late` itself is slice 3 |
| admin-deleting the paying round makes the debt owed again | advance | elsewhere | Asserts `admin_delete_round`, not slice 2b |
| admin-deleting the Brew IOU round erases the debt | advance | elsewhere | Asserts `admin_delete_round`, not slice 2b |
| scrapping the paying round (Round replay) makes the debt owed again | advance | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| scrapping the Brew IOU round erases the debt | advance | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |

### `brewer-immunity.test.ts` (13)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the lowest roller who cast it this round doesn't brew: the next-lowest does, end to end | resolve, finalize | golden | `05-brewer-immunity-lowest-roller` |
| an immune natural 1 is skipped too | resolve | golden | `05-brewer-immunity-lowest-roller` |
| no skip step when the immune player wasn't going to brew anyway | resolve | golden | `05-earl-override-on-another-leaves-title` |
| a declared number the immune player rolled is no match; selection falls through | resolve | golden | `05-brewer-immunity-declared-number` |
| a declared number matched by an immune and a non-immune roller names the non-immune one | resolve | golden | `05-brewer-immunity-declared-number` |
| a chosen override naming the immune player falls through to the default pick | resolve | golden | `05-brewer-immunity-override-falls-through` |
| a highest_roll override naming the immune player falls through to the default pick | resolve | golden | `05-brewer-immunity-override-falls-through` |
| a highest_modifier override naming the immune player falls through to the default pick | resolve | golden | `05-brewer-immunity-override-falls-through` |
| an override on someone else still lands | resolve | golden | `05-earl-override-on-another-leaves-title` |
| everyone immune and no override: a Tie-Break Reroll among all participants | resolve, finalize | golden | `05-brewer-immunity-all-immune-tie` |
| Greater Detox can't dispel it: never offered, refused directly, and a dispel naming it is ignored | resolve | elsewhere | Asserts the dispel RPC, slice 5 |
| lasts the rest of the day and survives a Round replay of a later round | resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| a Last Cuppa countered in the layer-0 Reaction Window grants no immunity | resolve | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |

### `brewmageddon.test.ts` (9)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| stall: forfeits outstanding compelled Action casts, excludes nobody, then restarts the roll clock | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| a compelled Reaction holder cannot pass the Layer-0 window, and their cast counts | advance, finalize | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| a compelled Reaction holder skipped by vote forfeits their card | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| a compelled Reaction holder timed out by the stall backstop forfeits their card | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| a compelled Reaction holder excluded for never rolling forfeits their card | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| Brewmageddon countered: the earlier compelled cast stands and pending Reaction holders are released | advance, finalize | test | `LayerReadinessTests.An_owed_compelled_action_stops_rolling_but_the_players_stay_expected`; the counter itself is slice 6 |
| with nobody holding a card it is a no-op: rolling opens at close and the Trace says so | advance | golden | `1-brewmageddon-compelled-cast-and-forfeit` |
| the Trace and the Recap link compelled casts and Forfeits to Brewmageddon | advance, recap | golden | `1-brewmageddon-compelled-cast-and-forfeit` |
| does not re-fire on a Time for Brew replay | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |

### `calami-tea-dice-tick.test.ts` (5)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| casting Calami-Tea projects a per_round_dice_tick effect and each round subtracts a fresh 1d4 from the roll | resolve | test | `3-calami-tea-floored-natural-1`, `CommitTests`; two targets each roll through `IDieRoller` |
| a re-resolve reuses the recorded die — no extra rows, identical Trace step | resolve | test | `CommitTests.An_existing_calami_tea_tick_row_suppresses_the_roll` |
| two chosen targets each get an independent fresh die in the same round | resolve | test | `3-calami-tea-floored-natural-1`, `CommitTests`; two targets each roll through `IDieRoller` |
| a negative-polarity roll-domain ward on a target blocks that round's tick with a warded step | resolve | golden | `3-pre-calami-tea-tick-warded` |
| a genuine natural 1 still brews when another player is Calami-floored to 1 | resolve | golden | `3-calami-tea-floored-natural-1` |

### `carried-effects.test.ts` (3)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a Round replay of a round in the new room re-applies the carried effect and counts the round once | resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| Caffeine Crash forces -1 in the new room for the remaining participated rounds, then reverts to that room's base | resolve | test | `GoldenLivenessTests`, `ActiveEffectsTests` |
| Bitter Leech ticks on the target's clock; the caster's gain is lost when the caster is absent | resolve | test | `GoldenLivenessTests`, `ActiveEffectsTests` |

### `chosen-pair-roll-transform.test.ts` (8)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| swap exchanges the caster-named pair's rolls and records before->after per player | resolve | test | AdvanceRoundParityTests.An_unapplied_chosen_pair_transform_applies_its_op |
| set-both-lower (min) drops both of the pair to the lower of the two rolls | resolve | test | AdvanceRoundParityTests.An_unapplied_chosen_pair_transform_applies_its_op |
| set-both-higher (max) lifts both of the pair to the higher of the two rolls | resolve | test | AdvanceRoundParityTests.An_unapplied_chosen_pair_transform_applies_its_op |
| a no-op transform (pair already equal) still records and traces a step per player | resolve | test | AdvanceRoundParityTests.A_degenerate_pair_records_an_empty_transform |
| a roll-domain ward on the losing end of a swap cancels it with no mutation | resolve | test | AdvanceRoundParityTests.A_ward_older_than_the_transform_blocks_it_and_says_so |
| a roll-domain ward on the GAINING end of a swap also cancels it (either end blocks) | resolve | test | AdvanceRoundParityTests.A_ward_older_than_the_transform_blocks_it_and_says_so |
| Stir the Pot (Action) swaps two OTHER players and attaches to the layer-0 window | resolve | test | AdvanceRoundParityTests.Pre_roll_transforms_attach_to_the_window_the_bridge_opens_and_are_shimmed |
| Tea for Two (Action, max) lifts caster + target to the higher of the two rolls | resolve | test | AdvanceRoundParityTests.An_unapplied_chosen_pair_transform_applies_its_op |

### `discarded-advantage-roll.test.ts` (1)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| surfaces discarded_value through advance_layer's layer_rolls (issue #167; the reveal payload since #415) | advance | test | `AdvanceRoundParityTests` payload comparison (`layer_rolls.discarded_value`); `AdvanceRoundCommandTests` |

### `earl-of-earl-grey.test.ts` (12)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the Earl would be lowest: the next-lowest roller brews, end to end | resolve, finalize | golden | `05-earl-lowest-roller-next-lowest-brews` |
| casting Earl while someone else holds the title leaves exactly one Earl | resolve, finalize | golden | `05-earl-second-title-ends-the-older` |
| dispelling the new Earl does not hand the title back to the old one | finalize | golden | `05-earl-second-title-ends-the-older` |
| a countered Earl cast takes nothing from the sitting Earl | resolve, finalize | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| a chosen override naming the Earl moves the title to its caster, and the ex-Earl brews | resolve, finalize | golden | `05-earl-override-transfers-title` |
| a highest_roll override naming the Earl moves the title to its caster, and the ex-Earl brews | resolve, finalize | golden | `05-earl-override-transfers-title` |
| an override on someone else leaves the title where it is | resolve, finalize | golden | `05-earl-override-on-another-leaves-title` |
| an Earl who also holds override-proof immunity is simply passed over: no transfer | resolve | golden | `05-earl-override-proof-passed-over-no-transfer` |
| an override the Earl cast on themselves can't pass the title to its own holder: plain skip | resolve | golden | `05-earl-self-override-plain-skip` |
| a declared number matching the Earl is skipped (immune), with no transfer | resolve, finalize | golden | `05-earl-declared-number-no-transfer` |
| viewing the Provisional Recap mid-window doesn't move the title | recap | test | RoundRecapParityTests.A_golden_scenario_reads_the_same_before_and_after_it_resolves on the 05-earl goldens |
| a Round replay of the round that moved the title hands it back | finalize | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |

### `effect-invocation.test.ts` (10)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| copies a stack cast onto the Apprentice caster; the original still resolves | resolve | golden | `0-spell-copy-onto-apprentice-caster` |
| the copy draws its own RNG -- a copied dice_modifier re-rolls independently | resolve | golden | `0-spell-copy-onto-apprentice-caster` |
| copying a negated / broken-chain cast is a no-op | resolve | golden | `0-copy-of-countered-source-is-noop` |
| a block_copy ward blocks the copy -- card burned, outcome blocked | resolve | golden | `0-copy-blocked-by-block-copy-ward` |
| retargets the seized cast to its own caster | resolve | test | AdvanceRoundParityTests.A_seize_keeps_the_seized_cast_and_records_that_it_did |
| a multi-target seized cast collapses to just the caster | resolve | test | AdvanceRoundParityTests.A_seize_keeps_the_seized_cast_and_records_that_it_did |
| countering the Brew-merang undoes the seize | resolve | golden | `0-seize-countered-is-undone` |
| a block_copy ward blocks the seize -- card burned, source resolves normally | resolve | test | `A_block_copy_ward_blocks_a_seize_and_the_source_resolves_on_its_target` in `AdvanceRoundParityTests.Gaps.cs` |
| resolve_round is idempotent over an invocation round | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched` |
| a Brew-merang seizing a Brew-merang terminates and resolves coherently | resolve | test | `A_Brew_merang_seizing_a_Brew_merang_terminates_with_the_inner_one_seized` in `AdvanceRoundParityTests.Gaps.cs` |

### `fixed-roll.test.ts` (7)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Steady Hand forces the caster's d20 to 10, records before->after, and resolve_round adopts it | resolve | golden | `3-fixed-roll-pre-roll-kind` |
| Sleeping Camomile forces the target's d20 to 1, records it, and resolve_round adopts it | resolve | golden | `3-fixed-roll-pre-roll-kind` |
| a negative roll-domain ward on the target pre-empts Sleeping Camomile: the roll is not overridden and a warded marker is recorded | resolve | golden | `3-fixed-roll-warded-marker` |
| resolve_round Phase 3 turns a recorded warded fixed_roll marker into one blocked step and keeps the real roll | resolve | golden | `3-fixed-roll-warded-marker` |
| a negated (countered) fixed_roll is logically unwound: Phase 3 adopts the recorded `before` and emits no step | resolve | golden | `3-fixed-roll-negated-unwinds` |
| resolve_round over a fixed_roll is idempotent — a second run yields the same brewer and Trace | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched` |
| a later roll_flip chains off the fixed value: Phase 3 walks fixed_roll then roll_flip | resolve | golden | `3-roll-flip-then-swap`, `3-fixed-roll-pre-roll-kind` |

### `last-drip.test.ts` (14)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the previous round's highest roller brews and gains no modifier | resolve, finalize | golden | `05-tea-maker-override-prev-round-highest` |
| reads the most recent resolved round, ignoring older and cancelled ones | resolve | test | `Last_Drip_reads_the_most_recent_resolved_round_ignoring_older_and_cancelled_ones` in `AdvanceRoundParityTests.Gaps.cs` |
| breaks a tie for highest on the lowest modifier snapshot | resolve | golden | `05-last-drip-tie-breaks-on-lowest-snapshot` |
| breaks a full tie (roll and snapshot) on the lowest player id | resolve | test | `Last_Drip_breaks_a_full_tie_on_roll_and_snapshot_on_the_lowest_player_id` in `AdvanceRoundParityTests.Gaps.cs` |
| does nothing when there's no previous resolved round: a no-op step, and the default pick stands | resolve, finalize | golden | `05-tea-maker-override-prev-round-highest-inert` |
| falls through an absent previous winner to the next-highest previous roller, with no gain | resolve | golden | `05-tea-maker-override-prev-round-highest-falls-through` |
| falls through a Roll-Exempt previous winner the same way | resolve | golden | `05-last-drip-falls-through-exempt-previous-winner` |
| is inert only when nobody in the previous round's roll list qualifies | resolve | golden | `05-tea-maker-override-prev-round-highest-inert` |
| an immune fall-through target is still handled by Brewer Immunity: the default pick stands | resolve | test | `Last_Drip_falling_through_to_an_immune_player_leaves_the_default_pick` in `AdvanceRoundParityTests.Gaps.cs` |
| a later override beats it (last cast wins) | resolve | golden | `05-last-drip-later-override-wins` |
| beats an earlier override when it's cast last | resolve | golden | `05-last-drip-later-override-wins` |
| an inert Last Drip cast last lets the earlier override stand | resolve | golden | `05-last-drip-inert-lets-earlier-override-stand` |
| Genie in the Teapot can invoke it: the previous winner brews with no gain | resolve | test | `Genie_invoking_Last_Drip_makes_the_previous_winner_brew_with_no_gain` in `AdvanceRoundParityTests.Gaps.cs` |
| a declared number outranks it | resolve | golden | `05-brewer-immunity-declared-number`, `05-declared-number-tea-maker` |

### `liquid-courage.test.ts` (8)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the gift round resolves normally; the recipient may spend the new token in that round's window | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| prompts a recipient with no Reaction card, who spends it once to add 1d6 to their roll | advance, finalize | golden | `4a-courage-token-spend` |
| refuses a spend outside a Layer-0 window or without a token | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| a Skip vote counts an unspent token holder as someone being waited on | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| adds the d6 after advantage picked the kept d20 | advance | golden | `4a-courage-token-spend` |
| a spend is invisible to card-targeting Reactions | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |
| a Time for Brew replay restores a token spent in the scrapped attempt | advance, resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| two tokens are independent: each is spent on its own | advance | elsewhere | Asserts cast or reaction RPCs (slices 3 to 6); the round then finalizes through the goldens |

### `loaf-of-lipton.test.ts` (12)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the caster has no layer-0 roll; the round completes without it; they brew with double gain | advance | golden | `05-loaf-of-lipton-skips-roll` |
| a later override on someone else beats Loaf; the caster still skipped their roll | advance | golden | `05-loaf-of-lipton-later-override-beats-it` |
| dice-based picks never choose an exempt player; a chosen override still can | advance | golden | `05-loaf-of-lipton-skips-roll` |
| an immune Loaf caster falls through to the lowest roller, never themselves | advance | golden | `05-loaf-of-lipton-immune-caster-falls-through` |
| countered: exempt while the window is open; once it closes the caster rolls late, and effects aimed at them apply | finalize, advance | test | RoundRecapParityTests.A_countered_exemption_stays_exempt_until_the_window_closes |
| a counter of the counter keeps the exemption: Loaf stands | finalize | golden | `1-counter-of-counter-depth-2` |
| countered: the late roller's stall clock starts when the window closes, then a no-show is excluded | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| stall: excluding one no-show leaves the round alive while the exempt caster is still a Participant | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| every participant exempt: the round resolves at close -- last Loaf wins | advance | golden | `05-loaf-of-lipton-everyone-exempt-last-wins` |
| every participant exempt and immune: immunity gives way, and they roll normally in the Tie-Break Reroll | advance | golden | `05-tea-cosy-exempt-and-immune` |
| an exempt Loose Leaf holder named Tea Maker rolls off against the second-lowest of the other rollers | finalize | golden | `05-loose-leaf-rolloff` |
| replay: the clean slate wipes the exemption, and the caster rolls normally | finalize | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |

### `loose-leaf.test.ts` (5)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the holder named Tea Maker rolls off against the second-lowest roller, and the loser brews with normal gain | finalize | golden | `05-loose-leaf-rolloff`, `05-loose-leaf-tied-second` |
| every roller tied at second-lowest joins the roll-off -- no player-id tiebreak | finalize | golden | `05-loose-leaf-rolloff`, `05-loose-leaf-tied-second` |
| a tied roll-off goes to another Layer, and the holder brews if they lose it | finalize | golden | `05-loose-leaf-tied-second` |
| does nothing in a two-player round -- there's no distinct second-lowest roller | finalize | golden | `05-loose-leaf-two-player-inert` |
| does nothing when its holder isn't named Tea Maker | finalize | golden | `05-loose-leaf-holder-alone-second` |

### `marked-for-brew.test.ts` (2)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a Time for Brew replay keeps the redirected draw and does not restore the spent mark | resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| traces the mark in its cast round and the redirect in the round it fires | resolve | golden | `6-marked-for-brew-placed`, `6-marked-for-brew-redirected` |

### `persistent-advantage.test.ts` (6)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| carries advantage across three consecutive rounds via the projection | resolve | golden | `3-persistent-advantage-from-active-effect` |
| resolve_round emits an advantage Trace step sourced from the projection row | resolve | golden | `3-persistent-advantage-from-active-effect` |
| stacks before a reaction-window transform on the same roller (advantage step first, not zero-impact) | resolve | golden | `3-persistent-advantage-from-active-effect` |
| negating the originating cast re-projects the advantage away | resolve | test | `ActiveEffectsTests`, `GoldenLivenessTests` |
| a dispel cast ends the persistent advantage from that round onward | resolve | test | `ActiveEffectsTests`, `GoldenLivenessTests` |
| a modifier-domain ward on the caster does not touch the roll-domain advantage | resolve | golden | `3-persistent-advantage-from-active-effect` |

### `persistent-modifier-cards.test.ts` (7)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Chai-nge of Heart swaps the two effective modifiers rest-of-day and the breakdown reconciles | resolve | golden | `4b-persistent-modifier-transfer-rest-of-day` |
| a second resolve_round leaves the Chai-nge swap and its Trace steps unchanged (idempotent) | resolve | test | `Phase4bTests.An_existing_tick_row_for_this_generation_suppresses_resynthesis`, `EvaluatePipelineTests` |
| negating a Chai-nge cast reverts both sides on re-resolution | resolve | test | `Phase4bTests.A_fully_negated_transfer_still_reverts_the_targets_cache` |
| Tea-tally Spent burns a clamped amount durably and adds it to the cast round's roll only | resolve | test | `4b-persistent-modifier-transfer-rest-of-day`; the clamp is at cast time (slice 4) |
| Tea-tally Spent clamps the spend to the caster's current effective modifier | resolve | test | `4b-persistent-modifier-transfer-rest-of-day`; the clamp is at cast time (slice 4) |
| Bitter Leech drains 1 modifier/round from target to caster for the cast round + next 2, then stops | resolve | golden | `4b-pre-bitter-leech-tick-synthesis` |
| Bitter Leech tick synthesis is idempotent — a second resolve adds no rows and no steps | resolve | test | `Phase4bTests.An_existing_tick_row_for_this_generation_suppresses_resynthesis`, `EvaluatePipelineTests` |

### `pg-tipped.test.ts` (5)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| target rolls lower than the caster: the target brews and gains nothing | finalize | golden | `05-pg-tipped-condition-met` |
| target rolls equal: a no-op Trace step and the normal pick stands | finalize | golden | `05-pg-tipped-condition-not-met` |
| target rolls higher: a no-op Trace step and the normal pick stands | finalize | golden | `05-pg-tipped-condition-not-met` |
| a failed condition doesn't beat an earlier override in the last-cast-wins contest | finalize | golden | `05-pg-tipped-not-met-earlier-override-stands` |
| a met condition beats an earlier override (last cast wins) | finalize | golden | `05-pg-tipped-condition-met` |

### `reaction-window-close-on-last-cast.test.ts` (1)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| enforceStallTimeout recovers a window some earlier code already stranded | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |

### `reaction-window-skip-vote.test.ts` (9)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| stall backstop: a silent Reaction holder is auto-passed 5 minutes after the poll round started and the round resolves | advance, recap | test | RoundRecapParityTests.The_latest_windows_skips_name_who_was_not_heard_from |
| 2 participants: after the grace period the other votes, the window closes and the round resolves | advance, finalize, recap | test | RoundRecapParityTests.The_latest_windows_skips_name_who_was_not_heard_from |
| rejects a vote inside the 30-second grace period | advance | elsewhere | Asserts `vote_skip_reaction_window`, slice 6 |
| the player being waited on, a spectator and a stall-excluded participant can't vote | advance | elsewhere | Asserts `vote_skip_reaction_window`, slice 6 |
| 4 participants, 1 being waited on: the 1st vote doesn't skip, the 2nd does; a repeat vote is a no-op | advance | elsewhere | Asserts `vote_skip_reaction_window`, slice 6 |
| a chained Reaction cast discards the votes so far and restarts the grace period | advance | elsewhere | Asserts `vote_skip_reaction_window`, slice 6 |
| 4 participants, 3 silent holders: one vote can't skip, and the stall backstop auto-passes them | advance | test | RoundRecapParityTests.The_latest_windows_skips_name_who_was_not_heard_from |
| the backstop counts from the latest poll round, not closed_at | advance | test | RoundRecapParityTests.The_latest_windows_skips_name_who_was_not_heard_from |
| an outstanding Reaction-timed Pending Spell Die still blocks after a skip; resolving it advances the round | advance, finalize | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |

### `regression-net-working-cards.test.ts` (27)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| flat_modifier > Lucky Sip (+3 self) pushes the caster's total past the other roller | resolve | golden | `4a-flat-modifier-self-buff` |
| flat_modifier > Caffeinated Focus (+5 self) hands the brew to the other roller | resolve | golden | `4a-flat-modifier-self-buff` |
| flat_modifier > Brewer's Blessing (+5 self) hands the brew to the other roller | resolve | golden | `4a-flat-modifier-self-buff` |
| flat_modifier > Scalding Pour (-3 opponent) drags the target's total below the caster's | resolve | golden | `4a-flat-modifier-self-buff` |
| flat_modifier > Kettle Storm (-8 opponent) drags the target's total below the caster's | resolve | golden | `4a-flat-modifier-self-buff` |
| set_modifier > Milky Brew (set 0 self) wipes the caster's persistent snapshot for the round | resolve | golden | `4a-set-modifier-overrides-sibling-flat` |
| set_modifier > Mug Shot (set 0 opponent) wipes the target's persistent snapshot for the round | resolve | golden | `4a-set-modifier-overrides-sibling-flat` |
| set_modifier > Boil Over (set 0 self) wipes the caster's persistent snapshot for the round | resolve | golden | `4a-set-modifier-overrides-sibling-flat` |
| set_modifier > Caffeine Crash (set -1 self) overrides the caster's snapshot to a fixed -1 | resolve | golden | `4a-set-modifier-overrides-sibling-flat` |
| Double Shot (x2 self) scales the persistent snapshot, not the roll | resolve | golden | `4a-modifier-multiplier-scales-snapshot` |
| Six Sugars (1d6 self) adds its recorded roll as a positive flat delta | resolve | golden | `4a-flat-modifier-self-buff` |
| advantage (eager shim) > Sugar Rush (advantage self) makes the resolver adopt the kept high die | resolve | golden | `3-advantage-adopts-kept-high-die` |
| advantage (eager shim) > Fortune's Flavour (advantage self) makes the resolver adopt the kept high die | resolve | golden | `3-advantage-adopts-kept-high-die` |
| forced_reroll (eager shim) > Double Dunk forces the target's reroll and the resolver adopts it | resolve | golden | `3-forced-reroll-adopted` |
| forced_reroll (eager shim) > Re-Steep forces the target's reroll and the resolver adopts it | resolve | golden | `3-forced-reroll-adopted` |
| forced_reroll (eager shim) > Milk First? forces the target's reroll and the resolver adopts it | resolve | golden | `3-forced-reroll-adopted` |
| forced_reroll (eager shim) > Tea-M Reroll forces the target's reroll and the resolver adopts it | resolve | golden | `3-forced-reroll-adopted` |
| Dunkin Disaster (roll_swap) swaps the two rollers' values and the resolver adopts them | resolve | golden | `3-roll-flip-then-swap` |
| Zariel's Fall (roll_flip) flips every roll to 21 minus its value and the resolver adopts them | resolve | golden | `3-roll-flip-then-swap` |
| Cold Tea applies both halves: -3 on the opponent and the caster's positive 1d4 | resolve | golden | `4a-flat-modifier-self-buff`, `3-advantage-adopts-kept-high-die` |
| Slipped Spoon applies both halves: disadvantage on the opponent and the caster's positive 1d4 | resolve | golden | `4a-flat-modifier-self-buff`, `3-advantage-adopts-kept-high-die` |
| Tannin Tantrum negates the whole victim cast group when its d20 clears the victim card's tier DC | resolve | golden | `1-contested-negate-succeeds` |
| Broken Biscuit lifts the tied-lowest roller's composed modifier to the highest roller's | resolve | golden | `4c-lowest-gains-highest-modifier` |
| Drip Tray (tea_maker_override highest_modifier) names the top persistent snapshot and suppresses the gain | resolve | golden | `05-tea-maker-override-highest-modifier-no-gain` |
| Topsy-Tea (tea_maker_override highest_roll) names the top roller regardless of totals | resolve | golden | `05-tea-maker-override-highest-roll` |
| Inscribed Saucer (declared_number_tea_maker) names the first roller matching the declared number | resolve | golden | `05-declared-number-tea-maker` |
| Wild Brew Surge branches 2 / 3 / 5 produce the same modifier outcome via the projection | resolve | golden | `wild-2-persistent-plus-three-caster`, `wild-3-modifier-swap-pair`, `wild-5-high-low-modifier-swap-pair` |

### `resolve-round.test.ts` (37)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a zero-cast round picks the lowest roll+modifier and emits an empty Trace | resolve | golden | `05-default-pick-empty-trace` |
| a flat_modifier cast composes into the pick and shows as a Trace step | resolve | golden | `4a-flat-modifier-self-buff` |
| a modifier_multiplier scales the persistent snapshot, not the roll | resolve | golden | `4a-modifier-multiplier-scales-snapshot` |
| set_modifier is absolute — it ignores a sibling flat effect and two sets resolve to the last by seq | resolve | golden | `4a-set-modifier-overrides-sibling-flat` |
| lowest_gains_highest_modifier lifts the tied-lowest roller's composed modifier to the highest roller's | resolve | golden | `4c-lowest-gains-highest-modifier` |
| tea_maker_override 'chosen' names the brewer regardless of the rolls | resolve | golden | `wild-6-tea-maker-override-chosen` |
| tea_maker_override 'highest_roll' picks the top roller | resolve | golden | `05-tea-maker-override-highest-roll` |
| tea_maker_override 'highest_modifier' with no_modifier_gain picks the top persistent snapshot and suppresses the gain | resolve | golden | `05-tea-maker-override-highest-modifier-no-gain` |
| declared_number_tea_maker beats a tea_maker_override, and resolve_round only reads it (does not consume) | resolve | golden | `05-declared-number-tea-maker` |
| a tie returns the sorted tied roster and no brewer | resolve | golden | `4a-spell-modifier-creates-layer0-tie` |
| a tie-break reroll layer (layer > 0) bypasses all spell logic | resolve | test | `EvaluatePipelineTests.Tie_layer_*` |
| Phase 3 adopts the eager shim's recorded roll_transform, flip before swap (issue #306) | resolve | golden | `3-roll-flip-then-swap` |
| Phase 3 reproduces the final rolls purely from cast_inputs, with no dependence on the live rolls.value (issue #306) | resolve | golden | `3-roll-flip-then-swap` |
| is idempotent: re-running over identical inputs yields the same outcome and Trace | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched`; `Phase4bTests` |
| a succeeded contested_negate suppresses the whole victim cast group and marks it negated | resolve | golden | `1-contested-negate-succeeds` |
| a failed contested_negate leaves the victim cast to compose, and reads as a no-op step | resolve | golden | `1-contested-negate-fails-is-noop-step` |
| DC is tier-derived from the victim card unless effect_params.dc (recorded in cast_inputs) overrides it | resolve | golden | `1-contested-negate-succeeds`, `1-nat1-backfire-reapplies-onto-reactor` |
| counter-of-counter (depth 2): the counter is itself countered, so the original victim effect applies | resolve | golden | `1-counter-of-counter-depth-2` |
| counter-of-counter-of-counter (depth 3): the top counter revives C1, re-negating the victim | resolve | golden | `1-counter-of-counter-depth-3` |
| redirect retargets a modifier cast onto the original caster, from recorded state (no in-place UPDATE) | resolve | golden | `1-redirect-retargets-modifier-cast` |
| Phase 1 is idempotent: re-resolving a round with a counter chain yields an identical Trace | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched`; `Phase4bTests` |
| a negated forced_reroll unwinds to the recorded before value (issue #308) | resolve | test | `3-fixed-roll-negated-unwinds` (the same unwind branch for another kind) |
| a nat-1 backfire leaves the victim to resolve and re-applies its flat_modifier onto the reactor, outcome 'backfired' | resolve | golden | `1-nat1-backfire-flat-with-recorded-payload` |
| a nat-1 backfire re-applies a disadvantage onto the reactor as a third-die-lowest roll step | resolve | golden | `1-nat1-backfire-disadvantage-third-die` |
| redirect on a multi-target countered cast moves only the reactor's own row; the other target still hits | resolve | golden | `1-redirect-moves-only-the-reactors-row` |
| Saving Steep {dc:10}: d20 >= 10 negates the whole victim group | resolve | golden | `1-contested-negate-succeeds` |
| Saving Steep {dc:10}: a 2-9 roll loses the contest — victim composes, no backfire, no-op step | resolve | golden | `1-contested-negate-fails-is-noop-step` |
| a counter with no recorded backfire payload never backfires on a nat 1 (Tannin Tantrum path) | resolve | golden | `1-contested-negate-fails-is-noop-step` |
| a negated advantage unwinds to the recorded before value (issue #308) | resolve | test | `3-fixed-roll-negated-unwinds` (the same unwind branch for another kind) |
| negating one row of a compound cast negates every row of the group (issue #308) | resolve | golden | `1-negating-one-row-negates-the-group` |
| Phase 4b writes room_players.modifier = base + delta for a transfer pair and reconciles the breakdown | resolve | golden | `4b-persistent-modifier-transfer-rest-of-day` |
| Phase 4b is idempotent — a second resolve_round leaves the cache and the steps unchanged | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched`; `Phase4bTests` |
| Phase 4b skips a negated transfer — the cache is not moved | resolve | test | `Phase4bTests.A_fully_negated_transfer_still_reverts_the_targets_cache` |
| admin_delete_round recomputes the cache with no bespoke revert | resolve | elsewhere | Asserts `admin_delete_round`, not slice 2b |
| Gambler's Infusion — first die >= 15 takes the advantage branch; resolver adopts the high die | resolve | golden | `3-conditional-advantage-branch-advantage` |
| Gambler's Infusion — first die <= 5 takes the disadvantage branch; resolver adopts the low die | resolve | test | `3-conditional-advantage-branch-advantage` (the mirror branch) |
| Gambler's Infusion — first die between the thresholds is a kept zero-impact conditional_advantage step | resolve | golden | `3-conditional-advantage-branch-none-noop` |

### `roll-and-resolve.test.ts` (3)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| submits layer-0 rolls, hides them until personally submitted, then resolves the brewer and increments their modifier | resolve | golden | `05-default-pick-empty-trace` |
| resolve_round rejects a brewer who isn't a participant in the round | resolve | test | `RoundAdvanceHttpTests.A_tea_maker_outside_the_round_is_a_422_problem_and_writes_nothing` |
| broadcasts a round-revealed event on the room's Realtime channel when resolved | resolve | test | `RoomStoreCommandTests.A_committed_write_bumps_the_version_and_delivers_the_event_with_it`, `AdvanceRoundCommandTests`, plus a real subscriber on the isolated stack (below) |

### `round-advancement.test.ts` (23)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a spectator's render recovers a stranded window and the round resolves without error | advance | test | AdvanceRoundParityTests.An_open_window_noops, .Finalize_with_no_window_noops, .A_missing_roll_holds_the_layer |
| reactionWindowChanged while the window is still open is a noop | finalize | test | AdvanceRoundParityTests.An_open_window_noops, .Finalize_with_no_window_noops, .A_missing_roll_holds_the_layer |
| reactionWindowChanged at Layer 0 with no window never opens one | finalize | test | AdvanceRoundParityTests.An_open_window_noops, .Finalize_with_no_window_noops, .A_missing_roll_holds_the_layer |
| two concurrent reactionWindowChanged calls produce one resolution and one transform record | finalize | test | `AdvanceRoundCommandTests.Two_racing_calls_resolve_the_round_once` |
| a Provisional Recap read racing finalize_layer neither deadlocks nor errors | recap, finalize | test | RoundRecapParityTests.A_recap_read_does_not_wait_on_a_round_being_finalized |
| applies and records a flip at finalization | finalize | test | AdvanceRoundParityTests.An_unapplied_flip_is_recorded_and_flips_every_roll |
| applies and records a swap at finalization | finalize | test | AdvanceRoundParityTests.An_unapplied_swap_exchanges_high_and_low |
| applies and records a chosen-pair transform at finalization | finalize | test | AdvanceRoundParityTests.An_unapplied_chosen_pair_transform_applies_its_op |
| commits no-modifier-gain (Drip Tray) through finalize_layer | finalize | golden | `05-tea-maker-override-highest-modifier-no-gain` |
| commits a declared-number brewer (Inscribed Saucer) through finalize_layer, once | finalize | golden | `05-declared-number-tea-maker` |
| records a pending Round Replay (Time for Brew) through finalize_layer | finalize | test | AdvanceRoundParityTests.A_surviving_round_replay_is_recorded_as_pending |
| a tied Layer 0 advances to the Tie-Break Reroll Layer with the tied players | finalize | test | AdvanceRoundParityTests.A_tie_advances_the_layer_for_the_tied_players |
| layerRolled before the Layer is complete is a noop and opens no window | advance | test | AdvanceRoundParityTests.An_open_window_noops, .Finalize_with_no_window_noops, .A_missing_roll_holds_the_layer |
| Layer 0 with nobody eligible to react opens and finalizes within one layerRolled call | advance | test | `AdvanceRoundCommandTests.A_window_that_closes_on_the_spot_reveals_the_raw_rolls_then_the_result_at_one_version` |
| a Tie-Break Reroll Layer finalizes on its last roll with no reaction window | advance | test | AdvanceRoundParityTests.The_tie_break_layer_resolves_with_a_late_heist_moving_the_card |
| a Pending Spell Die resolved while the window is open leaves it open; the round resolves once the holders pass | advance, finalize | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |
| a Pending Spell Die resolved after the window closed triggers Layer finalization | advance, finalize | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |
| a Deferred Forced-Reroll Target set with no window opens the window (and, with no reactor, finalizes) | advance | test | AdvanceRoundParityTests.Pre_roll_transforms_attach_to_the_window_the_bridge_opens_and_are_shimmed |
| a deferred target set while a window already exists is a noop | advance | test | AdvanceRoundParityTests.An_open_window_noops, .Finalize_with_no_window_noops, .A_missing_roll_holds_the_layer |
| a stall-resolved Pending Spell Die at Layer 0 opens the reaction window instead of resolving directly | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| a stall-abandoned Deferred Forced-Reroll Target at Layer 0 opens the reaction window instead of resolving directly | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| stall exclusion at Layer 0 leads into the reaction window | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| stall exclusion at a Tie-Break Reroll Layer finalizes it with no window | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |

### `round-recap-rows.test.ts` (9)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| #407: a resolved round's rows carry the stored Resolution Summary, provisional false | resolve, recap | test | RoundRecapParityTests.A_golden_scenario_reads_the_same_before_and_after_it_resolves |
| #407: a warded flat modifier is a struck term and not in the total | resolve, recap | golden | `2-ward-blocks-modifier-cast` |
| #407: a redirected cast strikes the original target and lands on the new one | resolve, recap | golden | `1-redirect-retargets-modifier-cast` |
| #407: a Calami-Tea-floored 1 is not a nat 1 on the row | resolve, recap | golden | `3-calami-tea-floored-natural-1` |
| #407: a round with no summary (resolved before it existed) renders the degraded row | resolve, recap | test | RoundRecapParityTests.A_resolved_round_with_no_stored_summary_reads_the_same |
| #409: no Provisional Recap until layer 0 is complete, then a live dry run | recap | test | RoundRecapParityTests.A_round_with_nothing_rolled_is_not_provisional_and_reveals_nothing |
| #409: an unrolled Pending Spell Die holds the Provisional Recap back until its value lands | recap | test | RoundRecapParityTests.A_pending_die_or_a_deferred_target_holds_the_recap_back |
| #409: a spectator in the room (not in the round) reads the same Provisional Recap | recap | test | RoundRecapParityTests.A_spectator_in_the_room_may_read_and_nobody_else |
| #406: a spell-made layer-0 tie shows in every tied player's Reroll Chain | resolve, recap | golden | `4a-spell-modifier-creates-layer0-tie` |

### `round-replay.test.ts` (8)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| records a pending decision after a surviving Time for Brew resolves, and locks start_round | resolve | test | AdvanceRoundParityTests.A_surviving_round_replay_is_recorded_as_pending |
| confirm scraps the round to a clean generation-1 round and reverts the brewer's modifier gain | resolve, recap | test | RoundRecapParityTests.A_recap_reads_a_scrapped_generation_through_untouched |
| decline keeps the resolved round standing and clears the pending decision | resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| a countered Time for Brew never becomes a pending decision | resolve | golden | `5-replay-scrapped-generation-summary` |
| auto_decline_stalled_round_replays clears a decision left past the 5-minute window | resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| carries a negative roll-domain ward holder's layer-0 roll into generation 1 and emits a roll_frozen Trace step | resolve | golden | `5-replay-frozen-roller-step` |
| does not carry a roll over for 'Jinxed Biscuit (positive roll-domain)' | resolve | golden | `5-replay-frozen-roller-step` |
| does not carry a roll over for 'Eternal Steep (modifier-only)' | resolve | golden | `5-replay-frozen-roller-step` |

### `round-scoped-modifier-cards.test.ts` (3)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Bes-Tea sets the caster's modifier for the round only and leaves the cache untouched | resolve | test | `4a-set-modifier-overrides-sibling-flat`, `4a-flat-modifier-self-buff`; effect kinds composed the same way, recorded at cast time (slice 4) |
| Tea Leaf zeroes the target's modifier and adds the stolen amount to the caster's roll, for the round only | resolve | test | `4a-set-modifier-overrides-sibling-flat`, `4a-flat-modifier-self-buff`; effect kinds composed the same way, recorded at cast time (slice 4) |
| Spillage moves floor(m/2) from the target to the caster for the round only | resolve | test | `4a-set-modifier-overrides-sibling-flat`, `4a-flat-modifier-self-buff`; effect kinds composed the same way, recorded at cast time (slice 4) |

### `spell-active-effects.test.ts` (1)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Caffeine Crash composes into the modifier bucket for exactly its 2 remaining rounds, then expires | resolve | golden | `4a-carried-set-modifier-from-active-effect` |

### `stale-biscuit.test.ts` (1)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| traces the mark in its cast round as a next_draw mark | resolve | golden | `6-stale-biscuit-placed` |

### `stall-timeout.test.ts` (3)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| excludes a declared player who never rolls and resolves the round off the rest | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| a stall-excluded Reaction-card holder doesn't hold a reaction window open (issue #463) | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
| excludes a stalled tie-break reroller and resolves off the remaining tied players | advance | test | `LayerReadiness` reads `excluded_at` at Layer > 0; `A_tie_advances_the_layer_for_the_tied_players`. The exclusion is slice 7 |

### `suppressed-gain-base-modifier.test.ts` (3)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| Drip Tray (highest_modifier, no_modifier_gain) brewer keeps zero gain after admin_delete_round recompute | resolve | golden | `05-tea-maker-override-highest-modifier-no-gain` |
| Eternal Steep (block_earned_modifier) warded brewer keeps zero gain after admin_delete_round recompute | resolve | golden | `2-ward-block-earned-modifier-zeroes-gain` |
| a normal brewer's gain is unchanged by the recompute and still shows in the breakdown | resolve | golden | `05-default-pick-empty-trace` |

### `targeting-skip.test.ts` (5)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a Cloud of Cream holder is skipped as a lowest_gains_highest_modifier beneficiary; the next-lowest roller is lifted instead | resolve | golden | `4c-targeting-skip-excludes-holder` |
| a Cloud of Cream holder is skipped as the highest-modifier source; the lift value comes from the next-highest roller's composed modifier | resolve | golden | `4c-targeting-skip-excludes-holder` |
| with no Cloud of Cream, lowest_gains_highest_modifier still lifts the tied-lowest roller (control) | resolve | golden | `4c-lowest-gains-highest-modifier` |
| a Cloud of Cream holder is skipped by tea_maker_override 'highest_modifier'; the next-highest snapshot roller brews | resolve | golden | `05-highest-modifier-skips-cloud-of-cream-holder` |
| the flag does not change the default lowest-roll brewer pick or emit a skip step | resolve | golden | `05-default-pick-empty-trace` |

### `tea-cosy.test.ts` (7)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| the caster has no layer-0 roll; the round completes without it; the lowest roller brews | advance | golden | `05-tea-cosy-exempt-and-immune` |
| an override naming the caster can't make them brew: it falls through to the lowest roller | advance | golden | `05-brewer-immunity-override-falls-through` |
| the caster's own Loaf of Lipton can't make them brew either | advance | golden | `05-loaf-of-lipton-immune-caster-falls-through` |
| the immunity is gone next round: the caster rolls and can brew | advance | test | `ActiveEffectsTests`, `GoldenLivenessTests` |
| countered: no immunity and a late roll -- the caster rolls once the window closes and can brew | finalize, advance | test | RoundRecapParityTests.A_countered_exemption_stays_exempt_until_the_window_closes |
| every participant on Tea Cosy: resolved at close, immunity gives way to a Tie-Break Reroll among everyone | advance | golden | `05-tea-cosy-exempt-and-immune` |
| replay: the cast is gone -- the caster rolls normally and has no immunity | finalize, resolve | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |

### `tea-heist.test.ts` (10)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a plain steal moves the card at finalize -- not at cast, not on a Provisional Recap view | recap, finalize | golden | `6-heist-moved` |
| countered: nothing moves and the Trace says countered | finalize | golden | `6-heist-countered` |
| fizzles when the victim plays the targeted card before rolling | finalize | golden | `6-heist-fizzled-victim-played-first` |
| fizzles (not countered) when the victim counters with the targeted card itself | finalize | golden | `6-heist-countered` |
| a repeated finalize is a no-op and doesn't double-move | finalize | test | AdvanceRoundParityTests.A_resolved_round_noops |
| lands the loot as a keep-or-swap choice when the thief picked up a card mid-round | finalize | test | `A_heist_lands_as_keep_or_swap_when_the_thief_picked_up_a_card_mid_round` in `AdvanceRoundParityTests.Gaps.cs` |
| fizzles when the thief's hand has no free slot (held + keep-or-swap) | finalize | test | `CommitTests.A_thief_with_a_full_hand_fizzles_the_heist` |
| a Time for Brew replay returns the stolen card to the victim; Tea Heist stays spent | finalize | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| a replay sends the card back to the deck when the victim's hand has refilled both slots | finalize | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |
| a replay leaves the card alone once the thief no longer holds it | finalize | elsewhere | Scrap and replay are `confirm_round_replay`, not slice 2b; the replayed round runs through the goldens as any other |

### `tea-maker-override-modifier-gain.test.ts` (6)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a default-lowest brewer resolves with a null modifier gain and finalize_layer commits cups_made | resolve, finalize | golden | `05-default-pick-empty-trace` |
| a legacy no_modifier_gain override (Drip Tray) resolves with modifier gain 0 | resolve, finalize | golden | `05-tea-maker-override-highest-modifier-no-gain` |
| an override's modifier_gain is used as given and finalize_layer commits it to brewer_modifier_gain | resolve, finalize | golden | `05-tea-maker-override-prev-round-highest`, `05-loaf-of-lipton-skips-roll` |
| the 4-arg resolve_round write takes a modifier gain number: null is cups_made, 0 is none, else as given | resolve | test | Not ported on purpose: these write overloads go at #549 (`docs/port/recap-backfill-bridges.md`). `CommitTests` pins the one write |
| the boolean no-modifier-gain write stays as a compat alias | resolve | test | Not ported on purpose: these write overloads go at #549 (`docs/port/recap-backfill-bridges.md`). `CommitTests` pins the one write |
| a reserved mode (no card slice yet) stays out of the override contest instead of failing the round | resolve | test | `A_prev_round_highest_override_with_no_previous_round_stays_out_of_the_contest` in `AdvanceRoundParityTests.Gaps.cs` |

### `tea-party-revolt.test.ts` (4)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| holds layer 0 while the pick is outstanding; after the pick the chosen player brews | advance, finalize | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |
| finalize_layer reports the hold when the window is already closed | finalize | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |
| a stalled pick is dropped, and the default lowest roller brews | advance | golden | `05-tea-party-revolt-pick-abandoned` |
| stall enforcement abandons an outstanding pick and the round resolves | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |

### `tie-break-and-reroll.test.ts` (1)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| resolves a multi-layer tie (including a nat-1 tie) to a single brewer, off whichever layer it finally resolves on | resolve | test | `EvaluatePipelineTests.Tie_layer_*`, `AdvanceRoundParityTests.A_tie_advances_the_layer_for_the_tied_players` |

### `trace-snapshot.test.ts` (72)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| 05-default-pick-empty-trace | recap, resolve | golden | The golden itself |
| 05-tea-maker-override-highest-roll | recap, resolve | golden | The golden itself |
| 05-tea-maker-override-highest-modifier-no-gain | recap, resolve | golden | The golden itself |
| 05-tea-maker-override-prev-round-highest | recap, resolve | golden | The golden itself |
| 05-tea-maker-override-prev-round-highest-falls-through | recap, resolve | golden | The golden itself |
| 05-tea-maker-override-prev-round-highest-inert | recap, resolve | golden | The golden itself |
| 05-declared-number-tea-maker | recap, resolve | golden | The golden itself |
| 05-pg-tipped-condition-met | recap, resolve | golden | The golden itself |
| 05-pg-tipped-condition-not-met | recap, resolve | golden | The golden itself |
| 05-pg-tipped-not-met-earlier-override-stands | recap, resolve | golden | The golden itself |
| 05-tea-party-revolt-picked | recap, resolve | golden | The golden itself |
| 05-tea-party-revolt-pick-abandoned | recap, resolve | golden | The golden itself |
| 05-tea-party-revolt-abandoned-earlier-override-stands | recap, resolve | golden | The golden itself |
| 05-pg-tipped-compares-post-shim-rolls | recap, resolve | golden | The golden itself |
| 05-pg-tipped-redirected-onto-caster | recap, resolve | golden | The golden itself |
| 05-brewer-immunity-lowest-roller | recap, resolve | golden | The golden itself |
| 05-brewer-immunity-declared-number | recap, resolve | golden | The golden itself |
| 05-brewer-immunity-override-falls-through | recap, resolve | golden | The golden itself |
| 05-brewer-immunity-all-immune-tie | recap, resolve | golden | The golden itself |
| 05-earl-lowest-roller-next-lowest-brews | recap, resolve | golden | The golden itself |
| 05-earl-override-transfers-title | recap, resolve | golden | The golden itself |
| 05-earl-declared-number-no-transfer | recap, resolve | golden | The golden itself |
| 4a-flat-modifier-self-buff | recap, resolve | golden | The golden itself |
| 4a-courage-token-spend | recap, resolve | golden | The golden itself |
| 4a-spell-modifier-creates-layer0-tie | recap, resolve | golden | The golden itself |
| 4a-set-modifier-overrides-sibling-flat | recap, resolve | golden | The golden itself |
| 4a-modifier-multiplier-scales-snapshot | recap, resolve | golden | The golden itself |
| 4c-lowest-gains-highest-modifier | recap, resolve | golden | The golden itself |
| 4c-targeting-skip-excludes-holder | recap, resolve | golden | The golden itself |
| 1-contested-negate-succeeds | recap, resolve | golden | The golden itself |
| 1-contested-negate-fails-is-noop-step | recap, resolve | golden | The golden itself |
| 1-counter-of-counter-depth-2 | recap, resolve | golden | The golden itself |
| 1-redirect-retargets-modifier-cast | recap, resolve | golden | The golden itself |
| 1-nat1-backfire-reapplies-onto-reactor | recap, resolve | golden | The golden itself |
| 3-roll-flip-then-swap | recap, resolve | golden | The golden itself |
| 3-forced-reroll-adopted | recap, resolve | golden | The golden itself |
| 3-advantage-adopts-kept-high-die | recap, resolve | golden | The golden itself |
| 3-fixed-roll-pre-roll-kind | recap, resolve | golden | The golden itself |
| 3-roll-pair-transform-swap | recap, resolve | golden | The golden itself |
| 3-conditional-advantage-branch-advantage | recap, resolve | golden | The golden itself |
| 3-conditional-advantage-branch-none-noop | recap, resolve | golden | The golden itself |
| 2-ward-blocks-modifier-cast | recap, resolve | golden | The golden itself |
| 2-ward-blocks-roll-transform | recap, resolve | golden | The golden itself |
| 0-spell-copy-onto-apprentice-caster | recap, resolve | golden | The golden itself |
| 4b-persistent-modifier-transfer-rest-of-day | recap, resolve | golden | The golden itself |
| 4b-pre-bitter-leech-tick-synthesis | recap, resolve | golden | The golden itself |
| 3-pre-calami-tea-tick-warded | recap, resolve | golden | The golden itself |
| 3-calami-tea-floored-natural-1 | recap, resolve | golden | The golden itself |
| 5-replay-scrapped-generation-summary | resolve, recap | golden | The golden itself |
| 6-heist-moved | recap, resolve | golden | The golden itself |
| 6-marked-for-brew-placed | recap, resolve | golden | The golden itself |
| 6-marked-for-brew-redirected | recap, resolve | golden | The golden itself |
| 6-marked-for-brew-fizzled | recap, resolve | golden | The golden itself |
| 6-stale-biscuit-placed | recap, resolve | golden | The golden itself |
| 6-heist-countered | recap, resolve | golden | The golden itself |
| 6-heist-fizzled-victim-played-first | recap, resolve | golden | The golden itself |
| wild-1-room-reset | recap, resolve | golden | The golden itself |
| wild-2-persistent-plus-three-caster | recap, resolve | golden | The golden itself |
| wild-3-modifier-swap-pair | recap, resolve | golden | The golden itself |
| wild-4-table-forced-reroll | recap, resolve | golden | The golden itself |
| wild-5-high-low-modifier-swap-pair | recap, resolve | golden | The golden itself |
| wild-6-tea-maker-override-chosen | recap, resolve | golden | The golden itself |
| 1-brewmageddon-compelled-cast-and-forfeit | recap, resolve | golden | The golden itself |
| 05-loose-leaf-rolloff | recap, resolve | golden | The golden itself |
| 05-loose-leaf-two-player-inert | recap, resolve | golden | The golden itself |
| 05-loose-leaf-named-by-override | recap, resolve | golden | The golden itself |
| 05-loose-leaf-tied-second | recap, resolve | golden | The golden itself |
| 05-loose-leaf-holder-alone-second | recap, resolve | golden | The golden itself |
| 05-loaf-of-lipton-skips-roll | recap, resolve | golden | The golden itself |
| 05-tea-cosy-exempt-and-immune | recap, resolve | golden | The golden itself |
| 05-brew-iou-creates-debt | recap, resolve | golden | The golden itself |
| 05-brew-debt-round-paid | recap, resolve | golden | The golden itself |

### `ward-phase.test.ts` (13)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a positive-polarity modifier ward blocks a positive flat_modifier: the cast row stays, the effect is removed, and a warded step is emitted | resolve | golden | `2-ward-blocks-modifier-cast` |
| a negative-polarity modifier ward does not block a positive buff | resolve | golden | `2-ward-positive-blocks-raising-set-and-multiplier` |
| a set_modifier that lowers the target is negative-polarity and is blocked by a negative ward | resolve | golden | `2-ward-negative-blocks-lowering-set-and-multiplier` |
| block_earned_modifier ward on the selected brewer zeroes their tea-making gain | resolve | golden | `2-ward-block-earned-modifier-zeroes-gain` |
| a warded tied-lowest roller is excluded from lowest_gains_highest_modifier; an unwarded tied-lowest roller is still lifted | resolve | golden | `4c-warded-tied-lowest-not-lifted` |
| the warded Trace step carries blocked_cast_id / ward_cast_id / ward_card_name / would_be_before / would_be_after | resolve | golden | `2-ward-blocks-modifier-cast` |
| is idempotent: re-running with a ward yields the same outcome and Trace | resolve | test | `EvaluatePipelineTests.Evaluate_is_deterministic_and_leaves_the_snapshot_untouched` |
| a roll-domain ward cancels a reaction-window roll_swap with no mutation to rolls.value | resolve | golden | `2-ward-blocks-roll-transform` |
| a roll-domain ward does not un-apply an advantage recorded before it | resolve | golden | `2-ward-blocks-roll-transform` |
| resolve_round emits a warded step for an advantage warded off at submit_roll, over the un-inflated roll | resolve | test | `2-ward-blocks-roll-transform`; the marker is written at submit_roll, slice 3 |
| a negative-only roll-domain ward does not touch a static advantage: the second die is still drawn | resolve | test | `2-ward-blocks-roll-transform`; the marker is written at submit_roll, slice 3 |
| a negative roll-domain ward blocks a static disadvantage at submit_roll: no second die is drawn and a warded step is emitted | resolve | test | `2-ward-blocks-roll-transform`; the marker is written at submit_roll, slice 3 |
| a NULL rounds_remaining ward is unbounded and stays in the projection across resolve_round; tier-scoped dispel still ends it | resolve | test | `ActiveEffectsTests` |

### `ward-transfer-interaction.test.ts` (7)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| a ward on the losing side blocks both sides of a Chai-nge swap; the card is still spent | resolve | test | `A_ward_on_the_losing_side_blocks_both_sides_of_a_Chai_nge_swap` in `AdvanceRoundParityTests.Gaps.cs` |
| an unwarded Chai-nge swap still applies (control) | resolve | golden | `4b-persistent-modifier-transfer-rest-of-day` |
| the block is idempotent — a second resolve reproduces the caches and the Trace | resolve | test | `Phase4bTests` |
| a warded Tea Leaf target keeps their modifier and the caster gets no roll bonus | resolve | test | `A_warded_Tea_Leaf_target_keeps_their_modifier_and_the_caster_gets_no_bonus` in `AdvanceRoundParityTests.Gaps.cs` |
| a warded Spillage target keeps their modifier; an unwarded Spillage still moves floor(m/2) | resolve | test | `A_warded_Spillage_target_keeps_their_modifier` and `An_unwarded_Spillage_still_moves_half_the_targets_modifier` in `AdvanceRoundParityTests.Gaps.cs` |
| Bes-Tea against a block_copy holder resolves blocked — the caster's round modifier is unchanged | resolve | golden | `2-cast-time-ward-block-marker` |
| a Bitter Leech tick landing on a warded victim is skipped; a later tick after the ward expires still applies | resolve | test | `Phase4bTests.A_warded_tick_negates_the_pair_and_reverts_both_caches` |

### `yorkshire-terror.test.ts` (2)

| Test | RPC | Kind | C# equivalent |
|---|---|---|---|
| deferred target, no reactor: layer 0 holds until set_spell_cast_target, then the reroll lands (issue #325) | advance | test | AdvanceRoundParityTests.Each_hold_kind_noops_with_the_sql_reason |
| never-resolvable deferred target is force-negated by the stall timer as a recorded no-op (issue #325) | advance | elsewhere | Asserts stall enforcement (slice 7), which only calls the advance RPC afterwards; advance itself is covered by `AdvanceRoundParityTests` holds and `A_golden_scenario_advances_identically_in_both_engines` |
