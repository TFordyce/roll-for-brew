import type { StatsWindow } from "./types";

/** Splits a pasted list on commas, semicolons and whitespace (newlines included). */
export function splitEmails(raw: string): string[] {
  return raw.split(/[\s,;]+/).filter((e) => e.length > 0);
}

export function windowFromParam(value: string | undefined): StatsWindow {
  return value === "last_30_days" ? "last_30_days" : "all_time";
}
