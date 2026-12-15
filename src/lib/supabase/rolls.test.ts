import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { parseResolutionTrace } from "./rolls";

function rawStep(overrides: Record<string, unknown> = {}) {
  return {
    index: 0,
    display_kind: "flat_modifier",
    source_cast: {
      cast_id: "C1",
      active_effect_id: null,
      card_name: "Lucky Sip",
      caster_player_id: "cass",
    },
    target_player: "cass",
    before: { type: "modifier", value: 0 },
    after: { type: "modifier", value: 2 },
    outcome: "applied",
    ...overrides,
  };
}

describe("parseResolutionTrace: TraceStepDetail discriminated union", () => {
  it("parses contested_negate into detail while keeping legacy contest field", () => {
    const [step] = parseResolutionTrace([
      rawStep({ display_kind: "contested_negate", dc_d20: 14, dc: 10 }),
    ]);
    expect(step!.detail).toEqual({ kind: "contested_negate", d20: 14, dc: 10 });
    expect(step!.contest).toEqual({ d20: 14, dc: 10 });
  });

  it("parses warded into detail while keeping legacy ward field", () => {
    const [step] = parseResolutionTrace([
      rawStep({
        display_kind: "warded",
        ward_cast_id: "W1",
        ward_card_name: "Tea Cozy",
        outcome: "blocked",
      }),
    ]);
    expect(step!.detail).toEqual({
      kind: "warded",
      wardCastId: "W1",
      wardCardName: "Tea Cozy",
    });
    expect(step!.ward).toEqual({ wardCastId: "W1", wardCardName: "Tea Cozy" });
  });

  it("parses roll_pair_transform, conditional_advantage, advantage, and dice_tick", () => {
    const condition = {
      first_die: 11,
      branch: "none",
      advantage_at_or_above: 15,
      disadvantage_at_or_below: 6,
    };
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "roll_pair_transform", op: "min" }),
      rawStep({ display_kind: "roll_pair_transform", op: "invalid_op" }),
      rawStep({ display_kind: "conditional_advantage", condition }),
      rawStep({
        display_kind: "advantage",
        condition: { ...condition, first_die: 16, branch: "advantage" },
      }),
      rawStep({ display_kind: "dice_tick", die: 4, rolled: 3 }),
      rawStep({ display_kind: "dice_tick", die: 4, rolled: null }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "roll_pair_transform", pairOp: "min" });
    expect(steps[0]!.pairOp).toBe("min");

    expect(steps[1]!.detail).toEqual({ kind: "roll_pair_transform", pairOp: null });
    expect(steps[1]!.pairOp).toBeNull();

    expect(steps[2]!.detail).toEqual({
      kind: "conditional_advantage",
      condition: {
        firstDie: 11,
        branch: "none",
        advantageAtOrAbove: 15,
        disadvantageAtOrBelow: 6,
      },
    });
    expect(steps[2]!.condition?.firstDie).toBe(11);

    expect(steps[3]!.detail).toEqual({
      kind: "advantage",
      condition: {
        firstDie: 16,
        branch: "advantage",
        advantageAtOrAbove: 15,
        disadvantageAtOrBelow: 6,
      },
    });

    expect(steps[4]!.detail).toEqual({ kind: "dice_tick", die: 4, rolled: 3 });
    expect(steps[4]!.diceTick).toEqual({ die: 4, rolled: 3 });

    expect(steps[5]!.detail).toEqual({ kind: "dice_tick", die: 4, rolled: null });
    expect(steps[5]!.diceTick).toBeNull();
  });

  it("parses flat_modifier, dice_modifier, and persistent modifier variants", () => {
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "flat_modifier" }),
      rawStep({ display_kind: "dice_modifier", courage_token: true }),
      rawStep({ display_kind: "persistent_modifier_transfer", rest_of_day: true }),
      rawStep({ display_kind: "persistent_modifier_spend", rest_of_day: true }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "flat_modifier", courageToken: false });
    expect(steps[1]!.detail).toEqual({ kind: "dice_modifier", courageToken: true });
    expect(steps[1]!.courageToken).toBe(true);
    expect(steps[2]!.detail).toEqual({ kind: "persistent_modifier_transfer", restOfDay: true });
    expect(steps[2]!.restOfDay).toBe(true);
    expect(steps[3]!.detail).toEqual({ kind: "persistent_modifier_spend", restOfDay: true });
    expect(steps[3]!.restOfDay).toBe(true);
  });

  it("parses compel_cast, forfeit, card_heist, and draw_redirect", () => {
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "compel_cast", compelled_player_ids: ["ada", "ben"] }),
      rawStep({ display_kind: "forfeit", compelled_by: "BM1", reason: "timeout" }),
      rawStep({ display_kind: "card_heist", heist_reason: "thief_hand_full" }),
      rawStep({ display_kind: "draw_redirect", redirect_trigger: "next_draw" }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "compel_cast", compelledPlayerIds: ["ada", "ben"] });
    expect(steps[0]!.compel?.compelledPlayerIds).toEqual(["ada", "ben"]);

    expect(steps[1]!.detail).toEqual({ kind: "forfeit", compelledByCastId: "BM1", reason: "timeout" });
    expect(steps[1]!.compel).toEqual({
      compelledPlayerIds: [],
      compelledByCastId: "BM1",
      reason: "timeout",
    });

    expect(steps[2]!.detail).toEqual({ kind: "card_heist", heistReason: "thief_hand_full" });
    expect(steps[2]!.heistReason).toBe("thief_hand_full");

    expect(steps[3]!.detail).toEqual({ kind: "draw_redirect", redirectTrigger: "next_draw" });
    expect(steps[3]!.redirectTrigger).toBe("next_draw");
  });

  it("parses Outcome Recap-phase variants: brewer_immunity, earl_transfer, named_tea_maker_rolloff, tea_maker_override", () => {
    const steps = parseResolutionTrace([
      rawStep({
        display_kind: "brewer_immunity",
        immunity_tier: "declared_number",
        skipped_card_name: "Steeped",
      }),
      rawStep({
        display_kind: "earl_transfer",
        new_earl_player_id: "ben",
        forcing_card_name: "Barista's Call",
      }),
      rawStep({
        display_kind: "named_tea_maker_rolloff",
        rolloff_opponent_ids: ["ben", "cass"],
      }),
      rawStep({
        display_kind: "tea_maker_override",
        override_reason: "condition_not_met",
        override_condition: "target_below_caster",
        target_roll: 14,
        caster_roll: 8,
        picked_by: "ada",
        passed_over: [{ player_id: "dev", reason: "absent" }],
      }),
    ]);

    expect(steps[0]!.detail).toEqual({
      kind: "brewer_immunity",
      tier: "declared_number",
      skippedCardName: "Steeped",
    });
    expect(steps[0]!.immunity).toEqual({ tier: "declared_number", skippedCardName: "Steeped" });

    expect(steps[1]!.detail).toEqual({
      kind: "earl_transfer",
      newEarlPlayerId: "ben",
      forcingCardName: "Barista's Call",
    });
    expect(steps[1]!.earlTransfer).toEqual({
      newEarlPlayerId: "ben",
      forcingCardName: "Barista's Call",
    });

    expect(steps[2]!.detail).toEqual({
      kind: "named_tea_maker_rolloff",
      rolloffOpponents: ["ben", "cass"],
    });
    expect(steps[2]!.rolloffOpponents).toEqual(["ben", "cass"]);

    expect(steps[3]!.detail).toEqual({
      kind: "tea_maker_override",
      overrideReason: "condition_not_met",
      failedOverrideCondition: {
        condition: "target_below_caster",
        targetRoll: 14,
        casterRoll: 8,
      },
      pickedBy: "ada",
      passedOver: [{ playerId: "dev", reason: "absent" }],
    });
    expect(steps[3]!.failedOverrideCondition).toEqual({
      condition: "target_below_caster",
      targetRoll: 14,
      casterRoll: 8,
    });
    expect(steps[3]!.pickedBy).toBe("ada");
    expect(steps[3]!.passedOver).toEqual([{ playerId: "dev", reason: "absent" }]);
  });

  it("parses all payload-less emitted display_kinds into their matching detail variants", () => {
    const simpleKinds = [
      "forced_reroll",
      "roll_flip",
      "roll_swap",
      "fixed_roll",
      "modifier_multiplier",
      "set_modifier",
      "lowest_gains_highest_modifier",
      "redirect",
      "roll_exemption",
      "roll_frozen",
      "targeting_skip",
      "brew_debt",
      "declared_number_tea_maker",
      "copy",
      "seize",
    ] as const;

    const steps = parseResolutionTrace(simpleKinds.map((display_kind) => rawStep({ display_kind })));
    expect(steps.map((s) => s.detail)).toEqual(simpleKinds.map((kind) => ({ kind })));
  });

  it("falls back to { kind: 'unknown', rawKind } for unrecognised display_kind without throwing", () => {
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "future_unrecognised_kind" }),
      rawStep({ display_kind: "unknown" }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "unknown", rawKind: "future_unrecognised_kind" });
    expect(steps[0]!.displayKind).toBe("future_unrecognised_kind");
    expect(steps[1]!.detail).toEqual({ kind: "unknown", rawKind: "unknown" });
  });

  it("parses every step in the snapshot corpus into a matching detail variant", () => {
    const dir = join(process.cwd(), "tests", "snapshots");
    const files = readdirSync(dir).filter((f) => f.endsWith(".json"));
    expect(files.length).toBeGreaterThan(0);

    for (const file of files) {
      const parsed = JSON.parse(readFileSync(join(dir, file), "utf8")) as {
        resolution_trace?: unknown;
        trace?: unknown;
      };
      const raw = parsed.resolution_trace ?? parsed.trace;
      const steps = parseResolutionTrace(raw);
      for (const step of steps) {
        if (step.displayKind === "unknown") {
          expect(step.detail, `${file}#${step.index}`).toEqual({ kind: "unknown", rawKind: "unknown" });
        } else {
          expect(step.detail.kind, `${file}#${step.index}`).toBe(step.displayKind);
        }
      }
    }
  });
});
