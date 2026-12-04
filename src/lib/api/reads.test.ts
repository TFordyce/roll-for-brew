import { describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, createApiClient } from "./client";
import { getIsAdmin, getPlayer } from "@/lib/supabase/players";

function recordingClient(body: unknown = []) {
  const calls: { method: string; url: string; body?: string }[] = [];
  const fetchImpl = (async (url: string, init: RequestInit) => {
    calls.push({ method: init.method ?? "GET", url, body: init.body as string | undefined });
    return new Response(init.method === "PUT" ? null : JSON.stringify(body), { status: init.method === "PUT" ? 204 : 200 });
  }) as unknown as typeof fetch;
  return { api: createApiClient("https://api.example/", async () => "token", fetchImpl), calls };
}

describe("#663 read endpoints", () => {
  it("builds query strings, repeating array params", async () => {
    const { api, calls } = recordingClient();
    await api.listPlayers({ ids: ["a", "b c"] });
    await api.listPlayers({ isTest: false });
    await api.getTodaysModifiers(["x", "y"]);
    await api.getCupsMadeLeaderboard("last_30_days");
    await api.listRecentRounds(50);
    expect(calls.map((c) => c.url)).toEqual([
      "https://api.example/players?ids=a&ids=b+c",
      "https://api.example/players?isTest=false",
      "https://api.example/rooms/today/modifiers?ids=x&ids=y",
      "https://api.example/stats/cups-made?window=last_30_days",
      "https://api.example/rounds/recent?limit=50",
    ]);
  });

  it("writes only the caller's own settings and usuals", async () => {
    const { api, calls } = recordingClient();
    await api.setMySettings("both");
    await api.setMyUsualDrink("tea", { milk: "Oat", sugar: "None", decaf: true });
    expect(calls).toEqual([
      { method: "PUT", url: "https://api.example/me/settings", body: JSON.stringify({ rollInputMode: "both" }) },
      { method: "PUT", url: "https://api.example/me/usual-drinks/tea", body: JSON.stringify({ milk: "Oat", sugar: "None", decaf: true }) },
    ]);
  });

  it("maps a missing player to null and not-admin", async () => {
    const supabase = {} as SupabaseClient;
    const missing = () => ({
      getPlayer: async () => {
        throw new ApiError("/players/x", 404, "player_not_found");
      },
      listPlayers: async () => [],
    });
    expect(await getPlayer(supabase, "x", missing)).toBeNull();
    expect(await getIsAdmin(supabase, "x", missing)).toBe(false);

    const failing = () => ({
      getPlayer: async () => {
        throw new ApiError("/players/x", 500, "internal_error");
      },
      listPlayers: async () => [],
    });
    await expect(getPlayer(supabase, "x", failing)).rejects.toBeInstanceOf(ApiError);
  });
});
