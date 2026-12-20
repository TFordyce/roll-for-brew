"use client";

import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { useRoomRefresh, useRoomView } from "@/lib/room/RoomViewProvider";
import { lastDripNotice } from "@/lib/game/lastDrip";
import { SKIP_VOTE_GRACE_MS } from "@/lib/game/skipVote";
import type {
  CompelledCast,
  DispellableEffect,
  DrinkType,
  HeldSpellCard,
  MenuEntry,
  PendingCast,
  RollInputMode,
} from "@/lib/api/types";
import type { LastDripPreview } from "@/lib/game/lastDrip";
import {
  closeRoundAction,
  declareInAction,
  declareInLateAction,
  startRoundAction,
  withdrawDeclarationAction,
} from "@/app/rounds/actions";
import { DeclarationForm } from "@/app/rounds/DeclarationForm";
import { RoundReplayPrompt } from "@/app/rounds/RoundReplayPrompt";
import { RoundReveal, type RoundRevealParticipant } from "@/app/rounds/RoundReveal";
import { useRoundRevealTable } from "@/app/rounds/useRoundRevealTable";
import { DiceTable } from "@/app/rounds/DiceTable";
import { RollInputPicker } from "@/app/rounds/RollInputPicker";
import { OrderPicker } from "@/app/rounds/OrderPicker";
import { RoundMenu } from "@/app/rounds/RoundMenu";
import { TieBanner } from "@/app/rounds/TieBanner";
import { SpellCardPanel } from "@/app/rounds/SpellCardPanel";
import { HeldCardThumbnail } from "@/app/rounds/HeldCardThumbnail";
import { SpellDrawChoicePanel } from "@/app/rounds/SpellDrawChoicePanel";
import { PendingSpellDiePanel } from "@/app/rounds/PendingSpellDiePanel";
import { ReactionBanner } from "@/app/rounds/ReactionBanner";
import { CompelledCastPanel } from "@/app/rounds/CompelledCastPanel";
import { TeaPartyRevoltPanel } from "@/app/rounds/TeaPartyRevoltPanel";
import { RoundRecapHistory } from "@/app/_components/RoundRecapHistory";
import { CardFrame } from "@/app/_components/CardFrame";
import { PlayerTile } from "@/app/_components/PlayerTile";
import { SubmitButton } from "@/app/_components/SubmitButton";
import { BrewRatingPanel } from "@/app/_components/BrewRatingPanel";
import { LiveRollForOthers } from "@/app/admin/test-room/LiveRollForOthers";

// The main element's `p-8`. Kept as a number because the inline bottom padding
// below replaces that edge to make room for the dice table.
const MAIN_PADDING_PX = 32;

const PRIMARY_BUTTON =
  "w-full rounded-md border-2 border-gilt bg-ember px-4 py-2 font-display text-sm uppercase tracking-widest text-parchment hover:bg-ember-bright disabled:cursor-not-allowed disabled:border-gilt-dark disabled:bg-tavern-panel-dark disabled:text-parchment-dim disabled:hover:bg-tavern-panel-dark";
const SECONDARY_BUTTON =
  "w-full rounded-md border-2 border-gilt-dark bg-transparent px-4 py-2 font-display text-sm uppercase tracking-widest text-parchment-dim hover:border-gilt hover:text-parchment disabled:cursor-not-allowed disabled:hover:border-gilt-dark disabled:hover:text-parchment-dim";

export function RoomScreen({
  variant,
  top,
  afterTopPanels,
  bottom,
  raterInitials = "",
  holdOwnDieUntilReveal = false,
}: {
  variant: "home" | "testRoom";
  top: ReactNode;
  afterTopPanels: ReactNode;
  bottom: ReactNode;
  raterInitials?: string;
  holdOwnDieUntilReveal?: boolean;
}) {
  const view = useRoomView();
  const refresh = useRoomRefresh();
  const { room, viewer } = view;
  const roomId = room.roomId;
  const selfPlayerId = viewer.playerId;
  const active = room.activeRound;
  const isTestRoom = variant === "testRoom";

  const roster = room.roster;
  const namesByPlayerId = room.namesByPlayerId;
  const nameOf = (id: string, fallback = "Someone") => namesByPlayerId[id] ?? fallback;

  const participants = active?.participants ?? [];
  const heldCards = viewer.heldCards as HeldSpellCard[];
  const heldCard = viewer.heldCard as HeldSpellCard | null;
  const dispellableEffects = viewer.dispellableEffects as DispellableEffect[];
  const currentLayer = active?.currentLayer ?? 0;
  const rollInputMode = viewer.rollInputMode as RollInputMode | null;
  const drinkDefault = viewer.defaultDrinkType as DrinkType | null;
  const lastDrip = viewer.lastDripPreview as LastDripPreview | null;
  const castNotice = lastDripNotice(lastDrip, (id) => nameOf(id, "A player"));

  const showClosed = active?.status === "closed";
  const tiedParticipants = active?.tiedParticipants ?? [];
  const compelled = viewer.compelledCast;
  const reaction = viewer.reaction;
  const {
    heldReveal,
    holdReveal,
    releaseReveal,
    revealRoundId,
    die,
    tableVisible,
    tableLayout,
    selfDie,
    sharedDice,
    recordLayerZeroRolls,
    dismissSelfDie,
  } = useRoundRevealTable({
    activeRoundId: active?.roundId,
    activeStatus: active?.status,
    participants,
    selfPlayerId,
    holdOwnDieUntilReveal,
    onRefresh: refresh,
  });

  return (
    <main
      className="relative isolate flex min-h-screen flex-col items-center gap-6 bg-tavern-plank p-8"
      style={
        tableVisible && tableLayout.tableHeightPx > 0
          ? { paddingBottom: MAIN_PADDING_PX + tableLayout.tableHeightPx }
          : undefined
      }
    >
      {top}

      {tableVisible && revealRoundId ? (
        <DiceTable
          layout={tableLayout}
          roundId={revealRoundId}
          selfPlayerId={selfPlayerId}
          selfDie={selfDie}
          sharedDice={sharedDice}
          onDismiss={dismissSelfDie}
        />
      ) : null}

      {!isTestRoom ? (
        <BrewRatingPanel round={viewer.rateableRound} raterInitials={raterInitials} />
      ) : null}

      {viewer.panels.menu ? (
        <RoundMenu
          entries={viewer.menu as MenuEntry[]}
          participants={viewer.menuParticipants}
        />
      ) : null}

      {viewer.pendingSpellDraw ? (
        <SpellDrawChoicePanel
          roundId={viewer.pendingSpellDraw.roundId}
          trigger={viewer.pendingSpellDraw.trigger as "nat1" | "nat20"}
          catalogNames={viewer.pendingSpellDraw.catalogNames}
          otherCount={viewer.pendingSpellDraw.otherCount}
        />
      ) : null}

      {viewer.pendingRoundReplay ? (
        <RoundReplayPrompt
          roundId={viewer.pendingRoundReplay.roundId}
          isCaster={viewer.pendingRoundReplay.isCaster}
          casterDisplayName={viewer.pendingRoundReplay.casterDisplayName}
        />
      ) : null}

      {active && viewer.panels.pendingSpellDie && viewer.spellDieRollInputMode ? (
        <PendingSpellDiePanel
          roundId={active.roundId}
          pendingDice={viewer.pendingSpellDice}
          rollInputMode={viewer.spellDieRollInputMode as RollInputMode}
        />
      ) : null}

      {afterTopPanels}

      {active && viewer.panels.compelledCast ? (
        <CompelledCastPanel
          roundId={active.roundId}
          compelled={(compelled?.mine ?? null) as CompelledCast | null}
          held={heldCard}
          brewmageddonCasterName={compelled?.mine ? nameOf(compelled.mine.brewmageddonCasterId) : ""}
          waitingOnNames={(compelled?.waitingOnOthers ?? [])
            .filter((id) => id !== selfPlayerId)
            .map((id) => namesByPlayerId[id] ?? id)}
          participants={participants}
          selfPlayerId={selfPlayerId}
          dispellableEffects={dispellableEffects}
          heistTargetIds={viewer.heistTargetIds}
          castNotice={castNotice}
        />
      ) : null}

      {active && viewer.teaPartyRevoltPickerId ? (
        <TeaPartyRevoltPanel
          roundId={active.roundId}
          pickerId={viewer.teaPartyRevoltPickerId}
          pickerName={nameOf(viewer.teaPartyRevoltPickerId, "The lowest roller")}
          selfPlayerId={selfPlayerId}
          participants={participants}
        />
      ) : null}

      <SpellCardPanel
        heldCards={heldCards}
        held={heldCard}
        pendingCasts={viewer.pendingCasts as PendingCast[]}
        roundId={active?.roundId ?? null}
        roundIsClosed={showClosed}
        participants={participants}
        selfPlayerId={selfPlayerId}
        roomId={roomId}
      />
      <HeldCardThumbnail
        held={heldCard}
        dispellableEffects={dispellableEffects}
        roundId={active?.roundId ?? null}
        roundIsOpen={active?.status === "open"}
        participants={participants}
        heistTargetIds={viewer.heistTargetIds}
        castNotice={castNotice}
        selfPlayerId={selfPlayerId}
      />

      {active || heldReveal ? (
        <section className="w-full max-w-md">
          {showClosed || heldReveal ? (
            <div>
              {active && viewer.panels.tieBanner ? (
                <TieBanner
                  key={currentLayer}
                  roundId={active.roundId}
                  selfPlayerId={selfPlayerId}
                  ownRoll={viewer.ownRoll}
                  tiedParticipants={tiedParticipants}
                  rollInputMode={rollInputMode}
                />
              ) : null}

              {revealRoundId ? (
                <RoundReveal
                  roomId={roomId}
                  roundId={revealRoundId}
                  selfPlayerId={selfPlayerId}
                  ownRoll={viewer.layerZeroOwnRoll}
                  ownDiscardedRoll={viewer.layerZeroOwnDiscardedRoll}
                  participants={active ? participants : (heldReveal?.participants ?? [])}
                  die={die}
                  onLayerZeroRolls={recordLayerZeroRolls}
                  onRevealed={holdReveal}
                  onResultsDone={releaseReveal}
                />
              ) : null}

              {heldReveal ? (
                <button type="button" onClick={releaseReveal} className={`${PRIMARY_BUTTON} mt-4`}>
                  Back to the room
                </button>
              ) : null}

              {viewer.panels.lateDeclare && active ? (
                <DeclarationForm
                  action={declareInLateAction}
                  roundId={active.roundId}
                  className="mt-4"
                  buttonClassName={PRIMARY_BUTTON}
                >
                  Add me in!
                </DeclarationForm>
              ) : null}
            </div>
          ) : active ? (
            <div>
              <CardFrame title="Who's In?">
                <div className="grid grid-cols-[repeat(auto-fit,minmax(96px,1fr))] gap-3">
                  {roster.map((entry) => (
                    <PlayerTile
                      key={entry.playerId}
                      displayName={entry.displayName}
                      email={entry.email}
                      avatarUrl={entry.avatarUrl}
                      modifier={entry.modifier}
                      joined={entry.joined}
                      isStarter={entry.playerId === active.startedBy}
                      effectBadges={entry.effectBadges}
                      {...(isTestRoom
                        ? {}
                        : {
                            playerId: entry.playerId,
                            roomId,
                            selfPlayerId,
                            orderRoundId: viewer.orderRoundId ?? undefined,
                            orderInitialDrinkType: drinkDefault,
                            orderPlaced: Boolean(viewer.myOrderForRound),
                          })}
                    />
                  ))}
                </div>

                {viewer.orderCue ? (
                  <p className="mt-4 text-xs text-gilt-bright">
                    🫖 Don&rsquo;t forget to set your Order {isTestRoom ? "below" : "above"}.
                  </p>
                ) : null}

                {viewer.canDeclare ? (
                  <DeclarationForm
                    action={declareInAction}
                    roundId={active.roundId}
                    className="mt-4"
                    buttonClassName={PRIMARY_BUTTON}
                  >
                    I&rsquo;m in
                  </DeclarationForm>
                ) : null}

                {viewer.canWithdraw ? (
                  <DeclarationForm
                    action={withdrawDeclarationAction}
                    roundId={active.roundId}
                    className="mt-4"
                    buttonClassName={SECONDARY_BUTTON}
                  >
                    Not in after all
                  </DeclarationForm>
                ) : null}

                {viewer.isStarter ? (
                  <form action={closeRoundAction} className="mt-3">
                    <input type="hidden" name="roundId" value={active.roundId} />
                    <SubmitButton disabled={!viewer.canClose} className={PRIMARY_BUTTON}>
                      {viewer.canClose ? "Let's roll" : `Need ${viewer.needMoreToClose} more to roll`}
                    </SubmitButton>
                  </form>
                ) : null}
              </CardFrame>
            </div>
          ) : null}

          {active && viewer.panels.rollInput && rollInputMode ? (
            <RollInputPicker
              mode={rollInputMode}
              roundId={active.roundId}
              onRollSubmitted={die.rollSubmitted}
            />
          ) : null}

          {isTestRoom && active ? <LiveRollForOthers view={view} /> : null}
        </section>
      ) : null}

      {isTestRoom && viewer.orderRoundId ? (
        <section className="w-full max-w-md">
          <OrderPicker
            key={viewer.orderRoundId}
            roundId={viewer.orderRoundId}
            initialDrinkType={drinkDefault}
            orderPlaced={Boolean(viewer.myOrderForRound)}
          />
        </section>
      ) : null}

      <RoundRecapHistory entries={room.history} namesByPlayerId={namesByPlayerId} />

      {active && reaction ? (
        <ReactionBanner
          roundId={active.roundId}
          selfPlayerId={selfPlayerId}
          eligible={reaction.eligible}
          alreadyPassed={reaction.alreadyPassed}
          heldReactionCard={viewer.heldReactionCard as HeldSpellCard | null}
          stack={reaction.stackInResolutionOrder}
          participants={participants}
          pendingPlayers={reaction.pendingPlayers}
          skipVote={
            reaction.skipVote
              ? {
                  votes: reaction.skipVote.votes,
                  threshold: reaction.skipVote.threshold,
                  hasVoted: reaction.skipVote.hasVoted,
                  canVote: reaction.skipVote.canVote,
                  waitedOn: reaction.skipVote.waitedOn,
                  graceEndsAt: new Date(Date.parse(reaction.skipVote.pollRoundStartedAt) + SKIP_VOTE_GRACE_MS),
                }
              : null
          }
          compelled={reaction.compelled}
          courageTokens={reaction.courageTokens}
          selfModifier={roster.find((r) => r.playerId === selfPlayerId)?.modifier ?? 0}
        />
      ) : null}

      {!active && !heldReveal ? (
        <section className="w-full max-w-md">
          <div>
            <CardFrame title={isTestRoom ? "Test Roster" : "The Room"}>
              <div className="grid grid-cols-[repeat(auto-fit,minmax(96px,1fr))] gap-3">
                {roster.map((entry) => (
                  <PlayerTile
                    key={entry.playerId}
                    displayName={entry.displayName}
                    email={entry.email}
                    avatarUrl={entry.avatarUrl}
                    modifier={entry.modifier}
                    effectBadges={entry.effectBadges}
                    {...(isTestRoom
                      ? { isTest: entry.isTest }
                      : {
                          playerId: entry.playerId,
                          roomId,
                          selfPlayerId,
                          orderRoundId: viewer.orderRoundId ?? undefined,
                          orderInitialDrinkType: drinkDefault,
                        })}
                  />
                ))}
              </div>

              {viewer.canStartRound ? (
                <form action={startRoundAction} className="mt-4">
                  {isTestRoom ? <input type="hidden" name="roomId" value={roomId} /> : null}
                  <SubmitButton className={PRIMARY_BUTTON}>Start Round</SubmitButton>
                </form>
              ) : null}
            </CardFrame>
          </div>
        </section>
      ) : null}

      {bottom}
    </main>
  );
}
