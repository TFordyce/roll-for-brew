import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createFakeTreeRenderer, findElements } from "@/lib/room/fakeTreeRenderer";
import type { RoomView } from "@/lib/room/roomViewStore";
import type { RoundRecapData } from "@/lib/api/roundRecap";
import { createPlaybackLedger } from "@/lib/game/revealPlayback";
import type { LayerRollsRevealedPayload } from "@/lib/supabase/realtime";
import type { DiceRevealController } from "./useDiceReveal";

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

const getRoundRecapMock = vi.fn<(...args: unknown[]) => Promise<RoundRecapData | null>>(async () => null);
vi.mock("@/lib/api/browser", () => ({ browserApi: () => ({}) }));
vi.mock("@/lib/api/roundRecap", () => ({ getRoundRecap: (...args: unknown[]) => getRoundRecapMock(...args) }));

const { RoomViewProvider } = await import("@/lib/room/RoomViewProvider");
const { RoundReveal, deriveBrewerIdFromRecap } = await import("./RoundReveal");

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

const participants = [
  { playerId: "p1", displayName: "Ada Lovelace", email: "ada@example.test", modifier: 2 },
  { playerId: "p2", displayName: "Ben Stone", email: "ben@example.test", modifier: 0 },
];

function makeView(overrides: {
  version?: number;
  isTest?: boolean;
  history?: Array<{
    roundId: string;
    resolvedAt: string | null;
    cupsMade: number | null;
    brewerId: string | null;
    brewerName: string | null;
  }>;
} = {}): RoomView {
  return {
    version: overrides.version ?? 1,
    room: {
      roomId: "room-1",
      isTest: overrides.isTest ?? false,
      roster: [],
      activeRound: null,
      history: overrides.history ?? [],
      nextStallDeadline: null,
      dbNow: "2026-01-01T09:00:00Z",
      namesByPlayerId: { p1: "Ada Lovelace", p2: "Ben Stone" },
    },
    viewer: {
      playerId: "p1",
      panels: {},
    },
  } as unknown as RoomView;
}

function makeRecap(overrides: Partial<RoundRecapData> = {}): RoundRecapData {
  return {
    resolved: true,
    layerZeroOutcome: "brewer",
    trace: [],
    summary: [
      { playerId: "p1", roll: 14, snapshot: 2, composed: 2, total: 16, nat: null, diceReduced: false },
      { playerId: "p2", roll: 5, snapshot: 0, composed: 0, total: 5, nat: null, diceReduced: false },
    ],
    provisional: false,
    casts: [],
    scrappedGenerations: [],
    layers: [
      {
        layer: 0,
        rolls: [
          { playerId: "p1", value: 14, modifierSnapshot: 2, discardedValue: 7, enteredByAdmin: true },
          { playerId: "p2", value: 5, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false },
        ],
      },
    ],
    layerParticipants: [
      { layer: 0, playerId: "p1" },
      { layer: 0, playerId: "p2" },
    ],
    reactionSkips: [],
    ...overrides,
  };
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

const flush = () => new Promise((r) => setTimeout(r, 0));

describe("deriveBrewerIdFromRecap", () => {
  it("returns null for unresolved or provisional recaps", () => {
    expect(deriveBrewerIdFromRecap(makeRecap({ resolved: false }))).toBeNull();
    expect(deriveBrewerIdFromRecap(makeRecap({ resolved: true, provisional: true }))).toBeNull();
  });

  it("picks the lowest total from layer-0 summary", () => {
    expect(deriveBrewerIdFromRecap(makeRecap())).toBe("p2");
  });

  it("honours nat 1 and nat 20 standings from summary", () => {
    expect(
      deriveBrewerIdFromRecap(
        makeRecap({
          summary: [
            { playerId: "p1", roll: 1, snapshot: 10, composed: 10, total: 11, nat: "nat1", diceReduced: false },
            { playerId: "p2", roll: 3, snapshot: 0, composed: 0, total: 3, nat: null, diceReduced: false },
          ],
        }),
      ),
    ).toBe("p1");

    expect(
      deriveBrewerIdFromRecap(
        makeRecap({
          summary: [
            { playerId: "p1", roll: 20, snapshot: -5, composed: -5, total: 15, nat: "nat20", diceReduced: false },
            { playerId: "p2", roll: 18, snapshot: 0, composed: 0, total: 18, nat: null, diceReduced: false },
          ],
        }),
      ),
    ).toBe("p2");
  });

  it("picks the brewer from the highest tie-break layer when layers > 0 exist", () => {
    expect(
      deriveBrewerIdFromRecap(
        makeRecap({
          layerZeroOutcome: "tie",
          layers: [
            {
              layer: 0,
              rolls: [
                { playerId: "p1", value: 10, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false },
                { playerId: "p2", value: 10, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false },
              ],
            },
            {
              layer: 1,
              rolls: [
                { playerId: "p1", value: 4, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false },
                { playerId: "p2", value: 15, modifierSnapshot: 0, discardedValue: null, enteredByAdmin: false },
              ],
            },
          ],
        }),
      ),
    ).toBe("p1");
  });

  it("honours applied tea-maker overrides and brewer immunity fallthrough in trace", () => {
    expect(
      deriveBrewerIdFromRecap(
        makeRecap({
          trace: [
            {
              index: 1,
              displayKind: "tea_maker_override",
              detail: {
                kind: "tea_maker_override",
                overrideReason: null,
                failedOverrideCondition: null,
                pickedBy: null,
                passedOver: [],
              },
              sourceCast: { castId: "c1", activeEffectId: null, cardName: "Last Drip", casterPlayerId: "p2" },
              targetPlayer: "p1",
              before: { type: "status", value: null },
              after: { type: "status", value: "brewer" },
              outcome: "applied",
              negated: false,
              backfire: false,
            },
          ],
        }),
      ),
    ).toBe("p1");

    expect(
      deriveBrewerIdFromRecap(
        makeRecap({
          trace: [
            {
              index: 1,
              displayKind: "brewer_immunity",
              detail: { kind: "brewer_immunity", tier: "lowest_roller", skippedCardName: null },
              sourceCast: { castId: "c2", activeEffectId: null, cardName: "Tea Cosy", casterPlayerId: "p2" },
              targetPlayer: "p2",
              before: { type: "status", value: null },
              after: { type: "status", value: "skipped" },
              outcome: "applied",
              negated: false,
              backfire: false,
            },
          ],
        }),
      ),
    ).toBe("p1");
  });
});

describe("RoundReveal", () => {
  let tree: ReturnType<typeof createFakeTreeRenderer>;

  beforeEach(() => {
    vi.clearAllMocks();
    tree = createFakeTreeRenderer();
    renderer.current = tree;
  });

  afterEach(() => {
    tree.unmount();
    renderer.current = null;
  });

  it("renders rolls, Proxy badge, and brewer highlight from RoomView + Recap with zero broadcasts delivered", async () => {
    const { client } = fakeChannelClient();
    const onLayerZeroRolls = vi.fn();
    const die = fakeDie();
    getRoundRecapMock.mockResolvedValue(makeRecap());

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({
          version: 4,
          history: [
            {
              roundId: "round-1",
              resolvedAt: "2026-01-01T09:05:00Z",
              cupsMade: 2,
              brewerId: "p2",
              brewerName: "Ben Stone",
            },
          ],
        })}
        fetchView={vi.fn(async () => makeView({ version: 4 }))}
        channelClient={client}
      >
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={participants}
          selfPlayerId="p2"
          ownRoll={5}
          die={die}
          onLayerZeroRolls={onLayerZeroRolls}
        />
      </RoomViewProvider>,
    );

    await flush();

    const html = mounted.html();
    expect(getRoundRecapMock).toHaveBeenCalledTimes(1);
    expect(html).toContain("Ada");
    expect(html).toContain("Ben");
    expect(html).toContain("Proxy");
    expect(html).toContain(">16<");
    expect(html).toContain(">5<");
    // Brewer highlight lands on Ben's badge (5), not Ada's (16).
    expect(html).toMatch(/border-gilt-bright bg-ember[^>]*>5</);
    expect(html).not.toMatch(/border-gilt-bright bg-ember[^>]*>16</);
    // Zero broadcasts -> no live Kettle modal and no Shared Dice throw replay.
    expect(html).not.toContain("Get the kettle on");
    expect(onLayerZeroRolls).not.toHaveBeenCalled();
  });

  it("renders layer-0 rolls and discarded die from Recap even when summary is not yet present (zero broadcasts)", async () => {
    const { client } = fakeChannelClient();
    getRoundRecapMock.mockResolvedValue(makeRecap({ resolved: false, summary: null }));

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 2 })}
        fetchView={vi.fn(async () => makeView({ version: 2 }))}
        channelClient={client}
      >
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={participants}
          selfPlayerId="p1"
          ownRoll={14}
          die={fakeDie()}
        />
      </RoomViewProvider>,
    );

    await flush();

    const html = mounted.html();
    expect(html).toContain("Proxy");
    expect(html).toContain("line-through\">7<");
    expect(html).not.toContain("animate-spin");
  });

  it("highlights the brewer in a Test Room (empty history) from resolved Recap with zero broadcasts", async () => {
    const { client } = fakeChannelClient();
    getRoundRecapMock.mockResolvedValue(makeRecap());

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 3, isTest: true, history: [] })}
        fetchView={vi.fn(async () => makeView({ version: 3, isTest: true, history: [] }))}
        channelClient={client}
      >
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={participants}
          selfPlayerId="p1"
          ownRoll={14}
          die={fakeDie()}
        />
      </RoomViewProvider>,
    );

    await flush();

    expect(mounted.html()).toMatch(/border-gilt-bright bg-ember[^>]*>5</);
  });

  it("refetches Recap deterministically when RoomView.version bumps, without a separate room-changed listener", async () => {
    const { client, emit } = fakeChannelClient();
    const nextView = makeView({
      version: 2,
      history: [
        {
          roundId: "round-1",
          resolvedAt: "2026-01-01T09:05:00Z",
          cupsMade: 2,
          brewerId: "p2",
          brewerName: "Ben Stone",
        },
      ],
    });
    const fetchView = vi.fn<() => Promise<RoomView>>()
      .mockResolvedValueOnce(makeView({ version: 1 }))
      .mockResolvedValueOnce(nextView);

    getRoundRecapMock
      .mockResolvedValueOnce(makeRecap({ resolved: false, summary: null, layers: [] }))
      .mockResolvedValueOnce(makeRecap());

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 1 })}
        fetchView={fetchView}
        channelClient={client}
      >
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={participants}
          selfPlayerId="p1"
          ownRoll={14}
          die={fakeDie()}
        />
      </RoomViewProvider>,
    );

    await flush();
    expect(getRoundRecapMock).toHaveBeenCalledTimes(1);

    // Same-version refresh does not re-fetch recap.
    emit("room-changed", { version: 1 });
    await flush();
    expect(getRoundRecapMock).toHaveBeenCalledTimes(1);

    // Version bump refetches recap cleanly.
    emit("room-changed", { version: 2 });
    await flush();
    await flush();
    expect(getRoundRecapMock).toHaveBeenCalledTimes(2);
    expect(mounted.html()).toMatch(/border-gilt-bright bg-ember[^>]*>5</);
  });

  it("flows live animation events through the single channel to Shared Dice and Kettle modal without duplicate refetches or replays", async () => {
    const { client, emit } = fakeChannelClient();
    const fetchView = vi.fn(async () => makeView({ version: 2 }));
    const die = fakeDie();
    const onRevealed = vi.fn();
    const ledger = createPlaybackLedger();
    const playedThrows: string[] = [];
    const onLayerZeroRolls = vi.fn((rolls: LayerRollsRevealedPayload["rolls"]) => {
      for (const roll of rolls) {
        if (ledger.claim({ roundId: "round-1", layer: 0, playerId: roll.playerId })) {
          playedThrows.push(`${roll.playerId}:${roll.value}`);
        }
      }
    });

    getRoundRecapMock.mockResolvedValue(makeRecap({ resolved: false, summary: null, layers: [] }));

    const mounted = tree.mount(
      <RoomViewProvider
        roomId="room-1"
        initialView={makeView({ version: 1 })}
        fetchView={fetchView}
        channelClient={client}
      >
        <RoundReveal
          roomId="room-1"
          roundId="round-1"
          participants={participants}
          selfPlayerId="p2"
          ownRoll={null}
          die={die}
          onLayerZeroRolls={onLayerZeroRolls}
          onRevealed={onRevealed}
        />
      </RoomViewProvider>,
    );

    await flush();
    expect(client.channel).toHaveBeenCalledTimes(1);

    const liveRolls = [
      { playerId: "p1", value: 14, discardedValue: null, enteredByAdmin: false },
      { playerId: "p2", value: 5, discardedValue: null, enteredByAdmin: false },
    ];

    emit("layer-rolls-revealed", { roundId: "round-1", layer: 0, rolls: liveRolls });
    expect(onLayerZeroRolls).toHaveBeenCalledTimes(1);
    expect(playedThrows).toEqual(["p1:14", "p2:5"]);
    expect(die.rollResolved).toHaveBeenCalledWith(5);
    expect(fetchView).toHaveBeenCalledTimes(1);

    await flush();

    // Live round-revealed carries the same layer-0 rolls: PlaybackLedger ensures zero throw replays,
    // while onRevealed + Kettle modal fire once for the brewer.
    emit("round-revealed", {
      roundId: "round-1",
      layer: 0,
      brewerId: "p2",
      cupsMade: 2,
      rolls: liveRolls,
    });

    expect(playedThrows).toEqual(["p1:14", "p2:5"]);
    expect(onRevealed).toHaveBeenCalledWith({ roundId: "round-1", participants });
    expect(mounted.html()).toContain("Get the kettle on, Ben Stone");

    // Dismissing the Kettle modal hides it, and a duplicate round-revealed does not re-open it.
    const dismissButton = findElements(mounted.tree(), (el) => el.type === "button" && el.props.children === "Show results")[0];
    expect(dismissButton).toBeDefined();
    (dismissButton!.props.onClick as () => void)();
    expect(mounted.html()).not.toContain("Get the kettle on");

    emit("round-revealed", {
      roundId: "round-1",
      layer: 0,
      brewerId: "p2",
      cupsMade: 2,
      rolls: liveRolls,
    });
    expect(mounted.html()).not.toContain("Get the kettle on");

    // layer-tied uses the same single channel and triggers one refetch without opening another channel.
    await flush();
    const callsBeforeTie = fetchView.mock.calls.length;
    emit("layer-tied", { roundId: "round-1", layer: 1, tiedPlayerIds: ["p1", "p2"] });
    expect(client.channel).toHaveBeenCalledTimes(1);
    expect(fetchView).toHaveBeenCalledTimes(callsBeforeTie + 1);
  });
});
