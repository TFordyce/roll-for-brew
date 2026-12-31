# Core rolling rules: one ranking, and roll-offs on the bare d20

## Status

accepted, 2026-12-31 ([#718](https://github.com/TFordyce/roll-for-brew/issues/718)). Replaces the parts of [#5](https://github.com/TFordyce/roll-for-brew/issues/5) and [#6](https://github.com/TFordyce/roll-for-brew/issues/6) named below.

## Context

The base rules lived only in #5 and #6, so cards ranked rolls in their own ways: some by total, some by bare d20, some breaking ties by player id.

## Decision

1. The first roll is a d20 plus the player's modifier. The lowest total makes tea.
2. A nat 20 is the highest roll and a nat 1 the lowest, whatever the modifiers. A die a card reduced to 1 is not a nat 1.
3. Players tied for lowest roll off, and go again until one of them is lower. Matching nat 1s are a tie, and so is a round where everyone rolls a nat 20.
4. A roll-off compares bare d20s. Its rolls store a `modifier_snapshot` of 0.
5. A card that names the highest or lowest roller, or asks who rolled lower, follows the same rules, using the modifiers players had when it was played. Dunkin Disaster still swaps only the d20s.
6. `RollRanking` is the only place that decides who rolled highest or lowest. `resolveLayer.ts` copies its lowest pick, so the backfill form can preview a layer.

## What changed

- #5 compared modifiers between matching nat 1s, and between nat 20s when everyone rolled one, before rolling off.
- #6 added each player's modifier to every roll-off.

## Consequences

- Rounds already played are not re-decided. They keep the modifiers stored with their rolls, and the recap still shows them.
- Topsy-Tea and Loose Leaf use `RollRanking`. The other cards that name a highest or lowest roller still have to move onto it (#715, #716, #717, #718).
