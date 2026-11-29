import { beforeEach, describe, expect, it, vi } from "vitest";

const castReactionSpellCard = vi.fn();
vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn(async () => ({})) }));
vi.mock("@/lib/supabase/reactionWindow", () => ({
  castReactionSpellCard,
  passReactionWindow: vi.fn(),
  spendCourageToken: vi.fn(),
  voteSkipReactionWindow: vi.fn(),
}));
vi.mock("@/lib/supabase/rounds", () => ({ getRoundRoomId: vi.fn(async () => "room-1") }));
vi.mock("@/lib/supabase/realtime", () => ({ broadcastRoomChanged: vi.fn() }));
vi.mock("@/app/rounds/advanceRound", () => ({ advanceRound: vi.fn() }));

const { castReactionSpellCardAction } = await import("./actions");

function submit(fields: Record<string, string>) {
  const formData = new FormData();
  for (const [k, v] of Object.entries(fields)) formData.set(k, v);
  return castReactionSpellCardAction({ status: "idle" }, formData);
}

describe("castReactionSpellCardAction spend amount (issue #342)", () => {
  beforeEach(() => castReactionSpellCard.mockReset());

  it("passes Tea-tally Spent's spendAmount through", async () => {
    expect(await submit({ roundId: "r1", spendAmount: "2" })).toEqual({ status: "idle" });
    expect(castReactionSpellCard).toHaveBeenCalledWith({}, "r1", {
      targetPlayerId: undefined,
      targetCastId: undefined,
      spendAmount: 2,
    });
  });

  it("sends no spendAmount when the form has none", async () => {
    await submit({ roundId: "r1", targetPlayerId: "p-b" });
    expect(castReactionSpellCard).toHaveBeenCalledWith({}, "r1", {
      targetPlayerId: "p-b",
      targetCastId: undefined,
      spendAmount: undefined,
    });
  });

  it("drops a non-integer spendAmount", async () => {
    await submit({ roundId: "r1", spendAmount: "abc" });
    expect(castReactionSpellCard).toHaveBeenCalledWith({}, "r1", expect.objectContaining({ spendAmount: undefined }));
  });
});
