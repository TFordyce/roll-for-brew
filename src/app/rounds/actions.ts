"use server";

import { serverApi } from "@/lib/api/server";
import {
  isCardNotInDeckError,
  isRoundAlreadyActiveError,
  isSkipVoteRefusedError,
  isStaleRoundError,
} from "@/lib/api/refusals";
import {
  optionalInt,
  optionalString,
  optionalStringList,
  optionalTrimmedString,
  readBoolean,
  requireInt,
  requireString,
} from "@/lib/formData";
import { advanceRound } from "@/app/rounds/advanceRound";
import {
  findCatalogCardByName,
  ignoreStaleRound,
  resolveDeclarationError,
  resolveSpellCastError,
  revalidateRoundSurfaces,
  runRollPipeline,
  type DeclarationActionState,
  type DrawPendingSpellCardManualState,
  type SpellCastActionState,
} from "@/app/rounds/roundActionHelpers";

// --- Declarations & round lifecycle ---

export async function startRoundAction(formData: FormData) {
  const targetRoomId = optionalString(formData, "roomId");

  const api = await serverApi();
  const result = await ignoreStaleRound(
    () => api.startRound(targetRoomId),
    (error) => isRoundAlreadyActiveError(error) || isStaleRoundError(error),
  );
  if (!result.ok) return;

  revalidateRoundSurfaces();
}

// A refused declaration answers an inline error the form shows (as a refused cast does), not the
// error boundary; a stale-round race just refreshes the room.
export async function declareInAction(
  _prev: DeclarationActionState,
  formData: FormData,
): Promise<DeclarationActionState> {
  const roundId = requireString(formData, "roundId", "declareInAction");

  const api = await serverApi();
  try {
    await api.declareIn(roundId);
  } catch (error) {
    return resolveDeclarationError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function declareInLateAction(
  _prev: DeclarationActionState,
  formData: FormData,
): Promise<DeclarationActionState> {
  const roundId = requireString(formData, "roundId", "declareInLateAction");

  const api = await serverApi();
  try {
    await api.declareInLate(roundId);
  } catch (error) {
    return resolveDeclarationError(error);
  }
  await advanceRound(api, roundId, "lateDeclared");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function withdrawDeclarationAction(
  _prev: DeclarationActionState,
  formData: FormData,
): Promise<DeclarationActionState> {
  const roundId = requireString(formData, "roundId", "withdrawDeclarationAction");

  const api = await serverApi();
  try {
    await api.withdrawDeclaration(roundId);
  } catch (error) {
    return resolveDeclarationError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function closeRoundAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "closeRoundAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.closeRound(roundId));
  if (!result.ok) return;

  await advanceRound(api, roundId, "roundClosed");
  revalidateRoundSurfaces();
}

// --- Rolls ---

export async function submitRollAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "submitRollAction");

  const api = await serverApi();
  await runRollPipeline({
    api,
    roundId,
    submit: async () => (await api.submitRoll(roundId)).value,
    onCrit: (trigger) => api.recordPendingSpellDraw(roundId, trigger),
  });
}

export async function submitManualRollAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "submitManualRollAction");
  const value = requireInt(formData, "value", "submitManualRollAction");

  const api = await serverApi();
  await runRollPipeline({
    api,
    roundId,
    submit: async () => {
      await api.submitManualRoll(roundId, value);
      return value;
    },
    onCrit: (trigger) => api.recordPendingSpellDraw(roundId, trigger),
  });
}

// --- Spells & pending dice ---

export async function drawPendingSpellCardAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "drawPendingSpellCardAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.drawPendingSpellCard(roundId));
  if (!result.ok) return;

  revalidateRoundSurfaces();
}

export async function drawPendingSpellCardManualAction(
  _prevState: DrawPendingSpellCardManualState,
  formData: FormData,
): Promise<DrawPendingSpellCardManualState> {
  const roundId = requireString(formData, "roundId", "drawPendingSpellCardManualAction");
  const cardName = optionalTrimmedString(formData, "cardName");
  if (!cardName) {
    return { status: "error", message: "Type the name of the card you drew." };
  }

  const api = await serverApi();
  const catalog = await api.getSpellCardCatalog();
  const match = findCatalogCardByName(catalog, cardName);

  if (!match) {
    return { status: "error", message: `No card in the deck is named "${cardName}" — check the spelling.` };
  }

  try {
    await api.drawPendingSpellCardManual(roundId, match.cardId);
  } catch (error) {
    if (isStaleRoundError(error)) {
      revalidateRoundSurfaces();
      return { status: "idle" };
    }
    if (isCardNotInDeckError(error)) {
      return {
        status: "error",
        message: `${match.name} isn't currently in the deck (already held, or already drawn) — check with your table.`,
      };
    }
    throw error;
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function resolveCardSwapAction(formData: FormData) {
  const keepNew = readBoolean(formData, "keepNew");
  const roomId = requireString(formData, "roomId", "resolveCardSwapAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.resolveCardSwap(roomId, keepNew));
  if (!result.ok) return;

  if (result.value.closedRoundId) {
    await advanceRound(api, result.value.closedRoundId, "reactionWindowChanged");
  }

  revalidateRoundSurfaces();
}

export async function castSpellCardAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "castSpellCardAction");
  const targetPlayerId = optionalString(formData, "targetPlayerId");
  const chosenPlayerIds = optionalStringList(formData, "chosenPlayerIds");
  const declaredNumber = optionalInt(formData, "declaredNumber");

  const api = await serverApi();
  try {
    await api.castSpellCard(roundId, {
      targetPlayerId,
      chosenPlayerIds,
      declaredNumber,
    });
  } catch (error) {
    return resolveSpellCastError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function setSpellCastTargetAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const castId = requireString(formData, "castId", "setSpellCastTargetAction");
  const targetPlayerId = requireString(formData, "targetPlayerId", "setSpellCastTargetAction");
  const roundId = requireString(formData, "roundId", "setSpellCastTargetAction");

  const api = await serverApi();
  try {
    await api.setSpellCastTarget(roundId, castId, targetPlayerId);
  } catch (error) {
    return resolveSpellCastError(error);
  }
  await advanceRound(api, roundId, "deferredTargetSet");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function resolvePendingSpellDieInAppAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "resolvePendingSpellDieInAppAction");
  const castId = requireString(formData, "castId", "resolvePendingSpellDieInAppAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.resolvePendingSpellDieInApp(roundId, castId));
  if (!result.ok) return;

  await advanceRound(api, roundId, "pendingDieResolved");
  revalidateRoundSurfaces();
}

export async function resolvePendingSpellDieManualAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "resolvePendingSpellDieManualAction");
  const castId = requireString(formData, "castId", "resolvePendingSpellDieManualAction");
  const value = optionalInt(formData, "value");
  if (value === undefined) {
    return { status: "error", message: "Enter the whole number you rolled." };
  }

  const api = await serverApi();
  try {
    await api.resolvePendingSpellDieManual(roundId, castId, value);
  } catch (error) {
    return resolveSpellCastError(error);
  }
  await advanceRound(api, roundId, "pendingDieResolved");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function setTeaPartyRevoltTargetAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "setTeaPartyRevoltTargetAction");
  const targetPlayerId = requireString(formData, "targetPlayerId", "setTeaPartyRevoltTargetAction");

  const api = await serverApi();
  try {
    await api.setTeaPartyRevoltTarget(roundId, targetPlayerId);
  } catch (error) {
    return resolveSpellCastError(error);
  }
  await advanceRound(api, roundId, "revoltPickMade");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function endActiveEffectAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "endActiveEffectAction");
  const effectId = requireString(formData, "effectId", "endActiveEffectAction");

  const api = await serverApi();
  try {
    await api.endActiveEffect(roundId, effectId);
  } catch (error) {
    return resolveSpellCastError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

// --- Reactions ---

export async function castReactionSpellCardAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "castReactionSpellCardAction");
  const targetPlayerId = optionalString(formData, "targetPlayerId");
  const targetCastId = optionalString(formData, "targetCastId");
  // Tea-tally Spent's amount (#342); the server clamps it to the caster's modifier.
  const spendAmount = optionalInt(formData, "spendAmount");

  const api = await serverApi();
  try {
    await api.castReactionSpellCard(roundId, { targetPlayerId, targetCastId, spendAmount });
  } catch (error) {
    return resolveSpellCastError(error);
  }

  await advanceRound(api, roundId, "reactionWindowChanged");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function spendCourageTokenAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = requireString(formData, "roundId", "spendCourageTokenAction");

  const api = await serverApi();
  try {
    await api.spendCourageToken(roundId);
  } catch (error) {
    return resolveSpellCastError(error);
  }

  await advanceRound(api, roundId, "reactionWindowChanged");

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function passReactionWindowAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "passReactionWindowAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.passReactionWindow(roundId));
  if (!result.ok) return;

  await advanceRound(api, roundId, "reactionWindowChanged");
  revalidateRoundSurfaces();
}

export async function voteSkipReactionWindowAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "voteSkipReactionWindowAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(
    () => api.voteSkipReactionWindow(roundId),
    (error) => isStaleRoundError(error) || isSkipVoteRefusedError(error),
  );
  if (!result.ok) return;

  await advanceRound(api, roundId, "reactionWindowChanged");
  revalidateRoundSurfaces();
}

// --- Replay ---

export async function confirmRoundReplayAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "confirmRoundReplayAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.confirmRoundReplay(roundId));
  if (!result.ok) return;

  revalidateRoundSurfaces();
}

export async function declineRoundReplayAction(formData: FormData) {
  const roundId = requireString(formData, "roundId", "declineRoundReplayAction");

  const api = await serverApi();
  const result = await ignoreStaleRound(() => api.declineRoundReplay(roundId));
  if (!result.ok) return;

  revalidateRoundSurfaces();
}
