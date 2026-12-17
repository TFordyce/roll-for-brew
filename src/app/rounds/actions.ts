"use server";

import { serverApi } from "@/lib/api/server";
import {
  isCardNotInDeckError,
  isRoundAlreadyActiveError,
  isSkipVoteRefusedError,
  isStaleRoundError,
} from "@/lib/api/refusals";
import { advanceRound } from "@/app/rounds/advanceRound";
import {
  maybeRecordPendingSpellDraw,
  resolveDeclarationError,
  resolveSpellCastError,
  revalidateRoundSurfaces,
  type DeclarationActionState,
  type SpellCastActionState,
} from "@/app/rounds/roundActionHelpers";

export async function startRoundAction(formData: FormData) {
  const rawRoomId = formData.get("roomId");
  const targetRoomId = typeof rawRoomId === "string" && rawRoomId ? rawRoomId : undefined;

  const api = await serverApi();
  try {
    await api.startRound(targetRoomId);
  } catch (error) {
    if (!isRoundAlreadyActiveError(error)) throw error;
  }

  revalidateRoundSurfaces();
}

// A refused declaration answers an inline error the form shows (as a refused cast does), not the
// error boundary; a stale-round race just refreshes the room.
export async function declareInAction(_prev: DeclarationActionState, formData: FormData): Promise<DeclarationActionState> {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("declareInAction: missing roundId");
  }

  const api = await serverApi();
  try {
    await api.declareIn(roundId);
  } catch (error) {
    return resolveDeclarationError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function declareInLateAction(_prev: DeclarationActionState, formData: FormData): Promise<DeclarationActionState> {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("declareInLateAction: missing roundId");
  }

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

export async function withdrawDeclarationAction(_prev: DeclarationActionState, formData: FormData): Promise<DeclarationActionState> {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("withdrawDeclarationAction: missing roundId");
  }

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
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("closeRoundAction: missing roundId");
  }

  const api = await serverApi();
  await api.closeRound(roundId);
  await advanceRound(api, roundId, "roundClosed");

  revalidateRoundSurfaces();
}

export async function submitRollAction(formData: FormData) {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("submitRollAction: missing roundId");
  }

  const api = await serverApi();
  let value: number;
  try {
    ({ value } = await api.submitRoll(roundId));
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }
  await maybeRecordPendingSpellDraw(api, value, roundId);
  await advanceRound(api, roundId, "layerRolled");

  revalidateRoundSurfaces();
}

export async function submitManualRollAction(formData: FormData) {
  const roundId = formData.get("roundId");
  const rawValue = formData.get("value");
  const value = typeof rawValue === "string" ? Number(rawValue) : NaN;

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("submitManualRollAction: missing roundId");
  }
  if (!Number.isInteger(value)) {
    throw new Error("submitManualRollAction: value must be a whole number");
  }

  const api = await serverApi();
  try {
    await api.submitManualRoll(roundId, value);
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }
  await maybeRecordPendingSpellDraw(api, value, roundId);
  await advanceRound(api, roundId, "layerRolled");

  revalidateRoundSurfaces();
}

export async function resolvePendingSpellDieInAppAction(formData: FormData) {
  const roundId = formData.get("roundId");
  const castId = formData.get("castId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("resolvePendingSpellDieInAppAction: missing roundId");
  }
  if (typeof castId !== "string" || !castId) {
    throw new Error("resolvePendingSpellDieInAppAction: missing castId");
  }

  const api = await serverApi();
  try {
    await api.resolvePendingSpellDieInApp(roundId, castId);
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }
  await advanceRound(api, roundId, "pendingDieResolved");

  revalidateRoundSurfaces();
}

export async function resolvePendingSpellDieManualAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = formData.get("roundId");
  const castId = formData.get("castId");
  const rawValue = formData.get("value");
  const value = typeof rawValue === "string" ? Number(rawValue) : NaN;

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("resolvePendingSpellDieManualAction: missing roundId");
  }
  if (typeof castId !== "string" || !castId) {
    throw new Error("resolvePendingSpellDieManualAction: missing castId");
  }
  if (!Number.isInteger(value)) {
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

export async function resolveCardSwapAction(formData: FormData) {
  const keepNew = formData.get("keepNew") === "true";
  const roomId = formData.get("roomId");

  if (typeof roomId !== "string" || !roomId) {
    throw new Error("resolveCardSwapAction: missing roomId");
  }

  const api = await serverApi();
  const { closedRoundId } = await api.resolveCardSwap(roomId, keepNew);

  if (closedRoundId) {
    await advanceRound(api, closedRoundId, "reactionWindowChanged");
  }

  revalidateRoundSurfaces();
}

export async function drawPendingSpellCardAction(formData: FormData) {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("drawPendingSpellCardAction: missing roundId");
  }

  const api = await serverApi();
  await api.drawPendingSpellCard(roundId);
  revalidateRoundSurfaces();
}

export type DrawPendingSpellCardManualState = { status: "idle" } | { status: "error"; message: string };

export async function drawPendingSpellCardManualAction(
  _prevState: DrawPendingSpellCardManualState,
  formData: FormData,
): Promise<DrawPendingSpellCardManualState> {
  const roundId = formData.get("roundId");
  const rawCardName = formData.get("cardName");
  const cardName = typeof rawCardName === "string" ? rawCardName.trim() : "";

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("drawPendingSpellCardManualAction: missing roundId");
  }
  if (!cardName) {
    return { status: "error", message: "Type the name of the card you drew." };
  }

  const api = await serverApi();
  const catalog = await api.getSpellCardCatalog();
  const normalized = cardName.toLowerCase();
  const match = catalog.find((c) => c.name.toLowerCase() === normalized);

  if (!match) {
    return { status: "error", message: `No card in the deck is named "${cardName}" — check the spelling.` };
  }

  try {
    await api.drawPendingSpellCardManual(roundId, match.cardId);
  } catch (error) {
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

export async function castSpellCardAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = formData.get("roundId");
  const rawTarget = formData.get("targetPlayerId");
  const targetPlayerId = typeof rawTarget === "string" && rawTarget ? rawTarget : undefined;
  const chosenPlayerIds = formData.getAll("chosenPlayerIds").filter((v): v is string => typeof v === "string" && v.length > 0);
  const rawDeclaredNumber = formData.get("declaredNumber");
  const declaredNumber =
    typeof rawDeclaredNumber === "string" && rawDeclaredNumber ? Number(rawDeclaredNumber) : undefined;

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("castSpellCardAction: missing roundId");
  }

  const api = await serverApi();
  try {
    await api.castSpellCard(roundId, {
      targetPlayerId,
      chosenPlayerIds: chosenPlayerIds.length > 0 ? chosenPlayerIds : undefined,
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
  const castId = formData.get("castId");
  const targetPlayerId = formData.get("targetPlayerId");
  const roundId = formData.get("roundId");

  if (typeof castId !== "string" || !castId) {
    throw new Error("setSpellCastTargetAction: missing castId");
  }
  if (typeof targetPlayerId !== "string" || !targetPlayerId) {
    throw new Error("setSpellCastTargetAction: missing targetPlayerId");
  }
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("setSpellCastTargetAction: missing roundId");
  }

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

export async function setTeaPartyRevoltTargetAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = formData.get("roundId");
  const targetPlayerId = formData.get("targetPlayerId");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("setTeaPartyRevoltTargetAction: missing roundId");
  }
  if (typeof targetPlayerId !== "string" || !targetPlayerId) {
    throw new Error("setTeaPartyRevoltTargetAction: missing targetPlayerId");
  }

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
  const roundId = formData.get("roundId");
  const effectId = formData.get("effectId");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("endActiveEffectAction: missing roundId");
  }
  if (typeof effectId !== "string" || !effectId) {
    throw new Error("endActiveEffectAction: missing effectId");
  }

  const api = await serverApi();
  try {
    await api.endActiveEffect(roundId, effectId);
  } catch (error) {
    return resolveSpellCastError(error);
  }

  revalidateRoundSurfaces();
  return { status: "idle" };
}

export async function castReactionSpellCardAction(
  _prevState: SpellCastActionState,
  formData: FormData,
): Promise<SpellCastActionState> {
  const roundId = formData.get("roundId");
  const rawTargetPlayer = formData.get("targetPlayerId");
  const targetPlayerId = typeof rawTargetPlayer === "string" && rawTargetPlayer ? rawTargetPlayer : undefined;
  const rawTargetCast = formData.get("targetCastId");
  const targetCastId = typeof rawTargetCast === "string" && rawTargetCast ? rawTargetCast : undefined;
  // Tea-tally Spent's amount (#342); the server clamps it to the caster's modifier.
  const rawSpend = formData.get("spendAmount");
  const parsedSpend = typeof rawSpend === "string" && rawSpend.trim() ? Number(rawSpend) : NaN;
  const spendAmount = Number.isInteger(parsedSpend) ? parsedSpend : undefined;

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("castReactionSpellCardAction: missing roundId");
  }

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
  const roundId = formData.get("roundId");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("spendCourageTokenAction: missing roundId");
  }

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
  const roundId = formData.get("roundId");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("passReactionWindowAction: missing roundId");
  }

  const api = await serverApi();
  try {
    await api.passReactionWindow(roundId);
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }

  await advanceRound(api, roundId, "reactionWindowChanged");

  revalidateRoundSurfaces();
}

export async function voteSkipReactionWindowAction(formData: FormData) {
  const roundId = formData.get("roundId");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("voteSkipReactionWindowAction: missing roundId");
  }

  const api = await serverApi();
  try {
    await api.voteSkipReactionWindow(roundId);
  } catch (error) {
    if (!isStaleRoundError(error) && !isSkipVoteRefusedError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }

  await advanceRound(api, roundId, "reactionWindowChanged");

  revalidateRoundSurfaces();
}

export async function confirmRoundReplayAction(formData: FormData) {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("confirmRoundReplayAction: missing roundId");
  }

  const api = await serverApi();
  await api.confirmRoundReplay(roundId);

  revalidateRoundSurfaces();
}

export async function declineRoundReplayAction(formData: FormData) {
  const roundId = formData.get("roundId");
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("declineRoundReplayAction: missing roundId");
  }

  const api = await serverApi();
  await api.declineRoundReplay(roundId);

  revalidateRoundSurfaces();
}
