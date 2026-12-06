import { describe, expect, it } from "vitest";
import { LAST_HAND_WRITTEN, offending } from "../../scripts/check-migration-headers.mjs";

const next = String(LAST_HAND_WRITTEN + 1).padStart(4, "0");

describe("check-migration-headers", () => {
  it("leaves the hand-written migrations before the rule alone", () => {
    expect(offending([{ name: `${String(LAST_HAND_WRITTEN).padStart(4, "0")}_x.sql`, firstLine: "-- anything" }])).toEqual([]);
  });

  it("accepts a new EF-scripted migration", () => {
    expect(offending([{ name: `${next}_ef_x.sql`, firstLine: "-- ef-scripted: 20270101000000_X" }])).toEqual([]);
  });

  it("rejects a new db/sql generated function migration (the pipeline folded into EF at #664)", () => {
    expect(offending([{ name: `${next}_generated_resolver_functions.sql`, firstLine: "-- GENERATED FROM db/sql/functions/ -- DO NOT EDIT" }])).toEqual([`${next}_generated_resolver_functions.sql`]);
  });

  it("rejects a new hand-written migration", () => {
    expect(offending([{ name: `${next}_drop_things.sql`, firstLine: "-- Issue #999: drop things" }])).toEqual([`${next}_drop_things.sql`]);
  });

  it("ignores files that are not numbered migrations", () => {
    expect(offending([{ name: ".gitkeep", firstLine: "" }])).toEqual([]);
  });
});
