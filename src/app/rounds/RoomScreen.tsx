"use client";

import type { ReactNode } from "react";
import { useRoomRefresh, useRoomView } from "@/lib/room/RoomViewProvider";
import type { RoomViewResponse } from "@/lib/api/client";
import { lastDripNotice, type LastDripPreview } from "@/lib/game/lastDrip";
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
import {
  closeRoundAction,
  declareInAction,
  declareInLateAction,
  startRoundAction,
  withdrawDeclarationAction,
} from "@/app/rounds/actions";
import { DeclarationForm } from "@/app/rounds/DeclarationForm";
import { RoundReplayPrompt } from "@/app/rounds/RoundReplayPrompt";
import { RoundReveal } from "@/app/rounds/RoundReveal";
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
import { RoomRosterGrid } from "@/app/rounds/RoomRosterGrid";
import { RoundRecapHistory } from "@/app/_components/RoundRecapHistory";
import { CardFrame } from "@/app/_components/CardFrame";
import { SubmitButton } from "@/app/_components/SubmitButton";
import { BrewRatingPanel } from "@/app/_components/BrewRatingPanel";
import { LiveRollForOthers } from "@/app/admin/test-room/LiveRollForOthers";

// The main element's `p-8`. Kept as a number because the inline bottom padding
// below replaces that edge to make room for the dice table.
const MAIN_PADDING_PX = 32;

const BUTTON_BASE =
  "w-full rounded-md border-2 px-4 py-2 font-display text-sm uppercase tracking-widest disabled:cursor-not-allowed";
const PRIMARY_BUTTON =
  `${BUTTON_BASE} border-gilt bg-ember text-parchment hover:bg-ember-bright disabled:border-gilt-dark disabled:bg-tavern-panel-dark disabled:text-parchment-dim disabled:hover:bg-tavern-panel-dark`;
const SECONDARY_BUTTON =
  `${BUTTON_BASE} border-gilt-dark bg-transparent text-parchment-dim hover:border-gilt hover:text-parchment disabled:hover:border-gilt-dark disabled:hover:text-parchment-dim`;

const VARIANT_CONFIG = {
  home: {
    showBrewRating: true,
    showLiveRollForOthers: false,
    showBottomOrderPicker: false,
    orderCueDirection: "above",
    idleRosterTitle: "The Room",
    includeRoomIdOnStart: false,
  },
  testRoom: {
    showBrewRating: false,
    showLiveRollForOthers: true,
    showBottomOrderPicker: true,
    orderCueDirection: "below",
    idleRosterTitle: "Test Roster",
    includeRoomIdOnStart: true,
  },
} as const;

type ReactionSkipVote = NonNullable<RoomViewResponse["viewer"]["reaction"]>["skipVote"];

function toSkipVoteProps(skipVote: ReactionSkipVote) {
  if (!skipVote) return null;
  return {
    votes: skipVote.votes,
    threshold: skipVote.threshold,
    hasVoted: skipVote.hasVoted,
    canVote: skipVote.canVote,
    waitedOn: skipVote.waitedOn,
    graceEndsAt: new Date(Date.parse(skipVote.pollRoundStartedAt) + SKIP_VOTE_GRACE_MS),
  };
}

function selectViewerData(viewer: RoomViewResponse["viewer"]) {
  return {
    heldCards: viewer.heldCards as HeldSpellCard[],
    heldCard: viewer.heldCard as HeldSpellCard | null,
    heldReactionCard: viewer.heldReactionCard as HeldSpellCard | null,
    dispellableEffects: viewer.dispellableEffects as DispellableEffect[],
    rollInputMode: viewer.rollInputMode as RollInputMode | null,
    spellDieRollInputMode: viewer.spellDieRollInputMode as RollInputMode | null,
    drinkDefault: viewer.defaultDrinkType as DrinkType | null,
    lastDrip: viewer.lastDripPreview as LastDripPreview | null,
    menu: viewer.menu as MenuEntry[],
    pendingCasts: viewer.pendingCasts as PendingCast[],
    compelledMine: (viewer.compelledCast?.mine ?? null) as CompelledCast | null,
    pendingDrawTrigger: viewer.pendingSpellDraw?.trigger as "nat1" | "nat20" | undefined,
  };
}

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
  const config = VARIANT_CONFIG[variant];
  const isTestRoom = variant === "testRoom";

  const roster = room.roster;
  const namesByPlayerId = room.namesByPlayerId;
  const nameOf = (id: string, fallback = "Someone") => namesByPlayerId[id] ?? fallback;

  const participants = active?.participants ?? [];
  const currentLayer = active?.currentLayer ?? 0;
  const showClosed = active?.status === "closed";
  const tiedParticipants = active?.tiedParticipants ?? [];
  const compelled = viewer.compelledCast;
  const reaction = viewer.reaction;
  const selected = selectViewerData(viewer);
  const castNotice = lastDripNotice(selected.lastDrip, (id) => nameOf(id, "A player"));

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

      {config.showBrewRating ? (
        <BrewRatingPanel round={viewer.rateableRound} raterInitials={raterInitials} />
      ) : null}

      {viewer.panels.menu ? (
        <RoundMenu entries={selected.menu} participants={viewer.menuParticipants} />
      ) : null}

      {viewer.pendingSpellDraw && selected.pendingDrawTrigger ? (
        <SpellDrawChoicePanel
          roundId={viewer.pendingSpellDraw.roundId}
          trigger={selected.pendingDrawTrigger}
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

      {active && viewer.panels.pendingSpellDie && selected.spellDieRollInputMode ? (
        <PendingSpellDiePanel
          roundId={active.roundId}
          pendingDice={viewer.pendingSpellDice}
          rollInputMode={selected.spellDieRollInputMode}
        />
      ) : null}

      {afterTopPanels}

      {active && viewer.panels.compelledCast ? (
        <CompelledCastPanel
          roundId={active.roundId}
          compelled={selected.compelledMine}
          held={selected.heldCard}
          brewmageddonCasterName={selected.compelledMine ? nameOf(selected.compelledMine.brewmageddonCasterId) : ""}
          waitingOnNames={(compelled?.waitingOnOthers ?? [])
            .filter((id) => id !== selfPlayerId)
            .map((id) => namesByPlayerId[id] ?? id)}
          participants={participants}
          selfPlayerId={selfPlayerId}
          dispellableEffects={selected.dispellableEffects}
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
        heldCards={selected.heldCards}
        held={selected.heldCard}
        pendingCasts={selected.pendingCasts}
        roundId={active?.roundId ?? null}
        roundIsClosed={showClosed}
        participants={participants}
        selfPlayerId={selfPlayerId}
        roomId={roomId}
      />
      <HeldCardThumbnail
        held={selected.heldCard}
        dispellableEffects={selected.dispellableEffects}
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
                  rollInputMode={selected.rollInputMode}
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
                <RoomRosterGrid
                  roster={roster}
                  mode="open"
                  isTestRoom={isTestRoom}
                  roomId={roomId}
                  selfPlayerId={selfPlayerId}
                  startedBy={active.startedBy}
                  orderRoundId={viewer.orderRoundId ?? undefined}
                  orderInitialDrinkType={selected.drinkDefault}
                  orderPlaced={Boolean(viewer.myOrderForRound)}
                />

                {viewer.orderCue ? (
                  <p className="mt-4 text-xs text-gilt-bright">
                    🫖 Don&rsquo;t forget to set your Order {config.orderCueDirection}.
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

          {active && viewer.panels.rollInput && selected.rollInputMode ? (
            <RollInputPicker
              mode={selected.rollInputMode}
              roundId={active.roundId}
              onRollSubmitted={die.rollSubmitted}
            />
          ) : null}

          {config.showLiveRollForOthers && active ? <LiveRollForOthers view={view} /> : null}
        </section>
      ) : null}

      {config.showBottomOrderPicker && viewer.orderRoundId ? (
        <section className="w-full max-w-md">
          <OrderPicker
            key={viewer.orderRoundId}
            roundId={viewer.orderRoundId}
            initialDrinkType={selected.drinkDefault}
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
          heldReactionCard={selected.heldReactionCard}
          stack={reaction.stackInResolutionOrder}
          participants={participants}
          pendingPlayers={reaction.pendingPlayers}
          skipVote={toSkipVoteProps(reaction.skipVote)}
          compelled={reaction.compelled}
          courageTokens={reaction.courageTokens}
          selfModifier={roster.find((r) => r.playerId === selfPlayerId)?.modifier ?? 0}
        />
      ) : null}

      {!active && !heldReveal ? (
        <section className="w-full max-w-md">
          <div>
            <CardFrame title={config.idleRosterTitle}>
              <RoomRosterGrid
                roster={roster}
                mode="idle"
                isTestRoom={isTestRoom}
                roomId={roomId}
                selfPlayerId={selfPlayerId}
                orderRoundId={viewer.orderRoundId ?? undefined}
                orderInitialDrinkType={selected.drinkDefault}
              />

              {viewer.canStartRound ? (
                <form action={startRoundAction} className="mt-4">
                  {config.includeRoomIdOnStart ? <input type="hidden" name="roomId" value={roomId} /> : null}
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
