"use client";

import { useActionState } from "react";
import { MarkWarning } from "./MarkWarning";
import { allocateSpellCardAction, unassignSpellCardAction, type AllocateSpellCardState } from "./actions";
import type { CardAssignment } from "@/lib/supabase/adminCards";
import type { RealPlayer } from "@/lib/supabase/players";

const initialState: AllocateSpellCardState = { status: "idle" };

const TIER_LABEL: Record<CardAssignment["tier"], string> = {
  common: "Common",
  rare: "Rare",
  epic: "Epic",
};

export function CardAssignmentRow({
  card,
  players,
  testPlayers,
}: {
  card: CardAssignment;
  players: RealPlayer[];
  testPlayers: RealPlayer[];
}) {
  const [state, formAction, isPending] = useActionState(allocateSpellCardAction, initialState);
  const isAssigned = card.location !== "in_deck";
  // #644: a Test Player always gets a test copy, so a card a real player holds can still go to one.
  // A copy's own row offers only Unassign, which deletes it.
  const canAllocate = !card.isTestCopy && (!isAssigned || testPlayers.length > 0);
  const choosable = isAssigned ? [] : players;

  return (
    <tr className="border-b border-gilt-dark/50 align-top">
      <td className="py-2 pr-3 font-body text-sm text-parchment">
        {card.name}
        <span className="ml-2 font-display text-[10px] uppercase tracking-widest text-parchment-dim">
          {TIER_LABEL[card.tier]}
        </span>
        {card.isTestCopy ? (
          <span className="ml-2 rounded border border-amber-400/60 px-1 font-display text-[10px] uppercase tracking-widest text-amber-400">
            Test copy
          </span>
        ) : null}
      </td>

      <td className="py-2 pr-3 font-body text-sm">
        {isAssigned ? (
          <div className="flex flex-col">
            <span className="text-parchment">{card.heldByDisplayName ?? card.heldByEmail ?? card.heldByPlayerId}</span>
            {card.location === "pending_swap" ? (
              <span className="font-display text-[10px] uppercase tracking-widest text-parchment-dim">
                Pending swap decision
              </span>
            ) : null}
          </div>
        ) : (
          <span className="text-parchment-dim">Unassigned</span>
        )}
      </td>

      <td className="py-2">
        <div className="flex flex-col gap-1">
        {isAssigned ? (
          <form action={unassignSpellCardAction}>
            <input type="hidden" name="cardId" value={card.cardId} />
            {card.isTestCopy ? <input type="hidden" name="instanceId" value={card.instanceId} /> : null}
            <button
              type="submit"
              className="rounded-md border-2 border-gilt-dark bg-transparent px-3 py-1 font-display text-xs uppercase tracking-widest text-parchment-dim hover:border-gilt hover:text-parchment"
            >
              Unassign
            </button>
          </form>
        ) : null}
        {!canAllocate ? null : state.status === "mark_warning" ? (
          <MarkWarning cardId={card.cardId} warning={state} players={players} formAction={formAction} isPending={isPending} />
        ) : (
          <form action={formAction} className="flex flex-col gap-1 sm:flex-row sm:items-center">
            <input type="hidden" name="cardId" value={card.cardId} />
            <select
              name="playerId"
              required
              defaultValue=""
              className="rounded-md border-2 border-gilt-dark bg-tavern-panel-dark px-2 py-1 text-xs text-parchment focus:border-gilt focus:outline-none"
            >
              <option value="" disabled>
                Choose a player…
              </option>
              {choosable.map((player) => (
                <option key={player.id} value={player.id}>
                  {player.displayName ?? player.email}
                </option>
              ))}
              {testPlayers.length > 0 ? (
                <optgroup label="Test Players (gets a test copy)">
                  {testPlayers.map((player) => (
                    <option key={player.id} value={player.id}>
                      {player.displayName ?? player.email}
                    </option>
                  ))}
                </optgroup>
              ) : null}
            </select>
            <button
              type="submit"
              disabled={isPending}
              className="rounded-md border-2 border-gilt bg-ember px-3 py-1 font-display text-xs uppercase tracking-widest text-parchment hover:bg-ember-bright disabled:cursor-not-allowed disabled:border-gilt-dark disabled:bg-tavern-panel-dark disabled:text-parchment-dim"
            >
              {isPending ? "Assigning…" : "Assign"}
            </button>
          </form>
        )}
        {state.status === "error" ? (
          <p role="alert" className="mt-1 font-body text-xs text-red-500">
            {state.message}
          </p>
        ) : state.status === "notice" ? (
          <p role="status" className="mt-1 font-body text-xs text-amber-400">
            {state.message}
          </p>
        ) : null}
        </div>
      </td>
    </tr>
  );
}
