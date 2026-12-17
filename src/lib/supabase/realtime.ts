export function roomChannelName(roomId: string): string {
  return `room:${roomId}`;
}

export type RoundRevealedPayload = {
  roundId: string;
  layer: number;
  brewerId: string;
  cupsMade: number;
  rolls: { playerId: string; value: number; discardedValue: number | null; enteredByAdmin: boolean }[];
  version?: number;
};

export type LayerTiedPayload = {
  roundId: string;
  layer: number;
  tiedPlayerIds: string[];
  version?: number;
};

export type LayerRollsRevealedPayload = {
  roundId: string;
  layer: number;
  rolls: { playerId: string; value: number; discardedValue: number | null; enteredByAdmin: boolean }[];
  version?: number;
};

export type RoomChangedPayload = {
  version?: number;
};
