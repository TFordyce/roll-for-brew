import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, createApiClient, type ApiClient } from "@/lib/api/client";
import {
  addToWhitelist,
  listWhitelist,
  removeFromWhitelist,
  splitEmails,
  whitelistFailureMessage,
} from "./adminWhitelist";

// #679: the whitelist goes through the C# API, never PostgREST.
function fake() {
  const rpc = vi.fn();
  const from = vi.fn();
  return { supabase: { from, rpc } as unknown as SupabaseClient, rpc, from };
}

const api = () =>
  ({
    adminListWhitelist: vi.fn(async () => [{ email: "a@x.test", createdAt: "2026-12-07T10:00:00Z" }]),
    adminAddToWhitelist: vi.fn(async () => ({ added: ["b@x.test"], alreadyWhitelisted: ["a@x.test"] })),
    adminRemoveFromWhitelist: vi.fn(async () => {}),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

describe("admin whitelist wrappers (#679)", () => {
  it("list, add and remove call the API and never PostgREST", async () => {
    const f = fake();
    const a = api();
    expect(await listWhitelist(f.supabase, () => a)).toEqual([{ email: "a@x.test", createdAt: "2026-12-07T10:00:00Z" }]);
    expect(await addToWhitelist(f.supabase, ["B@x.test", "a@x.test"], () => a)).toEqual({
      added: ["b@x.test"],
      alreadyWhitelisted: ["a@x.test"],
    });
    expect(a.adminAddToWhitelist).toHaveBeenCalledWith(["B@x.test", "a@x.test"]);
    await removeFromWhitelist(f.supabase, "a@x.test", () => a);
    expect(a.adminRemoveFromWhitelist).toHaveBeenCalledWith("a@x.test");
    expect(f.from).not.toHaveBeenCalled();
    expect(f.rpc).not.toHaveBeenCalled();
  });

  it("splits a pasted list on commas, semicolons and whitespace", () => {
    expect(splitEmails(" a@x.test,b@x.test;\n c@x.test\t\n")).toEqual(["a@x.test", "b@x.test", "c@x.test"]);
    expect(splitEmails(" , \n")).toEqual([]);
  });

  it("turns the API's refusals into messages and leaves anything else to the caller", () => {
    expect(whitelistFailureMessage(new ApiError("/x", 400, "whitelist_email_invalid", "not a valid email: nope")))
      .toBe("Not a valid email: nope.");
    expect(whitelistFailureMessage(new ApiError("/x", 403, "admin_required", "caller is not an admin")))
      .toBe("Only an admin can change the whitelist.");
    expect(whitelistFailureMessage(new ApiError("/x", 404, "whitelist_email_not_found")))
      .toBe("That email is no longer on the whitelist.");
    expect(whitelistFailureMessage(new ApiError("/x", 500, "internal_error"))).toBeNull();
    expect(whitelistFailureMessage(new Error("boom"))).toBeNull();
  });

  it("the client posts the emails and escapes the email in the remove path", async () => {
    const f = vi.fn(async () => new Response(JSON.stringify({ added: [], alreadyWhitelisted: [] }), { status: 200 }));
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    await c.adminAddToWhitelist(["a@x.test"]);
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/admin/whitelist",
      expect.objectContaining({ method: "POST", body: JSON.stringify({ emails: ["a@x.test"] }) }),
    );
    f.mockResolvedValueOnce(new Response(null, { status: 204 }));
    await c.adminRemoveFromWhitelist("a+b@x.test");
    expect(f).toHaveBeenLastCalledWith("https://api.test/admin/whitelist/a%2Bb%40x.test", expect.objectContaining({ method: "DELETE" }));
  });
});
