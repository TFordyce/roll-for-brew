"use client";

import { useEffect, useRef, useState, type ReactNode } from "react";
import { apiClientFor } from "@/lib/api/client";
import { createClient } from "@/lib/supabase/client";
import { subscribeRoomViewStore } from "./roomViewChannel";
import { RoomViewContext, useRoomView } from "./roomViewContext";
import { createRoomViewStore, type RoomView, type RoomViewStore } from "./roomViewStore";

const MAX_TIMER_MS = 24 * 60 * 60 * 1000;
const DEADLINE_SLACK_MS = 1_000;

export function RoomViewProvider({
  roomId,
  initialView,
  children,
}: {
  roomId: string;
  initialView: RoomView;
  children: ReactNode;
}) {
  const [store] = useState(() =>
    createRoomViewStore({
      initialView,
      fetchView: () => apiClientFor(createClient()).getRoomView(roomId),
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
    const unsubscribe = subscribeRoomViewStore(createClient(), roomId, store, {
      onResubscribe: () => store.refetch(),
    });
    const onVisible = () => {
      if (document.visibilityState === "visible") store.refetch();
    };
    document.addEventListener("visibilitychange", onVisible);

    return () => {
      document.removeEventListener("visibilitychange", onVisible);
      unsubscribe();
    };
  }, [roomId, store]);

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
