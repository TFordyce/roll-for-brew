import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createFakeTreeRenderer } from "./fakeTreeRenderer";
import type { RoomView } from "./roomViewStore";
import type { RoundRecapData } from "@/lib/api/roundRecap";
import type { DiceRevealController } from "@/app/rounds/useDiceReveal";

const renderer = vi.hoisted(() => ({ current: null as ReturnType<typeof createFakeTreeRenderer> | null }));

vi.mock("react", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react")>();
  const delegate = <K extends keyof ReturnType<typeof createFakeTreeRenderer>["hooks"]>(key: K) => {
    return (...args: unknown[]) => {
      const active = renderer.current;
      if (active) return (active.hooks[key] as (...a: unknown[]) => unknown)(...args);
      return (actual[key] as (...a: unknown[]) => unknown)(...args);
    };
  };
  return {
    ...actual,
    useState: delegate("useState"),
    useRef: delegate("useRef"),
    useCallback: delegate("useCallback"),
    useMemo: delegate("useMemo"),
    useContext: delegate("useContext"),
    useEffect: delegate("useEffect"),
    useSyncExternalStore: delegate("useSyncExternalStore"),
    useActionState: delegate("useActionState"),
  };
});

vi.mock("react-dom", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react-dom")>();
  return { ...actual, useFormStatus: () => ({ pending: false }) };
});

vi.mock("@/app/rounds/actions", () => ({
  voteSkipReactionWindowAction: vi.fn(),
  passReactionWindowAction: vi.fn(),
  castReactionSpellCardAction: vi.fn(),
  spendCourageTokenAction: vi.fn(),
  confirmRoundReplayAction: vi.fn(),
  declineRoundReplayAction: vi.fn(),
}));

vi.mock("@/app/rounds/RollInputPicker", () => ({
  RollInputPicker: () => <div>ROLL_PICKER</div>,
}));

const getRoundRecapMock = vi.fn<(...args: unknown[]) => Promise<RoundRecapData | null>>(async () => null);
vi.mock("@/lib/api/browser", () => ({ browserApi: () => ({}) }));
vi.mock("@/lib/api/roundRecap", () => ({ getRoundRecap: (...args: unknown[]) => getRoundRecapMock(...args) }));

const { RoomViewProvider, useRoomAnimationEvents, useRoomRefresh } = await import("./RoomViewProvider");
const { ReactionBanner } = await import("@/app/rounds/ReactionBanner");
const { RoundReplayPrompt } = await import("@/app/rounds/RoundReplayPrompt");
const { TieBanner } = await import("@/app/rounds/TieBanner");
const { RoundReveal } = await import("@/app/rounds/RoundReveal");

type BroadcastListener = (message: { payload: unknown }) => void;

function fakeChannelClient() {
  const listeners: Record<string, BroadcastListener> = {};
  const channel = {
    on: vi.fn((_type: "broadcast", filter: { event: string }, callback: BroadcastListener) => {
      listeners[filter.event] = callback;
      return channel;
    }),
    subscribe: vi.fn(),
  };
  const client = {
    channel: vi.fn(() => channel),
    removeChannel: vi.fn(),
  };
  return {
    client,
    channel,
    emit: (event: string, payload: unknown) => {
      const listener = listeners[event];
      if (!listener) throw new Error(`no listener for "${event}"`);
      listener({ payload });
    },
  };
}

function makeView(overrides: {
  version?: number;
  activeRoundId?: string | null;
  tieBanner?: boolean;
  nextStallDeadline?: string | null;
  dbNow?: string;
} = {}): RoomView {
  const activeRoundId = overrides.activeRoundId === undefined ? "round-1" : overrides.activeRoundId;
  return {
    version: overrides.version ?? 1,
    room: {
      roomId: "room-1",
      isTest: false,
      roster: [],
      activeRound: activeRoundId
        ? {
            roundId: activeRoundId,
            startedBy: "p1",
            status: "closed",
            startedAt: "2026-01-01T09:00:00Z",
            closedAt: "2026-01-01T09:01:00Z",
            currentLayer: overrides.tieBanner ? 1 : 0,
            isTiePhase: Boolean(overrides.tieBanner),
            participants: [],
            tiedParticipants: [],
            rolledPlayerIds: [],
            expectedRollerIds: [],
          }
        : null,
      history: [],
      nextStallDeadline: overrides.nextStallDeadline ?? null,
      dbNow: overrides.dbNow ?? "2026-01-01T09:00:00Z",
      namesByPlayerId: { p1: "Ada", p2: "Ben" },
    },
    viewer: {
      playerId: "p1",
      panels: {
        tieBanner: Boolean(overrides.tieBanner),
      },
    },
  } as unknown as RoomView;
}

function fakeDie(): DiceRevealController {
  return {
    state: { phase: "idle" },
    rollSubmitted: vi.fn(),
    rollResolved: vi.fn(),
    resolverOutputArrived: vi.fn(),
    dismiss: vi.fn(),
  };
}

function stubDocument() {
  const listeners: Record<string, Set<() => void>> = {};
  const doc = {
    visibilityState: "hidden" as "hidden" | "visible",
    addEventListener: vi.fn((type: string, cb: () => void) => {
      listeners[type] ??= new Set();
      listeners[type]!.add(cb);
    }),
    removeEventListener: vi.fn((type: string, cb: () => void) => {
      listeners[type]?.delete(cb);
    }),
  };
  vi.stubGlobal("document", doc);
  return {
    doc,
    emitVisibility: (state: "hidden" | "visible") => {
      doc.visibilityState = state;
      for (const cb of [...(listeners.visibilitychange ?? [])]) cb();
    },
  };
}

const flush = () => new Promise((r) => setTimeout(r, 0));

describe("RoomViewProvider", () => {
  let tree: ReturnType<typeof createFakeTreeRenderer>;

  beforeEach(() => {
    vi.clearAllMocks();
    getRoundRecapMock.mockResolvedValue(null);
    tree = createFakeTreeRenderer();
    renderer.current = tree;
  });

  afterEach(() => {
    tree.unmount();
    renderer.current = null;
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("opens exactly 1 Realtime channel when mounted with all room panels, and cleans it up on unmount", () => {
    const { doc } = stubDocument();
    const { client, channel } = fakeChannelClient();
    const fetchView = vi.fn(async () => makeView({ version: 2, tieBanner: true }));

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 1, tieBanner: true })}
        fetchView={fetchView}
        channelClient={client}
      >
        <ReactionBanner
          roundId="round-1"
          selfPlayerId="p1"
          eligible={false}
          alreadyPassed={false}
          heldReactionCard={null}
          stack={[]}
          participants={[]}
          pendingPlayers={[]}
          skipVote={null}
        />
        <RoundReplayPrompt roundId="round-1" isCaster={false} casterDisplayName="Ada" />
        <TieBanner
          roundId="round-1"
          tiedParticipants={[
            { playerId: "p1", displayName: "Ada", email: "ada@example.test", avatarUrl: null, modifier: 0, excludedAt: null },
            { playerId: "p2", displayName: "Ben", email: "ben@example.test", avatarUrl: null, modifier: 0, excludedAt: null },
          ]}
          selfPlayerId="p1"
          ownRoll={null}
          rollInputMode="in_app_only"
        />
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={[
            { playerId: "p1", displayName: "Ada", email: "ada@example.test", modifier: 0 },
            { playerId: "p2", displayName: "Ben", email: "ben@example.test", modifier: 0 },
          ]}
          selfPlayerId="p1"
          ownRoll={null}
          die={fakeDie()}
        />
      </RoomViewProvider>,
    );

    expect(client.channel).toHaveBeenCalledTimes(1);
    expect(client.channel).toHaveBeenCalledWith("room:room-1");
    expect(channel.subscribe).toHaveBeenCalledTimes(1);
    expect(doc.addEventListener).toHaveBeenCalledWith("visibilitychange", expect.any(Function));

    mounted.unmount();

    expect(client.removeChannel).toHaveBeenCalledTimes(1);
    expect(client.removeChannel).toHaveBeenCalledWith(channel);
    expect(doc.removeEventListener).toHaveBeenCalledWith("visibilitychange", expect.any(Function));
  });

  it("drives TieBanner visibility directly from RoomView without needing a round-revealed broadcast", async () => {
    stubDocument();
    const { client, emit } = fakeChannelClient();
    const fetchView = vi.fn(async () => makeView({ version: 2, activeRoundId: null, tieBanner: false }));

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 1, activeRoundId: "round-1", tieBanner: true })}
        fetchView={fetchView}
        channelClient={client}
      >
        <TieBanner
          roundId="round-1"
          tiedParticipants={[
            { playerId: "p1", displayName: "Ada", email: "ada@example.test", avatarUrl: null, modifier: 0, excludedAt: null },
            { playerId: "p2", displayName: "Ben", email: "ben@example.test", avatarUrl: null, modifier: 0, excludedAt: null },
          ]}
          selfPlayerId="p1"
          ownRoll={null}
          rollInputMode="in_app_only"
        />
      </RoomViewProvider>,
    );

    expect(mounted.html()).toContain("Ada and Ben tied");

    // A plain room-changed refetch resolves the round without any round-revealed broadcast.
    emit("room-changed", { version: 2 });
    await flush();

    expect(mounted.html()).toBe("");
  });

  it("dispatches all three animation events from the single channel without duplicate refetches", () => {
    stubDocument();
    const { client, emit } = fakeChannelClient();
    const pending: Array<() => void> = [];
    const fetchView = vi.fn(
      () =>
        new Promise<RoomView>((resolve) => {
          pending.push(() => resolve(makeView({ version: 2 })));
        }),
    );

    const onRolls = vi.fn();
    const onRevealed = vi.fn();
    const onTied = vi.fn();

    function AnimationProbe() {
      useRoomAnimationEvents("round-1", {
        "layer-rolls-revealed": onRolls,
        "round-revealed": onRevealed,
        "layer-tied": onTied,
      });
      return null;
    }

    tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 1 })}
        fetchView={fetchView}
        channelClient={client}
      >
        <AnimationProbe />
      </RoomViewProvider>,
    );

    emit("layer-rolls-revealed", { roundId: "round-1", layer: 0, rolls: [] });
    emit("layer-tied", { roundId: "round-1", layer: 1, tiedPlayerIds: ["p1", "p2"] });
    emit("round-revealed", { roundId: "round-1", layer: 0, brewerId: "p1", cupsMade: 2, rolls: [] });

    expect(client.channel).toHaveBeenCalledTimes(1);
    expect(onRolls).toHaveBeenCalledTimes(1);
    expect(onTied).toHaveBeenCalledTimes(1);
    expect(onRevealed).toHaveBeenCalledTimes(1);
    // Coalesced while the first refetch is still in flight — never one refetch per child.
    expect(fetchView).toHaveBeenCalledTimes(1);
  });

  it("refetches on tab visibility and on nextStallDeadline", async () => {
    vi.useFakeTimers();
    const { emitVisibility } = stubDocument();
    const { client } = fakeChannelClient();
    const deadlineView = makeView({
      version: 1,
      dbNow: "2026-01-01T09:00:00.000Z",
      nextStallDeadline: "2026-01-01T09:00:05.000Z",
    });
    const fetchView = vi.fn(async () => ({ ...deadlineView, version: 2 }) as unknown as RoomView);

    tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={deadlineView}
        fetchView={fetchView}
        channelClient={client}
      >
        <div />
      </RoomViewProvider>,
    );

    emitVisibility("hidden");
    expect(fetchView).not.toHaveBeenCalled();

    emitVisibility("visible");
    expect(fetchView).toHaveBeenCalledTimes(1);
    await Promise.resolve();

    await vi.advanceTimersByTimeAsync(6_000);
    expect(fetchView).toHaveBeenCalledTimes(2);
  });

  it("throws from useRoomRefresh outside a RoomViewProvider (no dead router.refresh fallback)", () => {
    function Orphan() {
      useRoomRefresh();
      return null;
    }

    expect(() => tree.mount(<Orphan />)).toThrow("useRoomRefresh needs a RoomViewProvider");
  });
});
