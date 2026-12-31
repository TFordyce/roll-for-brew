# Roll for Brew

A daily-room dice game where players declare in, roll, and resolve ties to pick who brews.

## Language

**Admin**:
A player flagged administrator-capable in the database (`players.is_admin`, granted only via migration — no in-app grant path). Being an Admin is necessary but not sufficient to reach the Test Room; Admin Mode must also be enabled.
_Avoid_: superuser, staff.

**Admin Mode**:
A per-browser toggle (cookie-backed, set from Settings) that, for a flagged Admin, reveals the Admin entry point on the username badge and allows the Test Room route to render. Disabling it hard-gates the route itself, not just the link. Toggling it never writes to the database.
_Avoid_: dev mode, admin flag (that's `is_admin`).

**Test Room**:
A single persistent room (`rooms.is_test`), excluded from daily room assignment (`enter_todays_room`) and from every `stats_*` leaderboard view. Its `date` is null — a Test Room isn't day-scoped the way a real room is. Used to puppet-test multiplayer flows without touching real game data.
_Avoid_: sandbox, staging room.

**Test Player**:
One of a fixed, persistent seeded roster of players (`players.is_test`) that only ever appears in the Test Room. Never logged into directly — only ever puppeted by an Admin who is Acting As them.
_Avoid_: fake player, bot, dummy account.

**Acting As**:
The player identity an Admin is currently puppeting. Held server-side as a per-admin pointer, not a client-supplied value. `current_player_id()` — the single chokepoint every mutating RPC already calls for caller identity — only honors the pointer when the round/room being acted on is the Test Room; for any real room it silently resolves to the Admin's true identity regardless of the pointer.
_Avoid_: impersonating, switched user, puppet target.

**End Test Session**:
The Admin action that cascade-deletes the Test Room's rounds, rolls, spell casts, and active effects, zeroes every Test Player's accumulated `room_players.modifier`, and resets the caller's Acting As pointer back to themselves. Leaves the Test Room and its Test Players intact for reuse, with the roster looking like a freshly-seeded room.
_Avoid_: purge, reset, wipe.

**Modifier Adjustment**:
A one-off, signed, reasoned change any player can log against any player's `room_players.modifier` for today's room (`modifier_adjustments`, append-only — rows are only ever inserted or deleted on undo, never updated). Logged from Settings via `log_modifier_adjustment`, which derives the actor server-side and applies the delta immediately; the actor can undo only their own most-recently-logged adjustment, and only within 5 minutes of logging it, via `delete_modifier_adjustment`.
_Avoid_: modifier override, manual roll, correction (that conflates it with a spell effect).

**Brew Rating**:
A 1–5 star score a round's non-brewer participants may give the brewer's tea/coffee (`brew_ratings`, one row per rater per round, upserted on re-rating rather than versioned). Submitted and edited via `submit_brew_rating`, withdrawn via `withdraw_brew_rating` — both derive the rater server-side and are gated by the Rating Window. Only ever visible to the brewer as an aggregate average (`stats_brew_rating_all_time`/`_last_30_days`); individual scores are never exposed to the brewer, by RLS, not just by convention.
_Avoid_: review, feedback, score (ambiguous with roll/spell scoring).

**Rating Window**:
The period a round's Brew Rating stays submittable or editable: open from the round's resolution until the room's *next* round resolves, then permanently closed — no fixed timer, unlike Modifier Adjustment's 5-minute undo limit. Enforced server-side in `submit_brew_rating`/`withdraw_brew_rating` by checking the target round is still the room's most-recently-resolved one.
_Avoid_: rating deadline, grace period.

**Spell Card Rating**:
A 1–5 star score a player privately gives a catalog spell card (`spell_card_ratings`, one row per `(card_id, rater_player_id)`, upserted on re-rating, hard-deleted on withdrawal). Set from the card inspector in the rater's own Spell Collection via `rate_spell_card` / `withdraw_spell_card_rating`, both deriving the rater server-side. A card is rateable only when the rater has at least one non-negated cast of it in a resolved round of a non-test room; the rating row persists even if that eligibility later disappears (e.g. admin round deletion), and the inspector then shows the stars read-only. Unlike Brew Rating there is no in-app aggregate at all — no average, count, badge, or other-player view; RLS exposes a row only to its own rater. "Which spells are liked/disliked" is analysed straight off the table.
_Avoid_: spell review, spell feedback, spell score (ambiguous with roll/spell effect scoring).

**Usual**:
A player's saved default for how they take tea and how they take coffee — one row per `(player_id, drink_type)` in `usual_drinks`, holding a `milk` (Dairy/Oat/Soy/None), `sugar` (None/Sprinkle/Half Tsp/1 Tsp/1.5 Tsp/2 Tsp/3 Tsp), and `decaf` (boolean, default false) pick. Global, not room-scoped; written directly by the owning player under RLS, no RPC involved, matching Player Setting's shape. Tea and coffee are independent rows — a player can have one, both, or neither set, and each can be decaf independently of the other.
_Avoid_: preference, default order, profile.

**Order**:
A round participant's pick of tea or coffee for a specific round — one row per `(round_id, player_id)` in `orders`, upserted on re-pick via `submit_order`, which derives the acting player server-side and is gated by the Order Window. Decoupled from declaring in (ADR 0004): a player can Order before, after, or without declaring, and can change their Order any time the window is open. Its milk/sugar/decaf are never stored on the Order itself — the Menu reads them live from the player's current Usual (ADR 0003).
_Avoid_: selection, drink choice, declaration (that's declare-in).

**Order Window**:
The period a round's Order stays submittable or changeable: open from the round reaching `open` status all the way through `resolved`, then closes once the room's *next* round resolves — same closing rule as the Rating Window, but opening much earlier. Enforced server-side in `submit_order`.
_Avoid_: ordering deadline, grace period.

**Menu**:
The live, per-round list of who's ordered what: every participant who has an Order, their drink type, and their current Usual's milk/sugar/decaf — or an explicit "no preference set" marker when they've never set a Usual for that drink. A participant with no Order simply doesn't appear; there's no "no drink" row. Stays accurate after the round resolves, since it's always a live join (ADR 0003), never a snapshot. The `round_menu` DB view itself only joins `round_participants` × `orders` × `usual_drinks`; display names are joined in separately on the client against `round_participants`.
_Avoid_: drinks list, order summary, roster (that's the round's participant list).

**Participant**:
A player who has declared in to a specific round (`round_participants`, via Declaring In, Late Declare, or an admin Proxy Roll / Round Backfill). Being in the day's room is not enough — a room member who never declares in is not part of the round.
_Avoid_: player (too broad — any room member), roller (a Participant on a Brew Debt round doesn't roll).

**Tea Maker**:
The one Participant a round picks to make the drinks — `rounds.brewer_id` in code. Gains the round's **Modifier Gain**. Picked by the **Tea-Maker Precedence Ladder**.
_Avoid_: brewer in prose (fine as the code name), loser.

**Modifier Gain**:
What the Tea Maker adds to their modifier for making the round's tea (`rounds.brewer_modifier_gain`; `modifier_gain` in the resolver's output). Normally the round's cups made; an effect can set it to 0 (Drip Tray, an Eternal Steep ward) or to another number (e.g. double the cups made). In code, `null` means "the normal cups made", `0` means none, and any other value is used as given.
_Avoid_: no-modifier-gain (the retired yes/no), cups made (that's the default value, not the gain).

**Tea-Maker Precedence Ladder**:
The fixed order in which a round's Tea Maker is picked when several cards compete (ADR 0005, #425). The first rung that names someone wins:
1. **Declared number** — Inscribed Saucer's number matched by a roll.
2. **Tea-maker override** — the last cast wins. Its mode is one of `highest_modifier`, `highest_roll`, `chosen`, `prev_round_highest` or `conditional_chosen`; an override whose condition fails never enters. Last Drip (`prev_round_highest`) names whoever made tea in the previous round (#715). With no previous round, or if they aren't in this one, it can't be played; if they leave after it was played, it never enters.
3. **Loose Leaf roll-off** — applied once a Tea Maker is named, whichever rung named them. If the named player cast Loose Leaf this round, they and the second-lowest roller (ranked as in ADR 0014) go to a Tie-Break Reroll, and the lowest roll brews with the normal Modifier Gain. Everyone tied for second-lowest joins the roll-off; player id never breaks that tie. Players who can't be Tea Maker are skipped, except the Earl, who passes the title to the holder if they lose (#727). With no distinct second-lowest roller — a two-player round, or the holder alone is second-lowest — the card does nothing.
4. **Default** — the lowest roller (ADR 0014).

**Brewer Immunity** isn't a rung of its own. It filters every rung: an immune candidate counts as no match, and selection falls through to the next candidate. A round with a payable Brew Debt skips the ladder entirely. Cloud of Cream's targeting skip isn't part of the ladder: it only steers the `highest_modifier` override's pick, and doesn't interact with the other override modes.
_Avoid_: override order, brewer priority.

**Brewer Immunity**:
A Participant who can't be Tea Maker (a `brewer_immunity` active effect). The Last Cuppa grants it for the rest of the day, and no card can get past it or dispel it; the **Earl** title grants it until the title passes on or is dispelled; Tea Cosy grants it for the one round it is cast in, and a dispel can end it. If every Participant is immune and no override lands, immunity gives way to a Tie-Break Reroll among them all.
A card that makes someone brew can't be aimed at an immune player, and can't be played when it has nobody else to act on (#727). The Earl can still be forced.
_Avoid_: exempt (that's Roll Exemption — not rolling, which is separate), protected, warded (wards guard values, not the brew).

**Earl** (Earl of Earl Grey):
The one Participant in a room holding the Earl title, a dispellable **Brewer Immunity** that lasts the rest of the day. There is only ever one Earl: casting the card while someone else holds the title takes it from them. A tea-maker override that names the Earl forces tea on them: the title passes to that override's caster, and the ex-Earl brews. A declared number is never a force; it just skips the Earl. An Earl who is also immune for another reason, or who cast the override themselves, is simply skipped. The title only moves when the round is finalized, never on a Provisional Recap, and a round replay scrap hands it back.
_Avoid_: earldom, lord.

**Brewer Candidate**:
A Participant the Tea-Maker Precedence Ladder may name as Tea Maker — today, anyone without **Brewer Immunity**. Every rung asks the same question (`_rr_is_brewer_candidate`); a non-candidate counts as no match and selection falls through. Tea Cosy needs no rule of its own: it grants Brewer Immunity for the round. Roll Exemption doesn't: an exempt player is still a candidate, just never picked by a roll-derived rule since they have no roll. The Earl is simply immune (a force on them is a title transfer, not a candidacy rule).
_Avoid_: eligible player, valid target (that's spell targeting).

**Brew Debt**:
The obligation the Brew IOU card leaves on its caster — the **Debtor** — once its target has actually been made Tea Maker by it: the Debtor must be Tea Maker on their next round as a Participant, and on that round nobody rolls. Stays owed across days until paid; a round where the Debtor is immune to being Tea Maker is played normally and leaves it owed.
_Avoid_: IOU (that's the card), forced brew (that's any tea-maker override).

**Carried Effect**:
A multi-round card effect (`duration_rounds` > 0) that follows its target Participant into later rooms and days, ending only once the target has taken part in enough rounds (see **Participation Clock**), not when the day's room ends or when rounds pass without them. Cast in one room, it is applied by the resolver to the target's rolls in whichever room they next play, and can be dispelled from any of them. Only the effect carries: the target's `room_players.modifier` still starts each day at 0. Never crosses between the Test Room and a real room. Rest-of-day effects (no duration, such as The Last Cuppa or the Earl title) are not Carried Effects; they stay in their day's room.
_Avoid_: persistent effect (in code `persist` means rest-of-day), cross-day effect, sticky effect.

**Participation Clock**:
A player's count of resolved rounds they have taken part in (a `round_participants` row), across rooms, in `rounds.started_at` order. It times every Carried Effect, Marked for Brew's window and the Courage Token's window. A round the player joined but never rolled in (a Roll Exemption, Tea Cosy or Brew Debt round) still counts; a round they sat out does not.
_Avoid_: round clock, room clock (the old room-wide count of every resolved round).

**Layer**:
A round's roll attempt number, starting at 0 (`rounds.current_layer`, `rolls.layer`): layer 0 is the original roll, layer 1+ is a Tie-Break Reroll, or a Swap or Tea-Maker Roll-off where the card's cast marks it as one. Advantage/disadvantage spell effects are scoped to layer 0 only.
_Avoid_: round (a round can span several layers), attempt, phase.

**Swap Roll-off**:
A roll-off that decides who a `roll_swap` (Dunkin Disaster) swaps when players tie for highest or lowest roller (by total, as it stood when the card was played); player id never breaks that tie (#707). Whoever rolls higher wins: the lowest roll among the tied highest takes the low die, and the highest roll among the tied lowest takes the high die. It compares bare d20s, and only the players still tied on the deciding roll go again. It is held once the reaction window has closed, after any forced reroll and flip, on a Layer of its own that `cast_inputs.swap_rolloffs` marks; the highest end is settled first. It names no Tea Maker: the swap is then applied to the Layer 0 rolls and the round resolves from them. A player who has not rolled after 3 minutes has their d20 rolled for them rather than being excluded. A nat 1 or nat 20 in the roll-off earns a Pending Spell Draw as any roll does, including one rolled for a missing player. If everyone is on the same roll there is nothing to swap, so no roll-off.
_Avoid_: tie-break, Tie-Break Reroll (that one decides who brews), Loose Leaf roll-off.

**Tea-Maker Roll-off**:
A roll-off that decides who a `highest_roll` (Topsy-Tea) or `highest_modifier` (Drip Tray) override names when players tie for its pick; player id never breaks that tie (#709). `highest_roll` names the highest roller (ADR 0014). The lowest bare d20 makes tea. Otherwise it follows the Swap Roll-off's rules: only the players still tied on the lowest roll go again, a missing roll is made after 3 minutes, and a nat 1 or nat 20 earns a Pending Spell Draw. Only the override that wins the ladder can cause one. Players that override can't pick (immune, or skipped by Cloud of Cream) don't join, but the Earl does, and passes the title on only if they lose. It is held on a Layer of its own that `cast_inputs.tea_maker_rolloffs` marks; the round then resolves from Layer 0 with the card's own modifier gain, and Loose Leaf can still answer whoever it names. Last Drip never causes one: it looks back at a round that is already settled. Broken Biscuit holds one too, when players tie for lowest: whoever rolls lowest gets its bonus (#716). So does Tea Party Revolt: whoever rolls lowest chooses who makes tea (#717). Inscribed Saucer holds one when several players rolled its number, and Wild Brew Surge's 5 when players tie for the highest or lowest modifier (#725); for the lowest modifier it's the highest roll that wins.
_Avoid_: tie-break, Swap Roll-off, Loose Leaf roll-off.

**Highest roller / lowest roller**:
Whoever has the highest or lowest total (d20 plus modifier) on Layer 0. A nat 20 beats and a nat 1 loses to any other roll, whatever the modifiers, and matching naturals tie. A die a card reduced to 1 is not a nat 1 (ADR 0014).
_Avoid_: highest die, winner, loser.

**Tie-Break Reroll**:
A reroll forced when two or more players tie for lowest at the current Layer. It compares bare d20s: modifiers, spells and reactions don't apply at any layer above 0 (ADR 0014).
_Avoid_: tie-break (ambiguous between the event and the whole resolution phase), reroll (too generic — doesn't imply the spell/reaction exemption).

**Layer finalization**:
The moment a Layer's outcome becomes final: its rolls are locked in, the roll-input transforms (forced reroll, flip, swap, chosen-pair) are applied, the resolver runs, and the result — a brewer, or a Tie-Break Reroll into the next Layer — is committed and revealed. Layer 0 finalizes only once its reaction window has closed and nothing is still pending (no unresolved Pending Spell Die, no unnamed Deferred Forced-Reroll Target, no outstanding Revolt Pick); a Layer above 0 has no reaction window and finalizes as soon as every expected roller has rolled. A Swap or Tea-Maker Roll-off pauses Layer 0 there, and Layer 0 finalizes once the roll-off is settled. Happens exactly once per Layer, and never while that Layer's reaction window is open — resolving a pending die only unblocks it.
_Avoid_: reaction-window finalize (Layers above 0 finalize with no window), resolve (that's the resolver's pure evaluation, which can also run without finalizing — e.g. a Provisional Recap).

**Reroll Chain**:
A player's ordered sequence of rolls across a round's Layers, from the original layer-0 roll through every Tie-Break Reroll that followed it. Rendered in `RoundReveal` as a nested, indented row per layer.
_Avoid_: reroll history, layer history (that's the raw `get_round_layer_history` data this is built from).

**Dice Table**:
The strip along the bottom of the room where a round's dice land — drawn over the pixel-art scene's plank, above the room's cards, and reserved while a reveal is showing so no card sits under a die. Presentation only: it never decides a result and it is not the record of one. The reveal row stays the readable, accessible source of every value, and a die is only ever the flourish that confirms it.
_Avoid_: tray, overlay, dice layer, dice area.

**Dice Table Slot**:
One participant's resting place on the Dice Table, assigned from a canonical `playerId`-sorted participant order so every client lays the same round out identically whatever order the roster arrived in. Slots are collision-free; a landing die may carom off the dice already sitting in the other slots but always settles into its own, which is what keeps its value from moving after it is shown.
_Avoid_: position, anchor (that's the backdrop props' fixed points), lane.

**Shared Dice**:
Every revealed layer-0 roll's die, thrown on every client at the reveal. Derived, never transmitted: the throw is a pure function of `(roundId, layer, playerId)` and of the round's Dice Table layout, which each client derives from the same participant list. On a given screen the roller's own die and every other die for that roll take the identical path and rest in the same slot; the only variation between clients is the table geometry their viewport can show, so a phone and a wide desktop can carom differently. Each roll plays exactly once per client per reveal — a duplicate reveal message, a room-view refetch or a late join never replays one. Manual and Proxy Roll dice are Shared Dice too; only the viewer's own die may be click-to-dismiss.
_Avoid_: broadcast dice, mirrored dice, synced physics, replay.

**Own Die Landing**:
The per-browser, cookie-backed preference for when the viewer's own die lands: early, as soon as their own value reaches them (the default), or held so it lands with the Shared Dice at the reveal. It changes only the viewer's own die timing — never whether Shared Dice play, and never another client's view.
_Avoid_: dice speed, animation preference, roll animation setting.

**Modifier Jitter**:
A purely visual cue on `RollCalculation`'s modifier term: a shake animation that fades in once a player's live `room_players.modifier` crosses +8, intensifying to full at +14. No DB backing — display-only. Thresholds are provisional, pending player feedback.
_Avoid_: danger cue, warning animation.

**Admin Round Deletion**:
An admin-gated, reason-required hard delete of a round (`POST /rounds/{roundId}/admin-delete` in the C# API; SQL `admin_delete_round` until #564) that also reverts the round's `brewer_modifier_gain` from the brewer's modifier before deleting. Logs to its own append-only, service-role-only audit table (`admin_round_deletions`) with no in-app viewer.
_Avoid_: undo, purge, admin undo.

**Admin Adjustment Deletion**:
An admin-gated, reason-required hard delete of a Modifier Adjustment (`admin_delete_modifier_adjustment`) that bypasses Modifier Adjustment's own actor-only/5-minute-undo limits — any admin can delete any adjustment, regardless of who logged it or when. Logs to its own append-only, service-role-only audit table (`admin_modifier_adjustment_deletions`) with no in-app viewer, distinct from the player-facing `modifier_adjustments` log itself.
_Avoid_: undo (that's the player's own `delete_modifier_adjustment`), purge, admin undo.

**Modifier Breakdown**:
A room-scoped readout (`get_modifier_breakdown`) splitting a player's live modifier into its three durable sources — cups made as brewer, logged Modifier Adjustments, and the Spell Modifier Delta (`spell_effects`). Since #311 made `room_players.modifier` a log-derived cache (`base + spell_delta`), the three sums reconcile to it for every player a persistent modifier transfer/spend has touched. Readable by any authenticated player, not just the subject.
_Avoid_: modifier history, modifier audit (implies a per-event ledger it doesn't keep).

**Spell Modifier Delta**:
The rest-of-day spell half of a player's `room_players.modifier` (issue #311, spec §9): the per-player sum of every non-negated `persistent_modifier_transfer` / `persistent_modifier_spend` Cast Log delta in the room, re-derived by the resolver each run (`Rules.SpellModifierDelta`, C# since #672 dropped `_rr_spell_modifier_delta`) and surfaced as the Modifier Breakdown's `spell_effects` column. Round-scoped modifier effects (Bes-Tea, Tea Leaf, Spillage) are **not** in it — they revert at round end via `composeModifier`.
_Avoid_: spell modifier (ambiguous with a round-scoped effect), modifier bonus.

**Pending Spell Draw**:
A player's earned-but-undrawn card slot after rolling a natural 1 or 20 (`pending_spell_draws`, one row per `(round_id, player_id)`). Recorded immediately at roll time via `record_pending_spell_draw`, regardless of round status — resolved later, in-app or against the physical deck, via `draw_pending_spell_card`/`draw_pending_spell_card_manual`. Never expires and is never voided by a later round resolving; a player who doesn't act can accumulate more than one across different rounds.
_Avoid_: pending draw (ambiguous with a keep-or-swap decision), spell trigger.

**Spell Draw Window**:
The gate on when a Pending Spell Draw's choice prompt (`SpellDrawChoicePanel`) is shown to the player who earned it: never before the earning round reaches `resolved` or `cancelled` (issue #248) — unlike the Rating/Order Windows, this window only ever opens, it never closes. Gates the prompt's *render* only; `record_pending_spell_draw` itself is ungated and always fires the instant the crit lands. Since `getActiveRound` never returns a `resolved` round, the prompt can't hang off `activeRound` — it's driven by its own query for the caller's oldest outstanding Pending Spell Draw, mirroring how `getMyRateableRound` looks up a resolved round independently of `activeRound`. When more than one Pending Spell Draw is outstanding, shown oldest-first, one at a time, with a count of others waiting.
_Avoid_: draw window (ambiguous with drawing from the deck itself), draw gate, resolution gate.

**Pending Spell Die**:
A `dice_modifier` spell effect (Six Sugars' 1d6, Cold Tea's and Slipped Spoon's 1d4) cast but not yet given its value — `spell_casts.effect_kind = 'dice_modifier'` with no `cast_inputs.dice_roll` key yet (issue #252; the sentinel was `resolved_value IS NULL` until that column was dropped in issue #312). Replaces the old behavior of resolving the die with a synchronous, player-invisible `random()` call at cast time: the card is still consumed and the cast row still created immediately, but the affected player now supplies the value afterward via `resolve_pending_spell_die_in_app`/`_manual`, offered the same in-app/manual/both choice their Roll Input Mode already gives the main d20 roll. While one is outstanding, a round's Layer 0 isn't complete, so Layer finalization can't run — resolving with the effect silently worth 0 would be wrong, not just incomplete. Giving the die its value only lifts that hold; the round then advances from wherever it stands: if Layer 0's reaction window hasn't opened yet it opens now, if it is still open it finishes normally (a die resolved mid-window never cuts reactions short), and if it has already closed Layer finalization runs. No new timeout guards this: a pre-roll cast (Cold Tea/Slipped Spoon) still outstanding once the existing 5-minute closed-round stall timer fires is auto-resolved by `resolve_stalled_pending_spell_dice`, the same timer's own branch, not a separate clock, and the round then advances exactly as if the player had rolled it — into the reaction window as usual; a Reaction-cast one (Six Sugars) rides the reaction window's own existing recovery instead.
_Avoid_: pending roll (ambiguous with the main d20 roll itself), dice roll gate.

**Deferred Forced-Reroll Target**:
A pre-roll `forced_reroll` cast (Yorkshire Terror, or a WILD/TABLE fan-out) armed before its target was a round participant — `spell_casts.effect_kind = 'forced_reroll'` with `target_pending = true`, `target_player_id` null, no `reaction_window_id` — filled in by `set_spell_cast_target` after `close_round` (issue #325). Same Layer 0 completeness hold as a Pending Spell Die: Layer 0 isn't complete while one is outstanding, so Layer finalization can't run, because finalizing now would silently drop the reroll — the cast never attaches to a reaction window, so finalization's forced-reroll step never reaches it and it never records a `cast_inputs.roll_transform` for `resolve_round` Phase 3 to adopt. Once the caster names the target the hold lifts and the round advances: Layer 0's reaction window opens for the first time, and opening it attaches the no-longer-pending cast, so the nobody-holds-a-Reaction path (the window closes on the spot and Layer finalization runs) reaches the same end state as the reaction-window-stays-open path. Naming some other deferred target while the window is open re-drives nothing. Terminal outcome for a target the caster never names: the existing 5-minute closed-round stall timer force-negates the cast via `resolve_stalled_pending_forced_reroll_casts` (the same timer's own branch, not a new clock), leaving it a recorded no-op (`negated`, `cast_inputs.deferred_target_abandoned`) with no `roll_transform`; the round then advances as usual — into the reaction window, then Layer finalization off the un-rerolled rolls.
_Avoid_: pending target (that's any deferred OPPONENT/PLAYER cast, `get_my_pending_casts`), deferred cast (broader — a deferred modifier or advantage cast has no layer-0 hold).

**Revolt Pick**:
Tea Party Revolt's choice of who makes tea (issues #430, #717). The card is a table-wide `chosen` tea-maker override cast with no target (`effect_params.picker = 'lowest_roller'`). The choice comes after the reaction window closes and every reroll, flip and swap is applied. The **Revolt Picker** is then the lowest roller (ADR 0014), after a Tea-Maker Roll-off if players tie, and nobody else can choose. The round stops there: the cast is stamped `cast_inputs.revolt_picker` and `revolt_pick_since`, and advancing reports the noop reason `revolt_pick_pending`. Nobody is asked if a later override wins, or if the card was cancelled. Making the pick raises `revoltPickMade`, and the round resolves on the same dice. A pick not made within 5 minutes is abandoned: the cast is negated and stamped `cast_inputs.revolt_pick_abandoned`, it leaves a no-op Trace step (`override_reason` `pick_abandoned`), and the default pick stands.
_Avoid_: revolt target (it isn't the caster's to name), deferred target (that's `set_spell_cast_target`, the caster's own).

**Skip vote**:
How the table stops waiting on eligible Reaction-card holders who haven't passed an open reaction window (issue #411; migration 0114). Once 30 seconds have passed since the current poll round started, any active Layer 0 participant who isn't being waited on (already passed this poll round, or not eligible to react) can vote to skip. At ⌈n/2⌉ votes out of all active Layer 0 participants, everyone still being waited on is auto-passed straight away and the window closes as if they had passed. Votes are final and belong to one poll round: a chained Reaction cast resets both the votes and the 30-second clock. Being skipped costs the holder nothing (they keep the card) — unless Brewmageddon compelled them to play it, in which case they Forfeit it — and the Round Recap names who wasn't heard from. Backstop when the vote can't pass (the players being waited on are a majority) or nobody votes: the existing 5-minute stall timer auto-passes the same players, counting from the start of the latest poll round, not `closed_at`. Distinct from the #387 recovery, which only closes a window with zero eligible holders.
_Avoid_: timeout (the vote is the fast path; the stall timer is the backstop), force-close, kick.

**Roll Exemption**:
A round participant who, by casting a card that says so (Loaf of Lipton, Tea Cosy), genuinely doesn't roll Layer 0 this round — no die, and no stand-in value (issue #393). Unlike Steady Hand, whose "skip your roll" is honoured in spirit only (the player still rolls and the value is forced), an exempt player has no roll at all, so the card alone decides their fate: they can't be picked by any roll-derived rule, only named by one that chooses a player. That includes Last Drip, which reads the previous round's rolls: an exempt previous winner is passed over and the next-highest previous-round roller is named instead (#470). Still a full participant (cups, Order, ratings, reactions), and only Layer 0 is exempt — a Tie-Break Reroll is rolled normally. If the exempting card is countered, the whole card is gone and the player rolls late, once the reaction window has closed; a countered player who never rolls is treated like any other stalled roller. Doesn't survive a Round replay's clean slate.
_Avoid_: exclusion / excluded (that's the stall timer dropping a player who didn't roll, `excluded_at`), sitting out, skip (Steady Hand's in-spirit skip is not an exemption).

**Late Declare**:
Declaring in for a round after it has already closed (issue #246) — narrower than ordinary Declaring In, which only works while a round is still `open`. Allowed only in the gap between `close_round` and the round's first submitted roll: once any roll exists for the round, the window is gone. A separate RPC (`declare_in_late`) from `declare_in`, not a relaxed check on it — same one-RPC-one-purpose split as `declare_in`/`withdraw_declaration`. Surfaced on the initial page as an "Add me in!" button, reusing the ordinary declare-in button's placement and behavior, shown only while the caller is eligible. Broadcasts `room-changed` so both the open-round roster and (newly) `RoundReveal` pick it up, and so any OPPONENT/PLAYER Action card still holding a deferred (`null`) target re-renders with the new player as a choosable target; a cast whose target is already set is not reopened.
_Avoid_: late join (collides with entering the Room itself, `enter_todays_room`), late add, retroactive declare.

**Proxy Roll**:
An admin-only action (`admin_proxy_roll`) that folds a player who's physically present at the table but hasn't opened the app that day into a genuinely live round, entering the value they read out loud on their behalf (issue #273). Distinct from Late Declare — that requires the player to already have a `room_players` row; this implicitly creates one, no prior login required. Eligible in the same window as Late Declare (round `open`, or `closed` with no rolls yet), extending the Test-Room-only `submit_roll_as`/`submit_manual_roll_as` (migration 0029) pattern to real rooms. The player becomes a full participant — normal modifier math, spell casting, a genuine reaction window — and the roll itself is flagged `rolls.entered_by_admin` so round history shows it as admin-entered without casting doubt on the value. No safeguard against duplicate entry, same as other admin tools (`admin_delete_round`).
_Avoid_: manual roll (ambiguous with a player's own manually-entered value), roll for others (that's the underlying Test Room mechanic this extends), backfill (that's Round Backfill, #274 — a whole round nobody logged into the app for).

**Round Backfill**:
An admin-gated, same-day-only bulk action (`admin_backfill_round`) that records an entire round nobody ever opened the app for — every participant's roll, and any tie-break reroll layer in full, entered up front in one transaction rather than replayed live. Distinct from Proxy Roll (`admin_proxy_roll`), which folds one absent-but-present player into an already-live round; here there's no live round at all. Spell casting is out of scope: only the roll-off/tie-break mechanics are replayed, reusing `advance_round_layer`/`resolve_round` unchanged so the result is indistinguishable from a live round's final shape. Implicitly creates each participant's `room_players` row for today, same as Proxy Roll. Shares Proxy Roll's per-roll `rolls.entered_by_admin` provenance flag, plus its own round-level `rounds.backfilled_by`/`backfilled_at`, surfaced on `/stats` as `stats_room_rounds.backfilled`.
_Avoid_: proxy roll (that's the single-player, live-round mechanic), retroactive round, manual round entry.

**Effect Kind**:
The classification of a single spell effect — one of the authoritative values on `spell_card_effects.effect_kind` (e.g. `flat_modifier`, `advantage`, `forced_reroll`, `roll_swap`, `tea_maker_override`, `contested_negate`). A catalog card maps to zero or more effects, each with its own kind, target role, params, and ordinal; the kind is what decides how the resolver applies it.
_Avoid_: effect type, spell type, effect_params (that's the per-effect config, not the classification).

**Cast Log**:
The append-only record of every spell cast in a round — `spell_casts` (one row per effect of a cast) plus the `spell_active_effects` it promotes. Under ADR 0005 (rebuild in progress) it is the authoritative input to round resolution: a round's outcome is a pure, deterministic function of its rolls, its Cast Log, and active effects, with nothing applied by side-effect that can't be reconstructed from the log.
_Avoid_: cast history, spell audit, effect log.

**Resolution Trace**:
The ordered, structured record a rebuilt `resolve_round` emits (ADR 0005) — one step per applied effect, carrying its kind, source cast, target, and before/after values. The game resolves the round from it, and the player-clarity surface renders it directly; there is no second explanation path.
_Avoid_: roll calculation (that's the current per-player display), effect breakdown, resolution log.

**Round Recap** (a.k.a. **the Ledger**):
The player-clarity surface over the Resolution Trace (#314) — the primary content of `RoundReveal` whenever a round has ≥ 1 cast. A tap-to-filter **cast strip** (one chip per cast, state `armed → on-stack → resolved{applied/negated/redirected/blocked/backfired/no-op}`) above a flat, **Recap-phase**-grouped list of step rows in resolution order. A round with no casts shows no Recap at all. Rendered from one pure function; room history re-renders past rounds with the same one.
_Avoid_: round summary, effect breakdown, roll calculation (the per-tile display, which stays).

**Resolution Summary**:
The per-player final values the resolver settled on for a round's Layer 0 — each participant's final roll, roll-time modifier, composed modifier, total, and nat-1/nat-20 standing — recorded beside the Resolution Trace, never re-derived by the app. It is what a player's roll row and badge show; the Trace steps targeting that player are the terms that explain it.
_Avoid_: roll calculation (that's the per-tile display that renders it), final scores, outcome (that's brewer vs tie, or a Loose Leaf roll-off).

**Provisional Recap**:
The Round Recap and Resolution Summary as they would stand if the round resolved right now — a non-persisting run of the same resolver, shown while Layer 0's rolls are in but the round is still live (typically during the reaction window). Reactions and roll transforms still to come can change it; it becomes the real Recap only when the round resolves.
_Avoid_: preview (bare), projected outcome, draft recap.

**Recap phase**:
The band a Recap step falls in — `Before the roll`, `Reaction window`, or `Outcome` — derived from the source cast's window, not from Layer. Headers follow resolution order and repeat whenever the phase changes, so `Reaction window` can appear twice in one Recap. Distinct from **Layer** (tie-break reroll depth), from a cast's own pre-roll/reaction timing, and from the **Resolver pipeline** (the resolver's internal phases).
_Avoid_: phase (bare — always qualify as "Recap phase", vs "resolver phase"), stage, band, layer.

**Resolver pipeline**:
The ordered internal phases `resolve_round` runs to produce a layer-0 outcome (ADR 0005, ADR 0006) — Effect Invocation (0a/0b), Cast-Log resolution (1), ward projection (2), roll-input accounting (3, with a `3-pre` tick-synthesis sub-phase), modifier composition (4a/4b), brewer selection (5). Sub-phases accrete under a number as rules land; `resolve_round`'s own `comment on` carries the current authoritative list. An internal authoring structure — the phase headers in the function body — not a surface anything renders. Distinct from **Recap phase**, the player-facing display banding (`Before the roll` / `Reaction window` / `Outcome`): a resolver phase does not map one-to-one to a Recap phase, and the two must never be conflated.
_Avoid_: phase (bare — qualify as "resolver phase" or "Recap phase"), resolver stage, resolution phase (ambiguous with Tie-break resolution).

**Round replay** / **generation** / **scrapped attempt**:
Time for Brew (`effect_kind = 'round_replay'`, spec #302 §11, ADR 0005) scraps a just-resolved round and replays it as a fresh round from Layer 0 — not a recompute. `rounds.replay_generation` counts the passes: generation 0 is the original attempt, generation 1 the replay. `ReplayScrap.Scrap` (C#; SQL `_rr_scrap_round` until #672) snapshots each scrapped generation's Recap payload (its Resolution Trace, brewer, rolls, tie-break layers) into `rounds.scrapped_generations` before deleting its rows. The **canonical view is generation 1**, headlined normally; each **scrapped attempt** hangs above it in a collapsed disclosure holding that generation's own Round Recap and its own nested reroll rows, kept separate from generation 1's Layers. The scrap is a labelled boundary between two Recaps, not a Trace step.
_Avoid_: pass (say "generation"), redo/rerun, do-over, replay layer (Layer is tie-break depth, not a generation).

**Effect Invocation**:
The three cards whose whole point is running *another* card's effect (spec #302 §10, ADR 0005): **Saucerer's Apprentice** copies a cast already on the reaction stack (the copy re-rolls its own RNG and resolves on the Apprentice caster; the original still resolves on its own target), **Genie in the Teapot** names a non-Epic Action card whose sole edition instance is `in_deck` and resolves its effect as if played (the named instance is never moved — ethereal), **Brew-merang** seizes another player's cast so it resolves on its own caster. The invoking `spell_casts` row carries only a pointer in `cast_inputs` (`copied_cast_id` / `invoked_card` / `seized_cast_id`); `resolve_round` derives the extra effect. Invocation is whole-cast — every effect row of the source or none — and invocation cards cannot invoke each other.
_Avoid_: effect copy (that's just Saucerer's), spell steal, replay (that's Round replay).

**Seize** (Brew-merang):
A resolver-derived outcome on a *seized* cast — its effects retargeted to its own caster, every original target dropped (a multi-target cast collapses to just the caster). Dice cards and lasting effects move too, and a card that needs two players then does nothing (#722). Derived inside the same recursive, memoised negate fixpoint as `negated` (#308): countering the Brew-merang undoes the seize; Brew-merangs seize Brew-merangs to any depth. Recorded as `spell_casts.seized_by_cast_id` on the seized cast, written by `resolve_round` only. A `block_copy` ward (Bag for Life) on the seized cast's caster blocks the seize — the Brew-merang is still spent, outcome `blocked`.
_Avoid_: redirect (that's the reactor's own exposure onto the original caster), steal, negate.

**Draw Redirect** (Marked for Brew, Stale Biscuit):
A one-shot mark on a target player that diverts one future card draw to the marker (the **beneficiary**). It fires at one of two moments. **Crit time** (Marked for Brew): the target's nat 1/20 Pending Spell Draw is earned by the beneficiary instead, within the target's next 5 rounds as a participant, never the round it was cast in. If the beneficiary already has a Pending Spell Draw that round, the redirect **fizzles**: the mark is spent and the target keeps their own draw. **Draw time** (Stale Biscuit): the target still draws, by any route, but the card lands in the beneficiary's hand, as a keep-or-swap choice if they already hold a card (never a nat 1 forced swap: the beneficiary did not roll). No time limit; it is live once the round it was cast in has resolved. If the beneficiary's hand is full (a card held and a keep-or-swap pending), the redirect fizzles and the target keeps the card. One crit can fire both kinds: Marked for Brew hands the draw to its beneficiary, whose own Stale Biscuit mark can then send the card on. The mark is **spent** when it fires. A round replay does not restore a spent mark, because the redirected draw it paid out survives the scrap too. Oldest mark fires first. An **admin allocation is not a draw** (issue #471), so it does not fire a Stale Biscuit mark unless the admin chooses the beneficiary option: allocating to a target with a live mark warns first, then the admin gives the card to the target anyway (the mark stays live), cancels, or gives it to the beneficiary. That last choice counts as the draw: the card lands as a draw would, the mark is spent, and it fizzles the same way on a full hand.
_Avoid_: steal (that's Heist), curse, seize (that's Brew-merang).

**Heist** (Tea Heist):
Moving the victim's single held card into the thief's hand. The card is pinned at cast time, but it only moves when the round is finalized (never on a Provisional Recap) and the Tea Heist cast was not countered. If the thief has drawn since casting, it arrives as a keep-or-swap choice. If the thief's hand is completely full, the Heist fizzles. If the victim has already played that card, the Heist **fizzles**. A round replay scrap sends the card back to the victim, as long as the thief still holds it. The Tea Heist card is spent either way.
_Avoid_: steal (reserved for modifier steals — Tea Leaf, Spillage), transfer, draw redirect.

**Chosen-pair roll transform** (`effect_kind = 'roll_pair_transform'`):
The eager-shim primitive (Tier A #2, spec #302 §12, ADR 0005) behind **Brew-tal Swap**, **Stir the Pot**, **Steaming Mug Bond** and **Tea for Two** — it generalises `roll_swap` past the automatic highest↔lowest pick to a caster-named pair, with `effect_params.op` one of `swap` (exchange the pair's rolls), `min` (both take the lower of the two) or `max` (both take the higher). The pair is `cast_inputs.pair` (two player ids); like the other roll-input kinds it runs at Layer finalization (`apply_roll_pair_transform`, resolution order 5 — after `roll_swap`, so "flip before swap before chosen-pair"), records per-player before→after into `cast_inputs.roll_transform`, and `resolve_round` Phase 3 adopts it. A roll-domain ward on *either* named player cancels the whole transform (a half-transform cannot conserve values).
_Avoid_: paired swap, roll link, `roll_swap` (that's the highest↔lowest table-wide one).

**Courage Token**:
The d6 that **Liquid Courage** gifts to another player (issue #384): a one-use, player-held right to add 1d6 to their own Layer-0 roll as a Reaction. It lasts for 3 rounds the holder takes part in, counting the gift round if they took part in it. The card has no day limit, so the token follows the holder into a later day's room until those 3 rounds are used (a **Carried Effect**, issue #472). It is not a card, so no card-targeting Reaction (Tannin Tantrum, Saving Steep, Mug Mirror, Saucerer's Apprentice, Brew-merang) can target its spend. While unspent it is an ongoing Rare effect, so Greater Detox can end it. A spend in a scrapped replay attempt never happened, so the token comes back.
_Avoid_: courage die, gifted reaction, token (unqualified).

**Reaction Source**:
Anything that lets a round's participant react in the reaction window: a held Reaction-timed card, or a live, unspent Courage Token (issue #384). Who can react, and who the window is still waiting on, are both defined over Reaction Sources, not over held cards alone. A stall-excluded participant has no Reaction Source, whatever they hold (issue #463), so they never hold a window open.
_Avoid_: reaction holder (implies a held card), reaction card (only one kind of source).

**Compelled Cast** (Brewmageddon):
A cast a player is obliged to make because Brewmageddon landed in their round (#385). The compelled set is every round participant holding a card when the round closes. A compelled Action holder casts in a **Compelled Cast step** between `close_round` and the first roll, which holds all rolling until every compelled Action cast is in. A compelled Reaction holder cannot pass the Layer-0 Reaction Window. Otherwise it is an ordinary cast: the holder picks the target, it goes on the stack in order, it can be countered, and it stands even if Brewmageddon is later negated.
_Avoid_: forced cast, auto-cast (the server never casts on the holder's behalf), forced play.

**Forfeit**:
The end of an unmet Compelled Cast: the held card goes back to the deck with no effect, and a no-effect entry in the Cast Log points at Brewmageddon. It happens when the card has no legal target, when the existing stall clock fires (its own branch, not a new clock), when the holder is excluded for never rolling, or when a compelled Reaction holder is skipped by the Skip vote or its stall backstop (#440).
_Avoid_: discard, fizzle (that's a cast whose effect finds nothing to act on), abandon.

**Room view** (a.k.a. **screen model**):
The single `GET /rooms/{roomId}/view` response the C# `RoomViewProjector` computes per viewer — room facts (roster, active round, history, stall deadline) plus a `ViewerPart` of per-viewer facts and panel switches. It is the derivation home for every structural lookup the room screen needs (#584): display-name resolution, the viewer's held card, who has joined the round, modifier precedence (the room's `room_players.modifier`, carried on participant rows so the client never looks it up), the sticky order default (this round's Order, else the most recent), and the reaction stack in resolution order. The boundary rule: **TS maps, formats, and words; the projector derives.** Sentence wording — notices and fallbacks like "Someone" or "The lowest roller" — stays in TS, because prose on the wire would freeze copy into the contract. View contract changes stay additive until a deliberate reshaping window.
_Avoid_: client-side screen model, double derivation, per-component view helpers.
