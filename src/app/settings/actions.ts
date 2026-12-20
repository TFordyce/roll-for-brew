"use server";

import { revalidatePath } from "next/cache";
import { createClient, getCurrentPlayer } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getIsAdmin } from "@/lib/api/reads";
import { logAdjustmentFailureMessage } from "@/lib/api/refusals";
import {
  DRINK_TYPES,
  MILK_OPTIONS,
  ROLL_INPUT_MODES,
  SUGAR_OPTIONS,
  type DrinkType,
  type Milk,
  type RollInputMode,
  type Sugar,
} from "@/lib/api/types";
import { setAdminModeEnabled, setHoldOwnDieUntilReveal } from "@/lib/preferences";

export type UpdateRollInputModeState = { status: "idle" } | { status: "saved" };

export async function updateRollInputModeAction(
  _prevState: UpdateRollInputModeState,
  formData: FormData,
): Promise<UpdateRollInputModeState> {
  const mode = formData.get("rollInputMode");
  if (typeof mode !== "string" || !ROLL_INPUT_MODES.includes(mode as RollInputMode)) {
    throw new Error("updateRollInputModeAction: invalid rollInputMode");
  }

  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);
  if (!current) {
    throw new Error("updateRollInputModeAction: not authenticated");
  }

  const api = await serverApi(supabase);
  await api.setMySettings(mode);
  revalidatePath("/settings");
  return { status: "saved" };
}

export type UpdateUsualDrinkState = { status: "idle" } | { status: "saved"; drinkType: DrinkType };

export async function updateUsualDrinkAction(
  _prevState: UpdateUsualDrinkState,
  formData: FormData,
): Promise<UpdateUsualDrinkState> {
  const drinkType = formData.get("drinkType");
  const milk = formData.get("milk");
  const sugar = formData.get("sugar");
  const decaf = formData.get("decaf") !== null;

  if (typeof drinkType !== "string" || !DRINK_TYPES.includes(drinkType as DrinkType)) {
    throw new Error("updateUsualDrinkAction: invalid drinkType");
  }
  if (typeof milk !== "string" || !MILK_OPTIONS.includes(milk as Milk)) {
    throw new Error("updateUsualDrinkAction: invalid milk");
  }
  if (typeof sugar !== "string" || !SUGAR_OPTIONS.includes(sugar as Sugar)) {
    throw new Error("updateUsualDrinkAction: invalid sugar");
  }

  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);
  if (!current) {
    throw new Error("updateUsualDrinkAction: not authenticated");
  }

  const api = await serverApi(supabase);
  await api.setMyUsualDrink(drinkType, { milk, sugar, decaf });
  revalidatePath("/settings");
  return { status: "saved", drinkType: drinkType as DrinkType };
}

export async function setAdminModeAction(formData: FormData): Promise<void> {
  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);
  if (!current) {
    throw new Error("setAdminModeAction: not authenticated");
  }

  const api = await serverApi(supabase);
  const isAdmin = await getIsAdmin(api, current.playerId);
  if (!isAdmin) {
    throw new Error("setAdminModeAction: caller is not an admin");
  }

  await setAdminModeEnabled(formData.get("adminMode") === "true");
  revalidatePath("/settings");
  revalidatePath("/");
}

export async function setHoldOwnDieUntilRevealAction(formData: FormData): Promise<void> {
  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);
  if (!current) {
    throw new Error("setHoldOwnDieUntilRevealAction: not authenticated");
  }

  await setHoldOwnDieUntilReveal(formData.get("holdOwnDie") === "true");
  revalidatePath("/settings");
  revalidatePath("/");
}

export type LogModifierAdjustmentState = { status: "idle" } | { status: "error"; message: string };

export async function logModifierAdjustmentAction(
  _prevState: LogModifierAdjustmentState,
  formData: FormData,
): Promise<LogModifierAdjustmentState> {
  const targetPlayerId = formData.get("targetPlayerId");
  const rawDelta = formData.get("delta");
  const reason = formData.get("reason");

  if (typeof targetPlayerId !== "string" || !targetPlayerId) {
    return { status: "error", message: "Choose who this adjustment is for." };
  }
  const delta = typeof rawDelta === "string" ? Number(rawDelta) : NaN;
  if (!Number.isInteger(delta) || delta === 0) {
    return { status: "error", message: "Enter a non-zero whole number." };
  }
  if (typeof reason !== "string" || !reason.trim()) {
    return { status: "error", message: "A reason is required." };
  }

  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);
  if (!current) {
    throw new Error("logModifierAdjustmentAction: not authenticated");
  }

  const api = await serverApi(supabase);
  try {
    await api.logModifierAdjustment(targetPlayerId, delta, reason);
  } catch (error) {
    const message = logAdjustmentFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }

  revalidatePath("/settings");
  return { status: "idle" };
}

export async function deleteModifierAdjustmentAction(formData: FormData): Promise<void> {
  const adjustmentId = formData.get("adjustmentId");
  if (typeof adjustmentId !== "string" || !adjustmentId) {
    throw new Error("deleteModifierAdjustmentAction: missing adjustmentId");
  }

  const api = await serverApi();
  await api.deleteModifierAdjustment(adjustmentId);
  revalidatePath("/settings");
}
