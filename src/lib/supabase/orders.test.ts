import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, type ApiClient } from "../api/client";
import { submitOrder } from "./orders";

const supabase = {} as SupabaseClient;

describe("submitOrder", () => {
  it("calls the API", async () => {
    const a = { submitOrder: vi.fn(async () => {}) } as unknown as ApiClient;
    await submitOrder(supabase, "r1", "coffee", () => a);
    expect(a.submitOrder).toHaveBeenCalledWith("r1", "coffee");
  });

  it.each([
    ["order_drink_type_invalid", "RFB28"],
    ["order_round_not_open", "RFB29"],
    ["order_window_closed", "RFB30"],
  ])("rethrows %s as %s, which the Order pickers switch on", async (problem, sqlState) => {
    const a = {
      submitOrder: vi.fn(async () => {
        throw new ApiError("/rounds/r1/order", 409, problem);
      }),
    } as unknown as ApiClient;
    await expect(submitOrder(supabase, "r1", "tea", () => a)).rejects.toMatchObject({ code: sqlState });
  });
});
