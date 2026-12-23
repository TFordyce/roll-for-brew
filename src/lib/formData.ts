/**
 * Typed FormData extraction helpers for Next.js Server Actions.
 * Lives outside `"use server"` modules because Next.js only allows async function exports there.
 */

export function requireString(formData: FormData, key: string, actionName: string): string {
  const raw = formData.get(key);
  if (typeof raw !== "string" || !raw) {
    throw new Error(`${actionName}: missing ${key}`);
  }
  return raw;
}

export function optionalString(formData: FormData, key: string): string | undefined {
  const raw = formData.get(key);
  return typeof raw === "string" && raw ? raw : undefined;
}

export function optionalTrimmedString(formData: FormData, key: string): string | undefined {
  const raw = formData.get(key);
  if (typeof raw !== "string") return undefined;
  const trimmed = raw.trim();
  return trimmed ? trimmed : undefined;
}

export function optionalInt(formData: FormData, key: string): number | undefined {
  const raw = formData.get(key);
  if (typeof raw !== "string" || !raw.trim()) return undefined;
  const parsed = Number(raw);
  return Number.isInteger(parsed) ? parsed : undefined;
}

export function requireInt(formData: FormData, key: string, actionName: string): number {
  const value = optionalInt(formData, key);
  if (value === undefined) {
    throw new Error(`${actionName}: ${key} must be a whole number`);
  }
  return value;
}

export function optionalStringList(formData: FormData, key: string): string[] | undefined {
  const values = formData
    .getAll(key)
    .filter((v): v is string => typeof v === "string" && v.length > 0);
  return values.length > 0 ? values : undefined;
}

export function readBoolean(formData: FormData, key: string): boolean {
  return formData.get(key) === "true";
}
