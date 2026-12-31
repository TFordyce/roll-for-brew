import type { RoomViewResponse } from "@/lib/api/client";

export type RoomView = RoomViewResponse;
export type RoomRosterEntry = RoomView["room"]["roster"][number];
export type RoomEffectBadge = RoomRosterEntry["effectBadges"][number];
export type RoomActiveRound = NonNullable<RoomView["room"]["activeRound"]>;
export type RoomParticipant = RoomActiveRound["participants"][number];
export type RoomTiedParticipant = RoomActiveRound["tiedParticipants"][number];
export type RoomSwapRolloff = NonNullable<RoomActiveRound["swapRolloff"]>;
export type RoomHistoryEntry = RoomView["room"]["history"][number];
export type RoomMenuParticipant = RoomView["viewer"]["menuParticipants"][number];
export type RoomRateableRound = NonNullable<RoomView["viewer"]["rateableRound"]>;
export type RoomReactionView = NonNullable<RoomView["viewer"]["reaction"]>;
export type RoomReactionStackEntry = RoomReactionView["stackInResolutionOrder"][number];
