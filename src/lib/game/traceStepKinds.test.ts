import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import {
  RESOLVER_PHASE_TAGS,
  TRACE_STEP_KINDS,
  parseResolutionTrace,
  resolverPhaseForKind,
  type KnownTraceStepKind,
  type StepKindEntry,
  type TraceStepKindTable,
} from "./traceStepKinds";
import { buildRoundRecap } from "./roundRecap";
import { PHASE_TAGS, phasesWitnessedBy, type TraceStep } from "../../../tests/snapshots/corpus/framework";

// Compile-time exhaustiveness guards (issue #469):
// 1. Omitting any known kind from TraceStepKindTable must fail typecheck.
// @ts-expect-error — omitting "flat_modifier" must not satisfy TraceStepKindTable
const _missingKindCheck: TraceStepKindTable = {} as Omit<TraceStepKindTable, "flat_modifier">;
void _missingKindCheck;

// 2. Omitting any required handler/field on an entry must fail typecheck.
// @ts-expect-error — parse is required
const _missingParse: StepKindEntry<"copy"> = {
  sentence: () => "",
  status: () => ({ label: "applied", kind: "applied" }),
  recapPhase: () => "Before the roll",
  resolverPhase: null,
};
// @ts-expect-error — sentence is required
const _missingSentence: StepKindEntry<"copy"> = {
  parse: () => ({ kind: "copy" }),
  status: () => ({ label: "applied", kind: "applied" }),
  recapPhase: () => "Before the roll",
  resolverPhase: null,
};
// @ts-expect-error — status is required
const _missingStatus: StepKindEntry<"copy"> = {
  parse: () => ({ kind: "copy" }),
  sentence: () => "",
  recapPhase: () => "Before the roll",
  resolverPhase: null,
};
// @ts-expect-error — recapPhase is required
const _missingRecapPhase: StepKindEntry<"copy"> = {
  parse: () => ({ kind: "copy" }),
  sentence: () => "",
  status: () => ({ label: "applied", kind: "applied" }),
  resolverPhase: null,
};
// @ts-expect-error — resolverPhase is required
const _missingResolverPhase: StepKindEntry<"copy"> = {
  parse: () => ({ kind: "copy" }),
  sentence: () => "",
  status: () => ({ label: "applied", kind: "applied" }),
  recapPhase: () => "Before the roll",
};
void [_missingParse, _missingSentence, _missingStatus, _missingRecapPhase, _missingResolverPhase];

function rawTraceStep(overrides: Partial<TraceStep> & { display_kind: string }): TraceStep {
  return {
    index: 0,
    source_cast: { cast_id: null, active_effect_id: null, card_name: null, caster_player_id: null },
    target_player: "ada",
    before: { type: "status", value: null },
    after: { type: "status", value: null },
    outcome: "applied",
    ...overrides,
  };
}

describe("TRACE_STEP_KINDS step-kind table (issue #469)", () => {
  it("provides parse, sentence, status, and recapPhase for every registered kind", () => {
    const kinds = Object.keys(TRACE_STEP_KINDS) as KnownTraceStepKind[];
    expect(kinds).toHaveLength(34);
    for (const kind of kinds) {
      const entry = TRACE_STEP_KINDS[kind];
      expect(typeof entry.parse, `${kind}.parse`).toBe("function");
      expect(typeof entry.sentence, `${kind}.sentence`).toBe("function");
      expect(typeof entry.status, `${kind}.status`).toBe("function");
      expect(typeof entry.recapPhase, `${kind}.recapPhase`).toBe("function");
    }
  });

  it("snapshot corpus PHASE_TAGS and phasesWitnessedBy derive from the shared step-kind table", () => {
    expect(PHASE_TAGS).toBe(RESOLVER_PHASE_TAGS);

    expect(resolverPhaseForKind("contested_negate")).toBe("1");
    expect(resolverPhaseForKind("roll_swap")).toBe("3");
    expect(resolverPhaseForKind("flat_modifier")).toBe("4a");
    expect(resolverPhaseForKind("dice_modifier")).toBe("4a");
    expect(resolverPhaseForKind("lowest_gains_highest_modifier")).toBe("4c");
    expect(resolverPhaseForKind("tea_maker_override")).toBe("5");
    expect(resolverPhaseForKind("card_heist")).toBe("6");
    expect(resolverPhaseForKind("warded")).toBeNull();
    expect(resolverPhaseForKind("future_unknown_kind")).toBeNull();
    expect(resolverPhaseForKind("toString")).toBeNull();
    expect(resolverPhaseForKind("constructor")).toBeNull();

    const witnessed = phasesWitnessedBy([
      rawTraceStep({ display_kind: "copy" }),
      rawTraceStep({ display_kind: "contested_negate" }),
      rawTraceStep({
        display_kind: "warded",
        outcome: "blocked",
        source_cast: { cast_id: null, active_effect_id: null, card_name: "Calami-Tea", caster_player_id: null },
      }),
      rawTraceStep({ display_kind: "roll_flip" }),
      rawTraceStep({ display_kind: "dice_modifier" }),
      rawTraceStep({ display_kind: "persistent_modifier_transfer", rest_of_day: true }),
      rawTraceStep({
        display_kind: "flat_modifier",
        before: { type: "modifier", value: 0 },
        source_cast: { cast_id: null, active_effect_id: null, card_name: "Bitter Leech", caster_player_id: null },
      }),
      rawTraceStep({ display_kind: "lowest_gains_highest_modifier" }),
      rawTraceStep({ display_kind: "card_heist" }),
      rawTraceStep({ display_kind: "toString" }),
    ]);

    expect([...witnessed].sort()).toEqual([...RESOLVER_PHASE_TAGS].sort());
  });

  it("unknown fallback steps render safely through buildRoundRecap without throwing", () => {
    const trace = parseResolutionTrace([
      {
        index: 0,
        display_kind: "future_mystery_effect",
        source_cast: { cast_id: "C1", active_effect_id: null, card_name: "Mystery Tea", caster_player_id: "ada" },
        target_player: "ben",
        before: { type: "status", value: "a" },
        after: { type: "status", value: "b" },
        outcome: "applied",
      },
      {
        index: 1,
        display_kind: "future_mystery_effect",
        source_cast: { cast_id: null, active_effect_id: null, card_name: null, caster_player_id: null },
        target_player: "ben",
        before: { type: "status", value: "a" },
        after: { type: "status", value: "b" },
        outcome: "no-op",
      },
      {
        index: 2,
        display_kind: "future_mystery_effect",
        source_cast: { cast_id: null, active_effect_id: null, card_name: "Mystery Tea", caster_player_id: "ada" },
        target_player: "ben",
        before: { type: "status", value: "negated" },
        after: { type: "status", value: "negated" },
        outcome: "no-op",
        negated: true,
      },
    ]);

    const model = buildRoundRecap({
      data: {
        resolved: true,
        layerZeroOutcome: "brewer",
        trace,
        summary: null,
        provisional: false,
        casts: [
          {
            castId: "C1",
            seq: 1,
            cardName: "Mystery Tea",
            casterPlayerId: "ada",
            targetPlayerId: "ben",
            targetPending: false,
            effectKind: "future_mystery_effect",
            phase: "preroll",
            negated: false,
            redirectedToCastId: null,
            compelledByCastId: null,
            onStack: true,
          },
        ],
        scrappedGenerations: [],
        layers: [],
        layerParticipants: [],
        reactionSkips: [],
        swapRolloffs: [],
        teaMakerRolloffLayers: [],
      },
      displayName: (id) => ({ ada: "Ada", ben: "Ben" })[id] ?? id,
    });

    const steps = model.phases.flatMap((p) => p.steps);
    expect(steps.map((s) => s.sentence)).toEqual([
      "Ada played Mystery Tea on Ben",
      "future mystery effect",
      "Ben's future mystery effect was negated",
    ]);
    expect(steps.map((s) => s.statusLabel)).toEqual(["applied", "no effect", "negated"]);
  });

  it("renders every committed snapshot golden trace through buildRoundRecap without throwing", () => {
    const dir = join(process.cwd(), "tests", "snapshots");
    const files = readdirSync(dir).filter((f) => f.endsWith(".json"));
    expect(files.length).toBeGreaterThan(0);

    for (const file of files) {
      const golden = JSON.parse(readFileSync(join(dir, file), "utf8")) as {
        resolution_trace?: unknown;
        trace?: unknown;
      };
      const trace = parseResolutionTrace(golden.resolution_trace ?? golden.trace);
      const model = buildRoundRecap({
        data: {
          resolved: true,
          layerZeroOutcome: "brewer",
          trace,
          summary: null,
          provisional: false,
          casts: [],
          scrappedGenerations: [],
          layers: [],
          layerParticipants: [],
          reactionSkips: [],
          swapRolloffs: [],
          teaMakerRolloffLayers: [],
        },
        displayName: (id) => id,
        traceOnly: true,
      });
      const renderedSteps = model.phases.flatMap((p) => p.steps);
      expect(renderedSteps.length, file).toBe(trace.length);
      for (const s of renderedSteps) {
        expect(s.sentence.length, `${file}#${s.displayIndex}`).toBeGreaterThan(0);
      }
    }
  });
});
