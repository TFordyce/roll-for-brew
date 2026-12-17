import { describe, expect, it, vi } from "vitest";
import { createRoomViewStore, type RoomView } from "./roomViewStore";

function view(version: number, marker = `v${version}`): RoomView {
  return { version, room: { roomId: "room-1", marker }, viewer: { playerId: "p1" } } as unknown as RoomView;
}

function manualFetch() {
  const pending: { resolve: (v: RoomView) => void; reject: (e: unknown) => void }[] = [];
  const fetchView = vi.fn(
    () =>
      new Promise<RoomView>((resolve, reject) => {
        pending.push({ resolve, reject });
      }),
  );
  return { fetchView, pending };
}

type BroadcastListener = (message: { payload: unknown }) => void;
type SubscribeStatus = "SUBSCRIBED" | "CHANNEL_ERROR" | "TIMED_OUT" | "CLOSED";

function fakeChannelClient() {
  const listeners: Record<string, BroadcastListener> = {};
  let onStatus: ((status: SubscribeStatus) => void) | undefined;
  const channel = {
    on: vi.fn((_type: "broadcast", filter: { event: string }, callback: BroadcastListener) => {
      listeners[filter.event] = callback;
      return channel;
    }),
    subscribe: vi.fn((cb?: (status: SubscribeStatus) => void) => {
      onStatus = cb;
    }),
  };
  const client = {
    channel: vi.fn(() => channel),
    removeChannel: vi.fn(),
  };
  return {
    client,
    channel,
    listeners,
    emit: (event: string, payload: unknown) => {
      const l = listeners[event];
      if (!l) throw new Error(`no listener for "${event}"`);
      l({ payload });
    },
    status: (s: SubscribeStatus) => onStatus?.(s),
  };
}

const ANIMATION_EVENTS = ["round-revealed", "layer-tied", "layer-rolls-revealed"] as const;

const RETIRED_EVENTS = [
  "round-cancelled",
  "round-closed",
  "reaction-window-changed",
  "player-declared-in",
  "player-withdrew",
  "round-started",
  "spell-cast-changed",
  "order-changed",
  "round-replay-changed",
];

const flush = () => new Promise((r) => setTimeout(r, 0));

describe("createRoomViewStore", () => {
  it("starts on the server-rendered initial view", () => {
    const { fetchView } = manualFetch();
    const store = createRoomViewStore({ initialView: view(1), fetchView });
    expect(store.getSnapshot()).toEqual(view(1));
  });

  it("applies a refetched view and notifies subscribers", async () => {
    const { fetchView, pending } = manualFetch();
    const store = createRoomViewStore({ initialView: view(1), fetchView });
    const listener = vi.fn();
    store.subscribe(listener);

    store.refetch();
    pending[0]!.resolve(view(2));
    await flush();

    expect(store.getSnapshot()).toEqual(view(2));
    expect(listener).toHaveBeenCalledTimes(1);
  });

  describe("coalescing", () => {
    it("starts a fetch immediately when idle", () => {
      const { fetchView } = manualFetch();
      const store = createRoomViewStore({ initialView: view(1), fetchView });
      store.refetch();
      expect(fetchView).toHaveBeenCalledTimes(1);
    });

    it("folds any number of refetches during a fetch into one follow-up", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(1), fetchView });

      store.refetch();
      store.refetch();
      store.refetch();
      store.refetch();
      expect(fetchView).toHaveBeenCalledTimes(1);

      pending[0]!.resolve(view(2));
      await flush();
      expect(fetchView).toHaveBeenCalledTimes(2);

      pending[1]!.resolve(view(3));
      await flush();
      expect(fetchView).toHaveBeenCalledTimes(2);
      expect(store.getSnapshot()).toEqual(view(3));
    });

    it("does not follow up when nothing asked during the fetch", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(1), fetchView });

      store.refetch();
      pending[0]!.resolve(view(2));
      await flush();

      expect(fetchView).toHaveBeenCalledTimes(1);
    });

    it("keeps the current view on a failed fetch, reports it, and still runs the queued follow-up", async () => {
      const { fetchView, pending } = manualFetch();
      const onError = vi.fn();
      const store = createRoomViewStore({ initialView: view(1), fetchView, onError });

      store.refetch();
      store.refetch();
      pending[0]!.reject(new Error("boom"));
      await flush();

      expect(onError).toHaveBeenCalledWith(expect.objectContaining({ message: "boom" }));
      expect(store.getSnapshot()).toEqual(view(1));
      expect(fetchView).toHaveBeenCalledTimes(2);

      pending[1]!.resolve(view(2));
      await flush();
      expect(store.getSnapshot()).toEqual(view(2));
    });

    it("can fetch again after a failure with nothing queued", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(1), fetchView, onError: () => {} });

      store.refetch();
      pending[0]!.reject(new Error("boom"));
      await flush();
      store.refetch();

      expect(fetchView).toHaveBeenCalledTimes(2);
    });
  });

  describe("ordering", () => {
    it("drops a response from an older request that lands after a newer one was applied", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(1), fetchView });

      store.refetch();
      store.applyServerView(view(3));
      pending[0]!.resolve(view(5));
      await flush();

      expect(store.getSnapshot()).toEqual(view(3));
    });

    it("drops a response whose version is lower than the one already held", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(4), fetchView });

      store.refetch();
      pending[0]!.resolve(view(3));
      await flush();

      expect(store.getSnapshot()).toEqual(view(4));
    });

    it("applies a response at the same version (derived fields such as the stall deadline can move without a bump)", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(4, "old"), fetchView });

      store.refetch();
      pending[0]!.resolve(view(4, "new"));
      await flush();

      expect(store.getSnapshot()).toEqual(view(4, "new"));
    });

    it("compares versions numerically when the API sends the int64 as a string", async () => {
      const { fetchView, pending } = manualFetch();
      const store = createRoomViewStore({ initialView: view(9), fetchView });

      store.refetch();
      pending[0]!.resolve({ ...view(0), version: "10" } as unknown as RoomView);
      await flush();

      expect(store.getSnapshot().version).toBe("10");
    });
  });

  describe("single Realtime channel and animation events", () => {
    it("opens one room channel for room-changed and the three animation events, with none of the retired events", () => {
      const { fetchView } = manualFetch();
      const { client, listeners } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });

      store.connectChannel(client, "room-1");

      expect(client.channel).toHaveBeenCalledTimes(1);
      expect(client.channel).toHaveBeenCalledWith("room:room-1");
      expect([...Object.keys(listeners)].sort()).toEqual([...ANIMATION_EVENTS, "room-changed"].sort());
      for (const retired of RETIRED_EVENTS) expect(listeners).not.toHaveProperty(retired);
    });

    it.each(ANIMATION_EVENTS)("refetches on %s, whichever round it names", async (event) => {
      const { fetchView, pending } = manualFetch();
      const { client, emit } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });
      store.connectChannel(client, "room-1");

      emit(event, { roundId: "any-round" });
      expect(fetchView).toHaveBeenCalledTimes(1);

      pending[0]!.resolve(view(2));
      await flush();
      expect(store.getSnapshot()).toEqual(view(2));
    });

    it("refetches on every room-changed, whatever version it announces, coalescing concurrent hints", async () => {
      const { fetchView, pending } = manualFetch();
      const { client, emit } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });
      store.connectChannel(client, "room-1");

      emit("room-changed", { version: 5 });
      emit("room-changed", { version: 1 });
      emit("room-changed", {});

      expect(fetchView).toHaveBeenCalledTimes(1);
      pending[0]!.resolve(view(5));
      await flush();
      expect(fetchView).toHaveBeenCalledTimes(2);
    });

    it("refetches each time the channel (re)subscribes, and ignores non-SUBSCRIBED statuses", async () => {
      const { fetchView, pending } = manualFetch();
      const { client, status } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });
      store.connectChannel(client, "room-1");

      status("SUBSCRIBED");
      expect(fetchView).toHaveBeenCalledTimes(1);
      pending[0]!.resolve(view(2));
      await flush();

      status("CHANNEL_ERROR");
      status("CLOSED");
      expect(fetchView).toHaveBeenCalledTimes(1);

      status("SUBSCRIBED");
      expect(fetchView).toHaveBeenCalledTimes(2);
    });

    it("removes the channel on cleanup", () => {
      const { fetchView } = manualFetch();
      const { client, channel } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });

      const unsubscribe = store.connectChannel(client, "room-1");
      unsubscribe();

      expect(client.removeChannel).toHaveBeenCalledWith(channel);
    });

    it("dispatches round-filtered animation hints from the same single channel without opening extra channels", () => {
      const { fetchView } = manualFetch();
      const { client, emit } = fakeChannelClient();
      const store = createRoomViewStore({ initialView: view(1), fetchView });
      store.connectChannel(client, "room-1");

      const onLayerRolls = vi.fn();
      const onRevealed = vi.fn();
      const onTied = vi.fn();
      const onAllRoundsTied = vi.fn();

      const unsubRound1 = store.subscribeAnimationEvents("round-1", {
        "layer-rolls-revealed": onLayerRolls,
        "round-revealed": onRevealed,
        "layer-tied": onTied,
      });
      const unsubAll = store.subscribeAnimationEvents(null, {
        "layer-tied": onAllRoundsTied,
      });

      expect(client.channel).toHaveBeenCalledTimes(1);

      // Events for another round are filtered out for round-1, passed to null-filtered listener.
      emit("round-revealed", { roundId: "round-2", layer: 0, brewerId: "p1", cupsMade: 2, rolls: [] });
      emit("layer-tied", { roundId: "round-2", layer: 1, tiedPlayerIds: ["p1", "p2"] });
      expect(onRevealed).not.toHaveBeenCalled();
      expect(onTied).not.toHaveBeenCalled();
      expect(onAllRoundsTied).toHaveBeenCalledTimes(1);

      // Matching round events are delivered to round-1 listener.
      const rollsPayload = { roundId: "round-1", layer: 0, rolls: [{ playerId: "p1", value: 12, discardedValue: null, enteredByAdmin: false }] };
      const revealedPayload = { roundId: "round-1", layer: 0, brewerId: "p2", cupsMade: 2, rolls: rollsPayload.rolls };
      const tiedPayload = { roundId: "round-1", layer: 1, tiedPlayerIds: ["p1", "p2"] };

      emit("layer-rolls-revealed", rollsPayload);
      emit("round-revealed", revealedPayload);
      emit("layer-tied", tiedPayload);

      expect(onLayerRolls).toHaveBeenCalledWith(rollsPayload);
      expect(onRevealed).toHaveBeenCalledWith(revealedPayload);
      expect(onTied).toHaveBeenCalledWith(tiedPayload);
      expect(onAllRoundsTied).toHaveBeenCalledTimes(2);

      // Unsubscribing one animation listener stops delivery to it without closing the channel.
      unsubRound1();
      emit("layer-tied", tiedPayload);
      expect(onTied).toHaveBeenCalledTimes(1);
      expect(onAllRoundsTied).toHaveBeenCalledTimes(3);
      expect(client.removeChannel).not.toHaveBeenCalled();

      unsubAll();
    });

    it("applies a versionless room-changed refetch via request-sequence ordering", async () => {
      const fetchView = vi.fn(async () => view(5, "after-write"));
      const store = createRoomViewStore({ initialView: view(5, "before"), fetchView });
      const { client, emit } = fakeChannelClient();
      store.connectChannel(client, "room-1");

      emit("room-changed", {});
      await vi.waitFor(() => expect(store.getSnapshot()).toEqual(view(5, "after-write")));
      expect(fetchView).toHaveBeenCalledTimes(1);
    });
  });
});
