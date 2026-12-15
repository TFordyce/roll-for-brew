import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type LayerRoll = {
  playerId: string;
  value: number;
  modifierSnapshot: number;
  discardedValue: number | null;
  enteredByAdmin: boolean;
};

export type CompletedLayer = {
  layer: number;
  rolls: LayerRoll[];
};

type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function submitRoll(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<number> {
  return (await api().submitRoll(roundId)).value;
}

export async function submitManualRoll(
  supabase: SupabaseClient,
  roundId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().submitManualRoll(roundId, value);
}

export async function submitRollAs(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<number> {
  return (await api().submitRollAs(roundId, playerId)).value;
}

export async function submitManualRollAs(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().submitManualRollAs(roundId, playerId, value);
}

export async function adminProxyRoll(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().adminProxyRoll(roundId, playerId, value);
}

export {
  parseLastDripPassedOver,
  type LastDripPassedOver,
  type LastDripPassedOverReason,
  type LastDripPreview,
  type RawLastDripPassedOver,
} from "@/lib/game/lastDrip";

export {
  parseResolutionTrace,
  type DrawRedirectTrigger,
  type FailedOverrideCondition,
  type ForfeitReason,
  type HeistFizzleReason,
  type ImmunityTier,
  type KnownTraceStepKind,
  type OverrideCondition,
  type OverrideNoopReason,
  type RawTraceStep,
  type ResolutionTraceStep,
  type RollPairOp,
  type TraceStepCondition,
  type TraceStepDetail,
  type TraceStepOutcome,
} from "@/lib/game/traceStepKinds";
