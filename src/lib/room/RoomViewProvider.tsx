"use client";

import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from "react";
import { apiClientFor } from "@/lib/api/client";
import { createClient } from "@/lib/supabase/client";
import {
  createRoomViewStore,
  type ChannelClient,
  type RoomAnimationEventHandlers,
  type RoomAnimationEventMap,
  type RoomView,
  type RoomViewStore,
} from "./roomViewStore";

const MAX_TIMER_MS = 24 * 60 * 60 * 1000;
const DEADLINE_SLACK_MS = 1_000;

export const RoomViewContext = createContext<RoomViewStore | null>(null);

export function useRoomViewStore(): RoomViewStore | null {
  return useContext(RoomViewContext);
}

export function useRoomView(): RoomView {
  const store = useRoomViewStore();
  if (!store) throw new Error("useRoomView needs a RoomViewProvider");
  return useSyncExternalStore(store.subscribe, store.getSnapshot, store.getSnapshot);
}

export function useRoomRefresh(): () => void {
  const store = useRoomViewStore();
  if (!store) throw new Error("useRoomRefresh needs a RoomViewProvider");
  return useCallback(() => store.refetch(), [store]);
}

export function useRoomAnimationEvents(
  roundId: string | null,
  handlers: RoomAnimationEventHandlers,
): void {
  const store = useRoomViewStore();
  if (!store) throw new Error("useRoomAnimationEvents needs a RoomViewProvider");

  const handlersRef = useRef(handlers);
  handlersRef.current = handlers;

  useEffect(() => {
    const wrapped: RoomAnimationEventHandlers = {
      "round-revealed": (payload: RoomAnimationEventMap["round-revealed"]) =>
        handlersRef.current["round-revealed"]?.(payload),
      "layer-tied": (payload: RoomAnimationEventMap["layer-tied"]) =>
        handlersRef.current["layer-tied"]?.(payload),
      "layer-rolls-revealed": (payload: RoomAnimationEventMap["layer-rolls-revealed"]) =>
        handlersRef.current["layer-rolls-revealed"]?.(payload),
    };
    return store.subscribeAnimationEvents(roundId, wrapped);
  }, [store, roundId]);
}

export function RoomViewProvider({
  roomId,
  initialView,
  children,
  fetchView,
  channelClient,
}: {
  roomId: string;
  initialView: RoomView;
  children: ReactNode;
  fetchView?: () => Promise<RoomView>;
  channelClient?: ChannelClient;
}) {
  const roomIdRef = useRef(roomId);
  roomIdRef.current = roomId;
  const fetchViewRef = useRef(fetchView);
  fetchViewRef.current = fetchView;

  const [store] = useState(() =>
    createRoomViewStore({
      initialView,
      fetchView: () =>
        fetchViewRef.current
          ? fetchViewRef.current()
          : apiClientFor(createClient()).getRoomView(roomIdRef.current),
      onError: (error) => console.error("room view refetch failed", error),
    }),
  );

  const seeded = useRef(initialView);
  useEffect(() => {
    if (seeded.current === initialView) return;
    seeded.current = initialView;
    store.applyServerView(initialView);
  }, [initialView, store]);

  // Loading the view enforces stalls (C# StallCheck, slice 7), so a resync is just a refetch.
  useEffect(() => {
    const unsubscribe = channelClient
      ? store.connectChannel(channelClient, roomId)
      : store.connectChannel(createClient(), roomId);
    const onVisible = () => {
      if (document.visibilityState === "visible") store.refetch();
    };
    if (typeof document !== "undefined") {
      document.addEventListener("visibilitychange", onVisible);
    }

    return () => {
      if (typeof document !== "undefined") {
        document.removeEventListener("visibilitychange", onVisible);
      }
      unsubscribe();
    };
  }, [roomId, store, channelClient]);

  return (
    <RoomViewContext.Provider value={store}>
      <StallDeadlineTimer store={store} />
      {children}
    </RoomViewContext.Provider>
  );
}

function StallDeadlineTimer({ store }: { store: RoomViewStore }) {
  const { nextStallDeadline, dbNow } = useRoomView().room;

  useEffect(() => {
    if (!nextStallDeadline) return;
    const untilDeadline = Date.parse(nextStallDeadline) - Date.parse(dbNow);
    const delay = Math.min(Math.max(untilDeadline, 0) + DEADLINE_SLACK_MS, MAX_TIMER_MS);
    const timer = setTimeout(() => store.refetch(), delay);
    return () => clearTimeout(timer);
  }, [nextStallDeadline, dbNow, store]);

  return null;
}
