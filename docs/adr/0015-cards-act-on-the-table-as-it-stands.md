# A card acts on the table as it stands when it's played

## Status

accepted, 2026-12-31 ([#725](https://github.com/TFordyce/roll-for-brew/issues/725)). Changes parts of ADR 0005, listed below.

## Context

The resolver applied modifier cards by kind, not in the order they were played: a set beat every bonus, even a later one. Rest-of-day changes counted only from the next round, and Drip Tray read the modifiers from when the dice were rolled.

## Decision

A card does what its text says, using the modifiers and dice players have when it's played.

1. **Modifier cards apply in play order.** A set (Boil Over, Milky Brew, Mug Shot, Caffeine Crash) replaces what came before it, and nothing that comes after. Double Shot doubles what the player has by then.
2. **Rest-of-day changes count in the round they're played** (Chai-nge of Heart, Bitter Leech, Wild Brew Surge on a 2, 3 or 5). A swap exchanges what both players have by then. Tea-tally Spent is the exception: it moves modifier onto this round's roll, so what was spent still counts this round.
3. **Cards that read a modifier read it as it stands** (Tea Leaf, Spillage, Bes-Tea, Drip Tray).
4. **Broken Biscuit** adds the highest modifier on the table to the lowest roller's own (#716). The lowest roller goes by total (ADR 0014), and a tie rolls off, lowest roll first.
5. **Tea Party Revolt** waits for the dice to be final (#717). The choice used to come before the reaction window, so it could go to someone who was no longer lowest. The cost: nobody can cancel the card once they know who is choosing.
6. **Inscribed Saucer** names whoever's own die last landed on the number (#725). A reroll counts. A die they were given by a flip, swap or link doesn't, nor a roll a card fixed. If several players rolled it, they roll off and the lowest makes tea.
7. **Wild Brew Surge's 5** picks its highest and lowest modifiers when it's played, and ties roll off once everyone has rolled (#725). Whoever rolls higher comes out ahead at both ends: the lower roll loses the highest modifier, and the higher roll is given it.
8. **Kettle Crash** (and Wild Brew Surge's 1) resolves with the round, not as soon as it's played (#723). Everyone in the room goes to 0 for the day, as a rest-of-day change each. A cancelled one changes nothing, and Bag for Life and Eternal Steep protect against it.
9. **Calami-Tea's d4** comes off the die the player ends up with, after any reroll, flip, swap or link (#724).
10. **Cancelling a card cancels all of it**, for everyone it was played on (#724).
11. **Turning a card back moves the whole card to its caster** (Mug Mirror, Brew-merang), dice cards and lasting ones included (#722). If the card was on several players, Mug Mirror only saves whoever played it. A roll the card had changed is put back, using the dice already rolled, and its caster's roll is changed instead. A card that needs two players, such as Chai-nge of Heart or Brew-tal Swap, does nothing once turned on its caster.
12. **A copy resolves right after the original, once** (Saucerer's Apprentice, #722). It lands on the copier. A copy of a card that needs two players puts the copier in the caster's place, against the same target. Saving Steep's nat 1 also repeats a card once, however many players it was on.
13. **Protection covers every change to a modifier**, up or down, for both sides of a swap. It only covers what is played after it.
14. **A card with nobody to act on can't be played** (#727). The player keeps it and is told why (`CardPlayability`). A player who can't make tea can't be picked by a card that makes someone brew, except the Earl, who passes the title to the caster. A player who isn't rolling can't be made to reroll. Genie in the Teapot follows the same checks, and Brewmageddon forfeits the card. What only becomes true after the card is played doesn't stop the round: the card does nothing.

## How

- `Phase4aModifiers` is the one place that works out a modifier. It applies every change in order of the source cast's `seq`. A table card's rows are written when the round closes, so they take the `seq` of the row written when it was played.
- `RoundModifiers` runs the same pass, for this round or for the day, part-way through a round, for a card that needs the answer when it's played.
- A tie for a card's pick is held as a Tea-Maker Roll-off, whichever card it is. The round stops at the first one it meets and resolves again from Layer 0 once it's rolled. Calami-Tea's d4 is stored at the first stop, so it isn't rolled again. A Revolt Pick stops the round the same way, and the dice are not transformed twice.
- `CastLog` works out which cards were cancelled, turned back or copied when the window closes, before any dice move. Until then only the row a reaction named is marked, and that can still be overturned.
- Bitter Leech's ticks are now written before that phase, not after.

## Consequences

- A card played from what another card gave (Tea Leaf taking Lucky Sip's +3) keeps the amount it took even if that other card is then cancelled.
- The recap shows a rest-of-day change twice: what it did this round, and what it leaves for the day.
- Players' stored modifiers don't show Kettle Crash until its round resolves.
- Rounds already played are not re-decided.
