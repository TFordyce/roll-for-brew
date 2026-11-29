"use client";

import { useActionState } from "react";
import { useRoomRefresh } from "@/lib/room/roomViewContext";
import { useRoomChannel } from "@/lib/supabase/useRoomChannel";
import { castReactionSpellCardAction, passReactionWindowAction, spendCourageTokenAction } from "@/app/rounds/actions";
import type { SpellCastActionState } from "@/app/rounds/roundActionHelpers";
import type { HeldSpellCard } from "@/lib/supabase/spellCards";
import type { CourageToken, ReactionStackEntry, ReactionWindowPendingPlayer } from "@/lib/supabase/reactionWindow";
import type { RoundParticipant } from "@/lib/supabase/rounds";
import { joinNames } from "@/lib/game/displayName";
import { SubmitButton } from "@/app/_components/SubmitButton";
import { SkipVote } from "@/app/rounds/SkipVote";
import type { SkipVoteState } from "@/lib/game/skipVote";

const initialCastState: SpellCastActionState = { status: "idle" };

const dieLabel = (dice: string) => dice.replace(/^1d/, "d");

// Tea-tally Spent spends an amount of the caster's own modifier (#342), so its
// cast form carries a spend amount the other Reaction cards don't.
export const TEA_TALLY_SPENT = "Tea-tally Spent";

export function ReactionBanner({
  roomId,
  roundId,
  selfPlayerId,
  eligible,
  alreadyPassed,
  heldReactionCard,
  stack,
  participants,
  pendingPlayers,
  skipVote,
  compelled = false,
  courageTokens = [],
  selfModifier = 0,
}: {
  roomId: string;
  roundId: string;
  selfPlayerId: string;
  eligible: boolean;
  alreadyPassed: boolean;
  heldReactionCard: HeldSpellCard | null;
  stack: ReactionStackEntry[];
  participants: RoundParticipant[];
  pendingPlayers: ReactionWindowPendingPlayer[];
  skipVote: SkipVoteState | null;
  compelled?: boolean;
  courageTokens?: CourageToken[];
  /** The viewer's room modifier — the most Tea-tally Spent can spend. */
  selfModifier?: number;
}) {
  const refresh = useRoomRefresh();
  const [castState, castFormAction] = useActionState(castReactionSpellCardAction, initialCastState);
  const [spendState, spendFormAction] = useActionState(spendCourageTokenAction, initialCastState);

  useRoomChannel(roomId, roundId, {
    "room-changed": () => refresh(),
    "round-revealed": () => refresh(),
    "layer-tied": () => refresh(),
  });

  const otherParticipants = participants.filter((p) => p.playerId !== selfPlayerId);
  const pendingNames = joinNames(pendingPlayers.map((p) => p.displayName), "");
  // The wire delivers the stack in resolution order (newest cast first).
  const negatableStack = stack.filter((entry) => !entry.negated);
  // A CARD reaction needs something on the stack to negate; an OPPONENT
  // reaction needs another participant. Without one there is nothing to cast
  // at, so the prompt would only offer a dead button (#591).
  const noLegalTarget =
    heldReactionCard != null &&
    ((heldReactionCard.target === "CARD" && negatableStack.length === 0) ||
      (heldReactionCard.target === "OPPONENT" && otherParticipants.length === 0));
  const isTeaTallySpent = heldReactionCard?.cardName === TEA_TALLY_SPENT;
  const nothingToSpend = isTeaTallySpent && selfModifier <= 0;

  return (
    <div className="fixed inset-x-0 bottom-0 z-20 border-t-4 border-gilt bg-tavern-panel p-3 shadow-[0_-8px_24px_rgb(0_0_0_/_0.5)]">
      <p className="mb-2 font-display text-sm uppercase tracking-widest text-gilt-bright">
        Reaction window open
      </p>

      {eligible && heldReactionCard && !alreadyPassed && noLegalTarget ? (
        <p className="mb-2 font-body text-sm text-parchment-dim">
          No legal target for {heldReactionCard.cardName} — pass instead.
        </p>
      ) : eligible && heldReactionCard && !alreadyPassed && nothingToSpend ? (
        <p className="mb-2 font-body text-sm text-parchment-dim">
          You have no modifier to spend on {heldReactionCard.cardName} — pass instead.
        </p>
      ) : eligible && heldReactionCard && !alreadyPassed ? (
        <form action={castFormAction} className="mb-2 flex flex-wrap items-center gap-2">
          <input type="hidden" name="roundId" value={roundId} />
          <span className="font-body text-sm text-parchment">
            React with <strong className="text-gilt-bright">{heldReactionCard.cardName}</strong>?
          </span>

          {heldReactionCard.target === "OPPONENT" || heldReactionCard.target === "PLAYER" ? (
            <select
              name="targetPlayerId"
              required
              className="rounded-md border-2 border-gilt-dark bg-tavern-panel-dark px-2 py-1 text-sm text-parchment focus:border-gilt focus:outline-none"
            >
              {(heldReactionCard.target === "PLAYER" ? participants : otherParticipants).map((p) => (
                <option key={p.playerId} value={p.playerId}>
                  {p.displayName ?? p.email}
                </option>
              ))}
            </select>
          ) : null}

          {heldReactionCard.target === "CARD" && negatableStack.length > 0 ? (
            <select
              name="targetCastId"
              required
              className="rounded-md border-2 border-gilt-dark bg-tavern-panel-dark px-2 py-1 text-sm text-parchment focus:border-gilt focus:outline-none"
            >
              {negatableStack.map((entry) => (
                <option key={entry.castId} value={entry.castId}>
                  {entry.cardName} ({entry.casterName})
                </option>
              ))}
            </select>
          ) : null}

          {isTeaTallySpent ? (
            <label className="flex items-center gap-1 font-body text-sm text-parchment">
              Spend
              <input
                type="number"
                name="spendAmount"
                required
                min={1}
                max={selfModifier}
                step={1}
                defaultValue={selfModifier}
                className="w-16 rounded-md border-2 border-gilt-dark bg-tavern-panel-dark px-2 py-1 text-sm text-parchment focus:border-gilt focus:outline-none"
              />
              <span className="text-parchment-dim">of +{selfModifier}</span>
            </label>
          ) : null}

          <SubmitButton className="rounded-md border-2 border-gilt bg-ember px-3 py-1.5 font-display text-xs uppercase tracking-widest text-parchment hover:bg-ember-bright">
            Cast
          </SubmitButton>

          {castState.status === "error" ? (
            <p role="alert" className="w-full font-body text-xs text-red-500">
              {castState.message}
            </p>
          ) : null}
        </form>
      ) : null}

      {eligible && courageTokens.length > 0 && !alreadyPassed ? (
        <form action={spendFormAction} className="mb-2 flex flex-wrap items-center gap-2">
          <input type="hidden" name="roundId" value={roundId} />
          <span className="font-body text-sm text-parchment">
            Spend a <strong className="text-gilt-bright">Courage Token</strong> from{" "}
            {courageTokens[0]!.giverDisplayName}
            {courageTokens.length > 1 ? ` (${courageTokens.length} held)` : ""}?
          </span>
          <SubmitButton className="rounded-md border-2 border-gilt bg-ember px-3 py-1.5 font-display text-xs uppercase tracking-widest text-parchment hover:bg-ember-bright disabled:cursor-not-allowed disabled:border-gilt-dark disabled:bg-tavern-panel-dark disabled:text-parchment-dim disabled:hover:bg-tavern-panel-dark">
            Add {dieLabel(courageTokens[0]!.dice)}
          </SubmitButton>
          {spendState.status === "error" ? (
            <p role="alert" className="w-full font-body text-xs text-red-500">
              {spendState.message}
            </p>
          ) : null}
        </form>
      ) : null}

      {eligible && !alreadyPassed && compelled ? (
        <p className="font-body text-sm text-parchment">
          Brewmageddon: you must play your card — you can&apos;t pass.
        </p>
      ) : eligible && !alreadyPassed ? (
        <form action={passReactionWindowAction}>
          <input type="hidden" name="roundId" value={roundId} />
          <SubmitButton className="rounded-md border-2 border-gilt px-3 py-1.5 font-display text-xs uppercase tracking-widest text-parchment hover:bg-tavern-panel-dark disabled:cursor-not-allowed disabled:border-gilt-dark disabled:text-parchment-dim disabled:hover:bg-tavern-panel-dark">
            Pass
          </SubmitButton>
        </form>
      ) : (
        <p className="font-body text-sm text-parchment-dim">
          {pendingNames
            ? `Waiting on ${pendingNames}…`
            : eligible
              ? "Waiting on other players…"
              : "Waiting for reactions…"}
        </p>
      )}

      {skipVote ? <SkipVote roundId={roundId} state={skipVote} /> : null}
    </div>
  );
}
