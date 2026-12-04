"use client";

import { useState, type ReactNode } from "react";
import { createClient } from "@/lib/supabase/client";
import { submitOrder, type DrinkType } from "@/lib/supabase/orders";
import { notifyOrderChangedAction } from "@/app/rounds/actions";

export function AvatarOrderPicker({
  roundId,
  initialDrinkType,
  orderPlaced,
  children,
}: {
  roundId: string;
  initialDrinkType: DrinkType | null;
  orderPlaced: boolean;
  children: ReactNode;
}) {
  const [selected, setSelected] = useState<DrinkType | null>(initialDrinkType);
  const [placed, setPlaced] = useState(orderPlaced);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [windowClosed, setWindowClosed] = useState(false);

  async function pick(drinkType: DrinkType) {
    if (pending || windowClosed || (placed && drinkType === selected)) return;
    setPending(true);
    setError(null);
    const previous = selected;
    const wasPlaced = placed;
    setSelected(drinkType);
    setPlaced(true);
    try {
      const supabase = createClient();
      await submitOrder(supabase, roundId, drinkType);
      try {
        const fd = new FormData();
        fd.set("roundId", roundId);
        await notifyOrderChangedAction(fd);
      } catch {
      }
    } catch (err) {
      setSelected(previous);
      setPlaced(wasPlaced);
      const code = (err as { code?: string } | null)?.code;
      if (code === "RFB29" || code === "RFB30") {
        setWindowClosed(true);
        setError("Order window closed");
      } else {
        setError("Couldn't save order");
      }
    } finally {
      setPending(false);
    }
  }

  // A highlight without a placed Order is only a suggestion (the sticky
  // default): dashed and unfilled, so it never reads as an Order (#660).
  const pillClass = (drinkType: DrinkType) =>
    `flex h-6 w-6 shrink-0 items-center justify-center rounded-full border-2 font-display text-[11px] font-semibold uppercase tracking-widest transition-colors disabled:cursor-not-allowed disabled:opacity-60 ${
      selected !== drinkType
        ? "border-gilt-dark bg-transparent text-parchment-dim hover:border-gilt hover:text-parchment"
        : placed
          ? "border-gilt-bright bg-ember text-parchment"
          : "border-dashed border-gilt-bright bg-transparent text-parchment hover:bg-ember/40"
    }`;

  return (
    <div className="flex flex-col items-center gap-1">
      <div className="flex items-center gap-1.5">
        <button
          type="button"
          onClick={() => pick("tea")}
          disabled={pending || windowClosed}
          aria-pressed={placed && selected === "tea"}
          aria-label="Order tea"
          title={!placed && selected === "tea" ? "Tea: tap to order" : "Tea"}
          className={pillClass("tea")}
        >
          T
        </button>
        {children}
        <button
          type="button"
          onClick={() => pick("coffee")}
          disabled={pending || windowClosed}
          aria-pressed={placed && selected === "coffee"}
          aria-label="Order coffee"
          title={!placed && selected === "coffee" ? "Coffee: tap to order" : "Coffee"}
          className={pillClass("coffee")}
        >
          C
        </button>
      </div>
      {error ? <p className="text-[10px] text-ember-bright">{error}</p> : null}
    </div>
  );
}
