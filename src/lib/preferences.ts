import { cookies } from "next/headers";

const COOKIE_OPTIONS = {
  httpOnly: true,
  sameSite: "lax",
  path: "/",
  maxAge: 60 * 60 * 24 * 365,
} as const;

async function getBooleanCookie(name: string): Promise<boolean> {
  const cookieStore = await cookies();
  return cookieStore.get(name)?.value === "true";
}

async function setBooleanCookie(name: string, enabled: boolean): Promise<void> {
  const cookieStore = await cookies();
  if (enabled) {
    cookieStore.set(name, "true", COOKIE_OPTIONS);
  } else {
    cookieStore.delete(name);
  }
}

const ADMIN_MODE_COOKIE = "admin_mode";

export function getAdminModeEnabled(): Promise<boolean> {
  return getBooleanCookie(ADMIN_MODE_COOKIE);
}

export function setAdminModeEnabled(enabled: boolean): Promise<void> {
  return setBooleanCookie(ADMIN_MODE_COOKIE, enabled);
}

// Whether the viewer's own die waits for the shared reveal instead of landing
// as soon as their value arrives.
//
// A viewing preference, not a player setting: per-browser and cookie-backed,
// mirroring Admin Mode. It never touches `player_settings`, the room view DTO,
// or the database — the default (no cookie) is the early landing.
const HOLD_OWN_DIE_COOKIE = "dice_hold_own_die";

export function getHoldOwnDieUntilReveal(): Promise<boolean> {
  return getBooleanCookie(HOLD_OWN_DIE_COOKIE);
}

export function setHoldOwnDieUntilReveal(enabled: boolean): Promise<void> {
  return setBooleanCookie(HOLD_OWN_DIE_COOKIE, enabled);
}
