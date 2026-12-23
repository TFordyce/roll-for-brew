import { describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";
import type { AdvanceRoundApi } from "@/app/rounds/advanceRound";

vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));

const { critTriggerForRoll, findCatalogCardByName, ignoreStaleRound, runRollPipeline } = await import(
  "./roundActionHelpers"
);

const fakeApi = {} as AdvanceRoundApi;

describe("critTriggerForRoll", () => {
  it("maps 1 to nat1, 20 to nat20, and all other rolls to null", () => {
    expect(critTriggerForRoll(1)).toBe("nat1");
    expect(critTriggerForRoll(20)).toBe("nat20");
    expect(critTriggerForRoll(2)).toBeNull();
    expect(critTriggerForRoll(10)).toBeNull();
    expect(critTriggerForRoll(19)).toBeNull();
  });
});

describe("ignoreStaleRound", () => {
  it("returns ok with the resolved value on success", async () => {
    const revalidate = vi.fn();
    const outcome = await ignoreStaleRound(async () => 42, undefined, revalidate);
    expect(outcome).toEqual({ ok: true, value: 42 });
    expect(revalidate).not.toHaveBeenCalled();
  });

  it("revalidates and returns ok: false on a stale-round error", async () => {
    const revalidate = vi.fn();
    const outcome = await ignoreStaleRound(
      async () => {
        throw new ApiError("/x", 409, "round_not_open_for_rolling");
      },
      undefined,
      revalidate,
    );
    expect(outcome).toEqual({ ok: false });
    expect(revalidate).toHaveBeenCalledTimes(1);
  });

  it("rethrows non-stale errors without revalidating", async () => {
    const revalidate = vi.fn();
    await expect(
      ignoreStaleRound(
        async () => {
          throw new ApiError("/x", 403, "admin_required");
        },
        undefined,
        revalidate,
      ),
    ).rejects.toThrow("admin_required");
    expect(revalidate).not.toHaveBeenCalled();
  });
});

describe("runRollPipeline", () => {
  it("advances and revalidates without drawing on a non-crit roll", async () => {
    const onCrit = vi.fn();
    const advance = vi.fn();
    const revalidate = vi.fn();

    await runRollPipeline({
      api: fakeApi,
      roundId: "r1",
      submit: async () => 12,
      onCrit,
      advance,
      revalidate,
    });

    expect(onCrit).not.toHaveBeenCalled();
    expect(advance).toHaveBeenCalledWith(fakeApi, "r1", "layerRolled");
    expect(revalidate).toHaveBeenCalledTimes(1);
  });

  it.each([
    [1, "nat1"],
    [20, "nat20"],
  ] as const)("triggers %s draw before advancing on a roll of %d", async (roll, trigger) => {
    const order: string[] = [];
    const onCrit = vi.fn(async (t) => {
      order.push(`crit:${t}`);
    });
    const advance = vi.fn(async () => {
      order.push("advance");
      return { outcome: "noop" as const, reason: "window_open" as const };
    });
    const revalidate = vi.fn(() => {
      order.push("revalidate");
    });

    await runRollPipeline({
      api: fakeApi,
      roundId: "r1",
      submit: async () => roll,
      onCrit,
      advance,
      revalidate,
    });

    expect(onCrit).toHaveBeenCalledWith(trigger);
    expect(order).toEqual([`crit:${trigger}`, "advance", "revalidate"]);
  });

  it("quietly revalidates and stops when submit fails with a stale-round error", async () => {
    const onCrit = vi.fn();
    const advance = vi.fn();
    const revalidate = vi.fn();

    await runRollPipeline({
      api: fakeApi,
      roundId: "r1",
      submit: async () => {
        throw new ApiError("/rounds/r1/rolls", 409, "not_expected_roller");
      },
      onCrit,
      advance,
      revalidate,
    });

    expect(onCrit).not.toHaveBeenCalled();
    expect(advance).not.toHaveBeenCalled();
    expect(revalidate).toHaveBeenCalledTimes(1);
  });

  it("rethrows unexpected submit errors without advancing or revalidating", async () => {
    const onCrit = vi.fn();
    const advance = vi.fn();
    const revalidate = vi.fn();

    await expect(
      runRollPipeline({
        api: fakeApi,
        roundId: "r1",
        submit: async () => {
          throw new ApiError("/rounds/r1/rolls", 500, "internal_error");
        },
        onCrit,
        advance,
        revalidate,
      }),
    ).rejects.toThrow("internal_error");

    expect(onCrit).not.toHaveBeenCalled();
    expect(advance).not.toHaveBeenCalled();
    expect(revalidate).not.toHaveBeenCalled();
  });
});

describe("findCatalogCardByName", () => {
  const catalog = [
    { cardId: "c1", name: "Tea Leaf" },
    { cardId: "c2", name: "Stir the Pot" },
  ];

  it("matches case-insensitively and ignores surrounding whitespace", () => {
    expect(findCatalogCardByName(catalog, "tea leaf")).toEqual(catalog[0]);
    expect(findCatalogCardByName(catalog, "  STIR THE POT  ")).toEqual(catalog[1]);
  });

  it("returns undefined for blank or unknown names", () => {
    expect(findCatalogCardByName(catalog, "   ")).toBeUndefined();
    expect(findCatalogCardByName(catalog, "Unknown Card")).toBeUndefined();
  });
});
