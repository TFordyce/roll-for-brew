import type { RoomViewResponse } from "@/lib/api/client";
import {
  roomChannelName,
  type LayerRollsRevealedPayload,
  type LayerTiedPayload,
  type RoomChangedPayload,
  type RoundRevealedPayload,
} from "@/lib/supabase/realtime";

export type RoomView = RoomViewResponse;

export type RoomAnimationEventMap = {
  "round-revealed": RoundRevealedPayload;
  "layer-tied": LayerTiedPayload;
  "layer-rolls-revealed": LayerRollsRevealedPayload;
};

type RoomBroadcastPayloadMap = RoomAnimationEventMap & {
  "room-changed": RoomChangedPayload;
};

export type RoomAnimationEventHandlers = {
  [K in keyof RoomAnimationEventMap]?: (payload: RoomAnimationEventMap[K]) => void;
};

export type SubscribableChannel = {
  on: (
    type: "broadcast",
    filter: { event: string },
    callback: (message: { payload: unknown }) => void,
  ) => SubscribableChannel;
  subscribe: (callback?: (status: string) => void) => unknown;
};

export type ChannelClient<T extends SubscribableChannel = SubscribableChannel> = {
  channel: (name: string) => T;
  removeChannel: (channel: T) => unknown;
};

export interface RoomViewStore {
  getSnapshot(): RoomView;
  subscribe(listener: () => void): () => void;
  refetch(): void;
  applyServerView(view: RoomView): void;
  connectChannel<T extends SubscribableChannel>(client: ChannelClient<T>, roomId: string): () => void;
  subscribeAnimationEvents(
    roundId: string | null,
    handlers: RoomAnimationEventHandlers,
  ): () => void;
}

const ANIMATION_EVENTS = [
  "round-revealed",
  "layer-tied",
  "layer-rolls-revealed",
] as const satisfies readonly (keyof RoomAnimationEventMap)[];

type UnlistedEvent = Exclude<
  keyof RoomBroadcastPayloadMap,
  (typeof ANIMATION_EVENTS)[number] | "room-changed"
>;
const _everyEventListed: [UnlistedEvent] extends [never] ? true : never = true;
void _everyEventListed;

const versionOf = (view: RoomView) => Number(view.version);

export function createRoomViewStore(opts: {
  initialView: RoomView;
  fetchView: () => Promise<RoomView>;
  onError?: (error: unknown) => void;
}): RoomViewStore {
  let snapshot = opts.initialView;
  let issued = 0;
  let appliedSeq = 0;
  let inFlight = false;
  let dirty = false;
  const listeners = new Set<() => void>();
  const animationSubscribers = new Set<{
    roundId: string | null;
    handlers: RoomAnimationEventHandlers;
  }>();

  function apply(seq: number, view: RoomView) {
    if (seq <= appliedSeq) return;
    if (versionOf(view) < versionOf(snapshot)) return;
    appliedSeq = seq;
    snapshot = view;
    for (const l of listeners) l();
  }

  async function run() {
    inFlight = true;
    try {
      do {
        dirty = false;
        const seq = ++issued;
        try {
          apply(seq, await opts.fetchView());
        } catch (error) {
          opts.onError?.(error);
        }
      } while (dirty);
    } finally {
      inFlight = false;
    }
  }

  function refetch() {
    if (inFlight) dirty = true;
    else void run();
  }

  function dispatchAnimationEvent<K extends keyof RoomAnimationEventMap>(
    event: K,
    payload: RoomAnimationEventMap[K],
  ) {
    for (const sub of [...animationSubscribers]) {
      const handler = sub.handlers[event];
      if (!handler) continue;
      if (sub.roundId !== null && payload.roundId !== sub.roundId) continue;
      handler(payload);
    }
  }

  return {
    getSnapshot: () => snapshot,
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    refetch,
    applyServerView(view) {
      apply(++issued, view);
    },
    connectChannel(client, roomId) {
      const channel = client.channel(roomChannelName(roomId));

      channel.on("broadcast", { event: "room-changed" }, () => {
        refetch();
      });

      for (const event of ANIMATION_EVENTS) {
        channel.on("broadcast", { event }, ({ payload }) => {
          dispatchAnimationEvent(event, payload as RoomAnimationEventMap[typeof event]);
          refetch();
        });
      }

      channel.subscribe((status) => {
        if (status === "SUBSCRIBED") refetch();
      });

      return () => {
        client.removeChannel(channel);
      };
    },
    subscribeAnimationEvents(roundId, handlers) {
      const entry = { roundId, handlers };
      animationSubscribers.add(entry);
      return () => {
        animationSubscribers.delete(entry);
      };
    },
  };
}
