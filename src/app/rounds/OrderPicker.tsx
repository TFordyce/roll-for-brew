"use client";

import { useState } from "react";
import { browserApi } from "@/lib/api/browser";
import { isOrderWindowClosedError } from "@/lib/api/refusals";
import type { DrinkType } from "@/lib/api/types";
import { CardFrame } from "@/app/_components/CardFrame";

export function OrderPicker({
  roundId,
  initialDrinkType,
  orderPlaced,
}: {
  roundId: string;
  initialDrinkType: DrinkType | null;
  orderPlaced: boolean;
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
      await browserApi().submitOrder(roundId, drinkType);
    } catch (err) {
      setSelected(previous);
      setPlaced(wasPlaced);
      if (isOrderWindowClosedError(err)) {
        setWindowClosed(true);
        setError("The Order window for this round has closed.");
      } else {
        setError("Couldn't save your Order — try again.");
      }
    } finally {
      setPending(false);
    }
  }

  // A highlight without a placed Order is only a suggestion (the sticky
  // default): dashed and unfilled, so it never reads as an Order (#660).
  const buttonClass = (drinkType: DrinkType) =>
    `rounded-md border-2 px-4 py-2 font-display text-sm uppercase tracking-widest disabled:cursor-not-allowed disabled:opacity-60 ${
      selected !== drinkType
        ? "border-gilt-dark bg-transparent text-parchment-dim hover:border-gilt hover:text-parchment"
        : placed
          ? "border-gilt-bright bg-ember text-parchment"
          : "border-dashed border-gilt-bright bg-transparent text-parchment hover:bg-ember/40"
    }`;

  return (
    <CardFrame title="Your Order" className="mt-4">
      <div className="grid grid-cols-2 gap-3">
        <button
          type="button"
          onClick={() => pick("tea")}
          disabled={pending || windowClosed}
          aria-pressed={placed && selected === "tea"}
          className={buttonClass("tea")}
        >
          Tea
        </button>
        <button
          type="button"
          onClick={() => pick("coffee")}
          disabled={pending || windowClosed}
          aria-pressed={placed && selected === "coffee"}
          className={buttonClass("coffee")}
        >
          Coffee
        </button>
      </div>

      {error ? <p className="mt-2 text-[11px] text-ember-bright">{error}</p> : null}
    </CardFrame>
  );
}
