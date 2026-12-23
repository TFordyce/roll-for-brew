import { revalidatePath } from "next/cache";
import {
  isStaleRoundError,
  resolveDeclarationError as resolveDeclarationRefusal,
  resolveSpellCastError as resolveSpellCastRefusal,
  type ActionErrorState,
} from "@/lib/api/refusals";
import { advanceRound, type AdvanceRoundApi } from "@/app/rounds/advanceRound";

export type SpellCastActionState = ActionErrorState;
export type DeclarationActionState = ActionErrorState;
export type DrawPendingSpellCardManualState = ActionErrorState;

export type CritTrigger = "nat1" | "nat20";

export function revalidateRoundSurfaces() {
  revalidatePath("/");
  revalidatePath("/admin/test-room");
}

export function critTriggerForRoll(value: number): CritTrigger | null {
  if (value === 1) return "nat1";
  if (value === 20) return "nat20";
  return null;
}

export type StaleRoundOutcome<T> = { ok: true; value: T } | { ok: false };

/**
 * Runs a round mutation and quietly refreshes the room on a lost stale-round race
 * instead of throwing to the Next.js error boundary.
 */
export async function ignoreStaleRound<T>(
  run: () => Promise<T>,
  isIgnored: (error: unknown) => boolean = isStaleRoundError,
  revalidate: () => void = revalidateRoundSurfaces,
): Promise<StaleRoundOutcome<T>> {
  try {
    return { ok: true, value: await run() };
  } catch (error) {
    if (!isIgnored(error)) throw error;
    revalidate();
    return { ok: false };
  }
}

export type RunRollPipelineOptions = {
  api: AdvanceRoundApi;
  roundId: string;
  submit: () => Promise<number>;
  onCrit: (trigger: CritTrigger) => Promise<unknown>;
  advance?: typeof advanceRound;
  revalidate?: () => void;
};

/**
 * Shared roll -> crit spell draw -> advanceRound -> revalidateRoundSurfaces pipeline
 * used by player roll actions and Test Room admin roll-as actions.
 */
export async function runRollPipeline({
  api,
  roundId,
  submit,
  onCrit,
  advance = advanceRound,
  revalidate = revalidateRoundSurfaces,
}: RunRollPipelineOptions): Promise<void> {
  const result = await ignoreStaleRound(submit, isStaleRoundError, revalidate);
  if (!result.ok) return;

  const trigger = critTriggerForRoll(result.value);
  if (trigger) await onCrit(trigger);
  await advance(api, roundId, "layerRolled");
  revalidate();
}

export function findCatalogCardByName<T extends { name: string }>(
  catalog: readonly T[],
  rawName: string,
): T | undefined {
  const normalized = rawName.trim().toLowerCase();
  if (!normalized) return undefined;
  return catalog.find((card) => card.name.trim().toLowerCase() === normalized);
}

export function resolveSpellCastError(error: unknown): SpellCastActionState {
  return resolveSpellCastRefusal(error, revalidateRoundSurfaces);
}

export function resolveDeclarationError(error: unknown): DeclarationActionState {
  return resolveDeclarationRefusal(error, revalidateRoundSurfaces);
}
