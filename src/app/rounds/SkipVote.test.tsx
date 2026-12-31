import { describe, expect, it, vi } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import type { SkipVoteState } from "@/lib/game/skipVote";
import type { HeldSpellCard, ReactionStackEntry } from "@/lib/api/types";

vi.mock("@/app/rounds/actions", () => ({
  voteSkipReactionWindowAction: vi.fn(),
  passReactionWindowAction: vi.fn(),
  castReactionSpellCardAction: vi.fn(),
  spendCourageTokenAction: vi.fn(),
}));

const { SkipVote } = await import("./SkipVote");
const { ReactionBanner } = await import("./ReactionBanner");

const past = () => new Date(Date.now() - 1_000);
const future = () => new Date(Date.now() + 20_000);

function state(overrides: Partial<SkipVoteState>): SkipVoteState {
  return { votes: 0, threshold: 2, hasVoted: false, canVote: true, waitedOn: false, graceEndsAt: past(), ...overrides };
}

function render(s: SkipVoteState): string {
  return renderToStaticMarkup(<SkipVote roundId="r1" state={s} />);
}

describe("SkipVote (issue #411)", () => {
  it("hides the control inside the grace period", () => {
    expect(render(state({ graceEndsAt: future() }))).toBe("");
  });

  it("offers a voter the Skip waiting control with the count after the grace period", () => {
    const html = render(state({ votes: 1 }));
    expect(html).toContain("Skip waiting");
    expect(html).toContain("1 of 2 votes to skip");
    expect(html).not.toContain("disabled=\"\"");
  });

  it("shows Voted, disabled, once the viewer has voted", () => {
    const html = render(state({ votes: 1, hasVoted: true }));
    expect(html).toContain("Voted");
    expect(html).toContain("disabled=\"\"");
    expect(html).not.toContain("Skip waiting");
  });

  it("shows a spectator the count only", () => {
    const html = render(state({ canVote: false, votes: 1 }));
    expect(html).toContain("1 of 2 votes to skip");
    expect(html).not.toContain("<button");
  });

  it("shows a player being waited on the notice once a vote is in, never the control", () => {
    expect(render(state({ canVote: false, waitedOn: true }))).toBe("");
    const html = render(state({ canVote: false, waitedOn: true, votes: 1 }));
    expect(html).toContain("The table is voting to skip. Pass or react now.");
    expect(html).not.toContain("Skip waiting");
  });
});

describe("ReactionBanner with a Skip vote (issue #411)", () => {
  const base = {
    roundId: "r1",
    selfPlayerId: "me",
    heldReactionCard: null,
    stack: [],
    participants: [],
  };

  it("a player who already passed sees the waiting line and the Skip waiting control", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner
        {...base}
        eligible
        alreadyPassed
        pendingPlayers={[{ playerId: "ada", displayName: "Ada" }]}
        skipVote={state({ votes: 0, threshold: 1 })}
      />,
    );
    expect(html).toContain("Waiting on Ada…");
    expect(html).toContain("Skip waiting");
    expect(html).toContain("0 of 1 votes to skip");
  });

  it("the player being waited on sees Pass and the notice, not the control", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner
        {...base}
        eligible
        alreadyPassed={false}
        pendingPlayers={[{ playerId: "me", displayName: "Me" }]}
        skipVote={state({ votes: 1, canVote: false, waitedOn: true })}
      />,
    );
    expect(html).toContain("Pass");
    expect(html).toContain("The table is voting to skip. Pass or react now.");
    expect(html).not.toContain("Skip waiting");
  });
});

describe("ReactionBanner with a Courage Token (issue #439)", () => {
  const base = {
    roundId: "r1",
    selfPlayerId: "me",
    heldReactionCard: null,
    stack: [],
    participants: [],
    pendingPlayers: [],
    skipVote: null,
  };
  const token = { effectId: "e1", giverPlayerId: "ada", giverDisplayName: "Ada", dice: "1d6" };

  it("prompts a token holder with no Reaction card to spend it, or pass", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner {...base} eligible alreadyPassed={false} courageTokens={[token]} />,
    );
    expect(html).toContain("Courage Token</strong> from Ada");
    expect(html).toContain("Add d6");
    expect(html).toContain("Pass");
    expect(html).not.toContain("React with");
  });

  it("counts several tokens and offers the oldest", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner
        {...base}
        eligible
        alreadyPassed={false}
        courageTokens={[token, { ...token, effectId: "e2", giverPlayerId: "ben", giverDisplayName: "Ben" }]}
      />,
    );
    expect(html).toContain("from Ada (2 held)");
  });

  it("offers nothing once the holder has passed", () => {
    const html = renderToStaticMarkup(<ReactionBanner {...base} eligible alreadyPassed courageTokens={[token]} />);
    expect(html).not.toContain("Courage Token");
  });
});

describe("ReactionBanner with no legal target (issue #591)", () => {
  const base = {
    roundId: "r1",
    selfPlayerId: "me",
    stack: [],
    participants: [
      {
        playerId: "me",
        displayName: "Me",
        email: "me@example.test",
        avatarUrl: null,
        declaredAt: "2026-01-01T09:00:00Z",
        excludedAt: null,
      },
    ],
    pendingPlayers: [],
    skipVote: null,
  };
  const card = (target: "CARD" | "OPPONENT"): HeldSpellCard => ({
    instanceId: "i1",
    location: "held",
    cardName: "Mug Mirror",
    castingTime: "R",
    target,
    tier: "common",
    effectText: "",
    effectKind: null,
    edition: "4th",
  });
  const stackEntry: ReactionStackEntry = {
    castId: "c1",
    cardName: "Dunkin",
    casterId: "ada",
    casterName: "Ada",
    targetStamp: "OPPONENT",
    negated: false,
    parentCastId: null,
    seq: 1,
  };

  it("says why a card can't be played, and offers Pass (#727)", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner {...base} eligible alreadyPassed={false} heldReactionCard={card("CARD")} stack={[stackEntry]} castBlocked="Nobody to pick." />,
    );
    expect(html).toContain("Mug Mirror: Nobody to pick. Pass instead.");
    expect(html).not.toContain("React with");
  });

  it("a CARD reaction with nothing to negate shows the notice, not a dead cast form", () => {
    const html = renderToStaticMarkup(<ReactionBanner {...base} eligible alreadyPassed={false} heldReactionCard={card("CARD")} />);
    expect(html).toContain("No legal target for Mug Mirror");
    expect(html).toContain("Pass");
    expect(html).not.toContain("React with");
  });

  it("an OPPONENT reaction with no other participant shows the notice too", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner {...base} eligible alreadyPassed={false} heldReactionCard={card("OPPONENT")} />,
    );
    expect(html).toContain("No legal target for Mug Mirror");
    expect(html).not.toContain("React with");
  });

  it("a CARD reaction with a negatable cast still offers the cast", () => {
    const html = renderToStaticMarkup(
      <ReactionBanner {...base} eligible alreadyPassed={false} heldReactionCard={card("CARD")} stack={[stackEntry]} />,
    );
    expect(html).toContain("React with");
    expect(html).toContain("Dunkin (Ada)");
    expect(html).not.toContain("No legal target");
  });
});

describe("ReactionBanner with Tea-tally Spent (issue #342)", () => {
  const base = {
    roundId: "r1",
    selfPlayerId: "me",
    stack: [],
    participants: [],
    pendingPlayers: [],
    skipVote: null,
    eligible: true,
    alreadyPassed: false,
  };
  const card = (cardName: string): HeldSpellCard => ({
    instanceId: "i1",
    location: "held",
    cardName,
    castingTime: "R",
    target: "SELF",
    tier: "rare",
    effectText: "",
    effectKind: null,
    edition: "4th",
  });

  it("offers a spend amount capped at the caster's modifier", () => {
    const html = renderToStaticMarkup(<ReactionBanner {...base} heldReactionCard={card("Tea-tally Spent")} selfModifier={3} />);
    expect(html).toContain("React with");
    expect(html).toMatch(/<input[^>]*name="spendAmount"/);
    expect(html).toMatch(/<input[^>]*min="1"[^>]*max="3"/);
    expect(html).toMatch(/<input[^>]*name="spendAmount"[^>]*value="3"/);
  });

  it("no other Reaction card gets a spend amount", () => {
    const html = renderToStaticMarkup(<ReactionBanner {...base} heldReactionCard={card("Tea Leaf")} selfModifier={3} />);
    expect(html).toContain("React with");
    expect(html).not.toContain("spendAmount");
  });

  it("with no modifier to spend, says so instead of offering the cast", () => {
    const html = renderToStaticMarkup(<ReactionBanner {...base} heldReactionCard={card("Tea-tally Spent")} selfModifier={0} />);
    expect(html).toContain("no modifier to spend");
    expect(html).not.toContain("React with");
    expect(html).toContain("Pass");
  });
});
