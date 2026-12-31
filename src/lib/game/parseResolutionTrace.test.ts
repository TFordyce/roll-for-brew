import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { parseResolutionTrace } from "./traceStepKinds";

const EXPECTED_COMMON_KEYS = [
  "after",
  "backfire",
  "before",
  "detail",
  "displayKind",
  "index",
  "negated",
  "outcome",
  "sourceCast",
  "targetPlayer",
];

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

describe("parseResolutionTrace: contracted ResolutionTraceStep + TraceStepDetail", () => {
  it("emits only the common top-level fields plus detail (no legacy nullable fields)", () => {
    const [step] = parseResolutionTrace([
      rawStep({
        display_kind: "contested_negate",
        dc_d20: 14,
        dc: 10,
        ward_card_name: "ignored",
        rest_of_day: true,
        courage_token: true,
      }),
    ]);
    expect(Object.keys(step!).sort()).toEqual(EXPECTED_COMMON_KEYS);
    expect(step!.detail).toEqual({ kind: "contested_negate", d20: 14, dc: 10 });
  });

  it("parses warded into detail", () => {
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
    expect(steps[1]!.detail).toEqual({ kind: "roll_pair_transform", pairOp: null });
    expect(steps[2]!.detail).toEqual({
      kind: "conditional_advantage",
      condition: {
        firstDie: 11,
        branch: "none",
        advantageAtOrAbove: 15,
        disadvantageAtOrBelow: 6,
      },
    });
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
    expect(steps[5]!.detail).toEqual({ kind: "dice_tick", die: 4, rolled: null });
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
    expect(steps[2]!.detail).toEqual({ kind: "persistent_modifier_transfer", restOfDay: true, rolloffs: [] });
    expect(steps[3]!.detail).toEqual({ kind: "persistent_modifier_spend", restOfDay: true });
  });

  it("parses compel_cast, forfeit, card_heist, and draw_redirect", () => {
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "compel_cast", compelled_player_ids: ["ada", "ben"] }),
      rawStep({ display_kind: "forfeit", compelled_by: "BM1", reason: "timeout" }),
      rawStep({ display_kind: "card_heist", heist_reason: "thief_hand_full" }),
      rawStep({ display_kind: "draw_redirect", redirect_trigger: "next_draw" }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "compel_cast", compelledPlayerIds: ["ada", "ben"] });
    expect(steps[1]!.detail).toEqual({ kind: "forfeit", compelledByCastId: "BM1", reason: "timeout" });
    expect(steps[2]!.detail).toEqual({ kind: "card_heist", heistReason: "thief_hand_full" });
    expect(steps[3]!.detail).toEqual({ kind: "draw_redirect", redirectTrigger: "next_draw" });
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
    expect(steps[1]!.detail).toEqual({
      kind: "earl_transfer",
      newEarlPlayerId: "ben",
      forcingCardName: "Barista's Call",
    });
    expect(steps[2]!.detail).toEqual({
      kind: "named_tea_maker_rolloff",
      rolloffOpponents: ["ben", "cass"],
      earlOpponent: null,
    });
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
      rolloffs: [],
    });
  });

  it("parses the Swap Roll-offs a roll_swap step carries, and none when it carries none", () => {
    const raw = {
      index: 1,
      display_kind: "roll_swap",
      source_cast: { cast_id: null, active_effect_id: null, card_name: null, caster_player_id: null },
      target_player: "ada",
      before: { type: "roll", value: 17 },
      after: { type: "roll", value: 1 },
      outcome: "applied",
    };
    expect(parseResolutionTrace([raw])[0]!.detail).toEqual({ kind: "roll_swap", rolloffs: [] });
    const swap_rolloffs = [{ end: "high", layer: 1, rolls: [{ player_id: "ada", value: 8 }] }];
    expect(parseResolutionTrace([{ ...raw, swap_rolloffs }])[0]!.detail).toEqual({
      kind: "roll_swap",
      rolloffs: [{ end: "high", rolls: [{ playerId: "ada", value: 8 }] }],
    });
  });

  it("parses the Tea-Maker Roll-offs a tea_maker_override step carries", () => {
    const [step] = parseResolutionTrace([
      {
        index: 1,
        display_kind: "tea_maker_override",
        source_cast: { cast_id: null, active_effect_id: null, card_name: null, caster_player_id: null },
        target_player: "ada",
        before: { type: "status", value: "pending" },
        after: { type: "status", value: "brewer" },
        outcome: "applied",
        tea_maker_rolloffs: [{ pick: "roll", layer: 1, rolls: [{ player_id: "ada", value: 3 }] }],
      },
    ]);
    expect(step!.detail).toMatchObject({ rolloffs: [{ pick: "roll", rolls: [{ playerId: "ada", value: 3 }] }] });
    const [bonus] = parseResolutionTrace([
      { ...rawStep({ display_kind: "lowest_gains_highest_modifier" }), tea_maker_rolloffs: [{ pick: "bonus", layer: 1, rolls: [{ player_id: "ada", value: 3 }] }] },
    ]);
    expect(bonus!.detail).toEqual({ kind: "lowest_gains_highest_modifier", rolloffs: [{ pick: "bonus", rolls: [{ playerId: "ada", value: 3 }] }] });
  });

  it("parses all payload-less emitted display_kinds into their matching detail variants", () => {
    const simpleKinds = [
      "forced_reroll",
      "roll_flip",
      "fixed_roll",
      "modifier_multiplier",
      "set_modifier",
      "redirect",
      "roll_exemption",
      "roll_frozen",
      "targeting_skip",
      "brew_debt",
      "copy",
      "seize",
    ] as const;

    const steps = parseResolutionTrace(simpleKinds.map((display_kind) => rawStep({ display_kind })));
    expect(steps.map((s) => s.detail)).toEqual(simpleKinds.map((kind) => ({ kind })));
  });

  it("falls back to { kind: 'unknown', rawKind } for unrecognised and Object.prototype display_kinds without throwing", () => {
    const steps = parseResolutionTrace([
      rawStep({ display_kind: "future_unrecognised_kind" }),
      rawStep({ display_kind: "unknown" }),
      rawStep({ display_kind: "toString" }),
      rawStep({ display_kind: "constructor" }),
    ]);

    expect(steps[0]!.detail).toEqual({ kind: "unknown", rawKind: "future_unrecognised_kind" });
    expect(steps[0]!.displayKind).toBe("future_unrecognised_kind");
    expect(steps[1]!.detail).toEqual({ kind: "unknown", rawKind: "unknown" });
    expect(steps[2]!.detail).toEqual({ kind: "unknown", rawKind: "toString" });
    expect(steps[3]!.detail).toEqual({ kind: "unknown", rawKind: "constructor" });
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
