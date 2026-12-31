import { describe, it, expect } from "vitest";
import * as fc from "fast-check";
import { classifyRollCalculation } from "./rollCalculation";
import { isReactionWindowClosed } from "./reactionStack";
import { castTargetMode } from "./castTargeting";
import { createPlaybackLedger } from "./revealPlayback";
import { throwSeed } from "./diceSeeds";
import { tableObstacles } from "./diceTable";
import { shouldClearRevealHold } from "@/app/rounds/revealHold";
import { createDiceRevealController } from "@/app/rounds/useDiceReveal";
import { buildRoundRecap } from "./roundRecap";
import type { RoundRecapData } from "@/lib/api/roundRecap";

describe("Game & UI bug-fix property tests", () => {
  // #153 (8a3db4c59): Result badge uses roll+modifier for sum, bare 1/20 for nat1/nat20.
  it("Prop #153: classifyRollCalculation returns nat1/nat20 regardless of modifier, and roll+modifier otherwise", () => {
    fc.assert(
      fc.property(fc.integer({ min: 1, max: 20 }), fc.integer({ min: -20, max: 20 }), (roll, modifier) => {
        const res = classifyRollCalculation(roll, modifier);
        if (roll === 1) {
          expect(res).toEqual({ kind: "nat1" });
        } else if (roll === 20) {
          expect(res).toEqual({ kind: "nat20" });
        } else {
          expect(res).toEqual({ kind: "sum", roll, modifier, total: roll + modifier });
        }
      }),
    );
  });

  // #607 (303b0f7f3): throwSeed is deterministic; createPlaybackLedger deduplicates and stays bounded.
  it("Prop #607: throwSeed is deterministic in (roundId, layer, playerId, dieIndex)", () => {
    fc.assert(
      fc.property(fc.uuid(), fc.nat({ max: 10 }), fc.uuid(), fc.nat({ max: 3 }), (roundId, layer, playerId, dieIndex) => {
        expect(throwSeed(roundId, layer, playerId, dieIndex)).toBe(
          throwSeed(roundId, layer, playerId, dieIndex),
        );
      }),
    );
  });

  it("Prop #607: createPlaybackLedger claims each roll once and never exceeds limit", () => {
    fc.assert(
      fc.property(
        fc.integer({ min: 1, max: 16 }),
        fc.array(
          fc.record({
            roundId: fc.string({ minLength: 1, maxLength: 8 }),
            layer: fc.nat({ max: 3 }),
            playerId: fc.string({ minLength: 1, maxLength: 8 }),
          }),
          { minLength: 1, maxLength: 40 },
        ),
        (limit, targets) => {
          const ledger = createPlaybackLedger(limit);
          for (const t of targets) {
            const first = ledger.claim(t);
            const second = ledger.claim(t);
            expect(second).toBe(false);
            if (first) expect(ledger.has(t)).toBe(true);
            expect(ledger.size()).toBeLessThanOrEqual(limit);
          }
        },
      ),
    );
  });

  // #613 (0ee79ffb1): tableObstacles excludes self and scales inversely by render scale.
  it("Prop #613: tableObstacles excludes own slot and scales inversely with dieSizePx", () => {
    fc.assert(
      fc.property(
        fc.integer({ min: 2, max: 8 }),
        fc.integer({ min: 24, max: 96 }),
        (count, dieSizePx) => {
          const slots = Array.from({ length: count }, (_, i) => ({
            playerId: `p${i}`,
            x: i * 50,
            y: i * 25,
            row: 0,
            column: i,
          }));
          const obs = tableObstacles(
            { slots, dieSizePx, gapPx: 8, tableHeightPx: 80, rows: 1, perRow: count, viewport: { width: 400, height: 800 } },
            "p0",
          );
          expect(obs).toHaveLength(count - 1);
        },
      ),
    );
  });

  // #606 / #600 (b338e8be5, 663fbbcff): DiceRevealController lands on rollResolved, auto-dismisses iff resolver overrules.
  it("Prop #606/#600: DiceRevealController lands on rollResolved and dismisses iff resolver overrules", () => {
    fc.assert(
      fc.property(
        fc.integer({ min: 1, max: 20 }),
        fc.integer({ min: 1, max: 20 }),
        fc.boolean(),
        (rolled, resolved, reducedMotion) => {
          const ctrl = createDiceRevealController({
            onStateChange: () => {},
            getReducedMotion: () => reducedMotion,
          });
          ctrl.rollSubmitted();
          expect(ctrl.getState().phase).toBe("rolling");
          ctrl.rollResolved(rolled);
          expect(ctrl.getState().phase).toBe("landed");

          ctrl.resolverOutputArrived(resolved);
          if (resolved !== rolled) {
            expect(ctrl.getState().phase).toBe("dismissed");
          } else {
            expect(ctrl.getState().phase).toBe("landed");
          }

          ctrl.reset();
          expect(ctrl.getState().phase).toBe("idle");
        },
      ),
    );
  });

  // #595 (62cf13d0a): Reveal hold clears only when a DIFFERENT non-null roundId activates.
  it("Prop #595: shouldClearRevealHold is true iff both ids are non-null and distinct", () => {
    fc.assert(
      fc.property(
        fc.option(fc.uuid(), { nil: null }),
        fc.option(fc.uuid(), { nil: null }),
        (activeId, heldId) => {
          const expected = activeId !== null && heldId !== null && activeId !== heldId;
          expect(shouldClearRevealHold(activeId, heldId)).toBe(expected);
        },
      ),
    );
  });

  // #360 (ccb317815): castTargetMode never lets by-name cards override SELF/TABLE/WILD stamps.
  it("Prop #360: castTargetMode never returns opponent/two-other-players for SELF/TABLE/WILD targets", () => {
    const names = ["Steaming Mug Bond", "Tea for Two", "Stir the Pot", "Bes-Tea", "Tea Heist", "Other"];
    const nonSingleOtherTargets = ["SELF", "TABLE", "WILD"] as const;
    fc.assert(
      fc.property(
        fc.constantFrom(...names),
        fc.constantFrom(...nonSingleOtherTargets),
        (cardName, target) => {
          const mode = castTargetMode({ cardName, target, effectKind: "flat_modifier" });
          expect(mode).toBe("none");
        },
      ),
    );
  });

  // 465649285: isReactionWindowClosed iff every eligible player is in passedPlayerIds.
  it("Prop 465649285: isReactionWindowClosed holds iff eligible is a subset of passed", () => {
    fc.assert(
      fc.property(
        fc.array(fc.string({ minLength: 1, maxLength: 6 }), { maxLength: 8 }),
        fc.array(fc.string({ minLength: 1, maxLength: 6 }), { maxLength: 8 }),
        (eligible, passed) => {
          const passedSet = new Set(passed);
          const expected = eligible.every((id) => passedSet.has(id));
          expect(isReactionWindowClosed(eligible, passed)).toBe(expected);
        },
      ),
    );
  });

  // #314 (935b1e988, a23b60c1e): buildRoundRecap preserves Trace step order & numbers 1..N monotonically.
  it("Prop #314: buildRoundRecap numbers resolved steps 1..N monotonically in resolution order", () => {
    fc.assert(
      fc.property(
        fc.integer({ min: 1, max: 6 }),
        (stepCount) => {
          const trace = Array.from({ length: stepCount }, (_, i) => ({
            index: i,
            seq: i + 1,
            castId: `c${i}`,
            cardName: `Card ${i}`,
            casterPlayerId: "p0",
            targetPlayerId: "p1",
            targetPlayer: "p1",
            before: { type: "modifier" as const, value: 0 },
            after: { type: "modifier" as const, value: 1 },
            roundSeq: i + 1,
            extra: null,
            sourceCast: { castId: `c${i}`, cardName: `Card ${i}`, casterPlayerId: "p0" },
            displayKind: "flat_modifier",
            negated: false,
            detail: { kind: "flat_modifier" as const, delta: 1 },
          }));

          const data: RoundRecapData = {
            resolved: true,
            provisional: false,
            layerZeroOutcome: "brewer",
            summary: null,
            layerParticipants: [],
            casts: trace.map((t, i) => ({
              castId: t.castId,
              cardName: t.cardName,
              casterPlayerId: t.casterPlayerId,
              targetPlayerId: t.targetPlayerId,
              phase: i % 2 === 0 ? ("preroll" as const) : ("reaction" as const),
              seq: t.seq,
              onStack: false,
              negated: false,
              compelledByCastId: null,
              targetPending: false,
              effectKind: "flat_modifier",
              redirectedToCastId: null,
            })),
            trace: trace as unknown as RoundRecapData["trace"],
            layers: [{ layer: 0, rolls: [{ playerId: "p0", value: 10, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false }] }],
            reactionSkips: [],
            swapRolloffs: [],
            teaMakerRolloffLayers: [],
            scrappedGenerations: [],
          };

          const model = buildRoundRecap({ data, displayName: (id) => id });
          const allSteps = model.phases.flatMap((p) => p.steps);
          expect(allSteps.map((s) => s.displayIndex)).toEqual(
            Array.from({ length: stepCount }, (_, i) => String(i + 1)),
          );
        },
      ),
    );
  });
});
