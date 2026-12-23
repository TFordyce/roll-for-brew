import { describe, expect, it } from "vitest";
import {
  optionalInt,
  optionalString,
  optionalStringList,
  optionalTrimmedString,
  readBoolean,
  requireInt,
  requireString,
} from "./formData";

function formOf(entries: Array<[string, string | File]>): FormData {
  const fd = new FormData();
  for (const [k, v] of entries) fd.append(k, v);
  return fd;
}

describe("formData helpers", () => {
  describe("requireString", () => {
    it("returns a non-empty string value", () => {
      expect(requireString(formOf([["roundId", "r-1"]]), "roundId", "testAction")).toBe("r-1");
    });

    it("throws naming the action and field when missing or empty", () => {
      expect(() => requireString(new FormData(), "roundId", "submitRollAction")).toThrow(
        "submitRollAction: missing roundId",
      );
      expect(() => requireString(formOf([["roundId", ""]]), "roundId", "submitRollAction")).toThrow(
        "submitRollAction: missing roundId",
      );
    });
  });

  describe("optionalString & optionalTrimmedString", () => {
    it("returns undefined for missing or empty strings and preserves non-empty values", () => {
      expect(optionalString(new FormData(), "roomId")).toBeUndefined();
      expect(optionalString(formOf([["roomId", ""]]), "roomId")).toBeUndefined();
      expect(optionalString(formOf([["roomId", "room-1"]]), "roomId")).toBe("room-1");
    });

    it("trims whitespace and returns undefined for whitespace-only input", () => {
      expect(optionalTrimmedString(new FormData(), "cardName")).toBeUndefined();
      expect(optionalTrimmedString(formOf([["cardName", "   "]]), "cardName")).toBeUndefined();
      expect(optionalTrimmedString(formOf([["cardName", "  Tea Leaf  "]]), "cardName")).toBe("Tea Leaf");
    });
  });

  describe("optionalInt & requireInt", () => {
    it("parses whole numbers including 0 and negative integers", () => {
      expect(optionalInt(formOf([["value", "0"]]), "value")).toBe(0);
      expect(optionalInt(formOf([["value", "17"]]), "value")).toBe(17);
      expect(optionalInt(formOf([["value", "-2"]]), "value")).toBe(-2);
      expect(optionalInt(formOf([["value", " 5 "]]), "value")).toBe(5);
    });

    it("returns undefined for missing, blank, decimal, or non-numeric values", () => {
      expect(optionalInt(new FormData(), "value")).toBeUndefined();
      expect(optionalInt(formOf([["value", ""]]), "value")).toBeUndefined();
      expect(optionalInt(formOf([["value", "   "]]), "value")).toBeUndefined();
      expect(optionalInt(formOf([["value", "3.5"]]), "value")).toBeUndefined();
      expect(optionalInt(formOf([["value", "abc"]]), "value")).toBeUndefined();
      expect(optionalInt(formOf([["value", "Infinity"]]), "value")).toBeUndefined();
    });

    it("requireInt returns parsed integer or throws with action and key name", () => {
      expect(requireInt(formOf([["value", "20"]]), "value", "submitManualRollAction")).toBe(20);
      expect(() => requireInt(formOf([["value", ""]]), "value", "submitManualRollAction")).toThrow(
        "submitManualRollAction: value must be a whole number",
      );
      expect(() => requireInt(formOf([["value", "2.5"]]), "value", "submitManualRollAction")).toThrow(
        "submitManualRollAction: value must be a whole number",
      );
    });
  });

  describe("optionalStringList", () => {
    it("collects non-empty strings and returns undefined when none are present", () => {
      expect(optionalStringList(new FormData(), "chosenPlayerIds")).toBeUndefined();
      expect(optionalStringList(formOf([["chosenPlayerIds", ""]]), "chosenPlayerIds")).toBeUndefined();
      expect(
        optionalStringList(
          formOf([
            ["chosenPlayerIds", "p1"],
            ["chosenPlayerIds", ""],
            ["chosenPlayerIds", "p2"],
          ]),
          "chosenPlayerIds",
        ),
      ).toEqual(["p1", "p2"]);
    });
  });

  describe("readBoolean", () => {
    it('returns true only when the field equals "true"', () => {
      expect(readBoolean(formOf([["keepNew", "true"]]), "keepNew")).toBe(true);
      expect(readBoolean(formOf([["keepNew", "false"]]), "keepNew")).toBe(false);
      expect(readBoolean(formOf([["keepNew", "1"]]), "keepNew")).toBe(false);
      expect(readBoolean(new FormData(), "keepNew")).toBe(false);
    });
  });
});
