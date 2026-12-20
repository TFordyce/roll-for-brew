export type DrinkType = "tea" | "coffee";
export const DRINK_TYPES: DrinkType[] = ["tea", "coffee"];

export type Milk = "Dairy" | "Oat" | "Soy" | "None";
export const MILK_OPTIONS: Milk[] = ["Dairy", "Oat", "Soy", "None"];

export type Sugar = "None" | "Sprinkle" | "Half Tsp" | "1 Tsp" | "1.5 Tsp" | "2 Tsp" | "3 Tsp";
export const SUGAR_OPTIONS: Sugar[] = ["None", "Sprinkle", "Half Tsp", "1 Tsp", "1.5 Tsp", "2 Tsp", "3 Tsp"];

export type UsualDrink = { milk: Milk; sugar: Sugar; decaf: boolean };

export type MenuEntry = {
  playerId: string;
  drinkType: DrinkType;
  milk: string | null;
  sugar: string | null;
  decaf: boolean;
  noPreferenceSet: boolean;
};

export type RollInputMode = "in_app_only" | "manual_only" | "both";
export const ROLL_INPUT_MODES: RollInputMode[] = ["in_app_only", "manual_only", "both"];
export const DEFAULT_ROLL_INPUT_MODE: RollInputMode = "in_app_only";

export type RoundStatus = "open" | "closed" | "resolved" | "cancelled";

export type ActiveRound = {
  id: string;
  roomId: string;
  startedBy: string;
  status: RoundStatus;
  startedAt: string;
  closedAt: string | null;
  currentLayer: number;
};

export type RoundParticipant = {
  playerId: string;
  displayName: string | null;
  email: string | null;
  avatarUrl: string | null;
  declaredAt: string;
  excludedAt: string | null;
};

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

export type HeldSpellCard = {
  instanceId: string;
  location: "held" | "pending_swap";
  cardName: string;
  castingTime: "A" | "R";
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD" | "CHOSEN_PLAYERS";
  tier: "common" | "rare" | "epic";
  effectText: string;
  effectKind: string | null;
  edition: "4th";
};

export type InDeckSpellCard = {
  cardId: string;
  name: string;
  tier: "common" | "rare" | "epic";
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD";
  castingTime: "A" | "R";
  edition: "4th";
};

export type SpellCollectionCard = {
  cardId: string;
  name: string;
  castingTime: "A" | "R" | null;
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD" | "CHOSEN_PLAYERS" | null;
  tier: "common" | "rare" | "epic";
  effectText: string | null;
  drawCount: number;
  myRating: number | null;
  isCastEligible: boolean;
};

export type PendingCast = {
  castId: string;
  cardName: string;
  target: "OPPONENT" | "PLAYER" | "WILD";
};

export type ActiveEffectBadge = {
  effectId: string;
  targetPlayerId: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
  polarity: "positive" | "negative" | null;
  roundsRemaining: number;
};

export type DispellableEffect = {
  effectId: string;
  targetPlayerId: string;
  targetDisplayName: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
};

export type PendingSpellDie = {
  castId: string;
  cardName: string;
  dice: string;
};

export type CompelledCast = {
  castingTime: "A" | "R";
  cardName: string;
  brewmageddonCasterId: string;
};

export type ReactionStackEntry = {
  castId: string;
  cardName: string;
  casterId: string;
  casterName: string;
  targetStamp: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD";
  negated: boolean;
  parentCastId: string | null;
  seq: number;
};

export type ReactionWindowPendingPlayer = {
  playerId: string;
  displayName: string;
};

export type CourageToken = {
  effectId: string;
  giverPlayerId: string;
  giverDisplayName: string;
  dice: string;
};

export type RateableRound = {
  roundId: string;
  brewerDisplayName: string | null;
  brewerEmail: string;
  resolvedAt: string;
  myScore: number | null;
};

export type PlayerProfile = {
  id: string;
  displayName: string | null;
  email: string;
  avatarUrl: string | null;
  isAdmin: boolean;
  isTest: boolean;
};

export type RealPlayer = { id: string; displayName: string | null; email: string };

export type RosterEntry = {
  playerId: string;
  displayName: string | null;
  email: string;
  avatarUrl: string | null;
  modifier: number;
  isTest: boolean;
};

export type ModifierAdjustment = {
  id: string;
  targetPlayerId: string;
  targetDisplayName: string | null;
  targetEmail: string;
  actorPlayerId: string;
  actorDisplayName: string | null;
  actorEmail: string;
  delta: number;
  reason: string;
  createdAt: string;
};

export type AdminModifierAdjustmentListing = {
  id: string;
  roomId: string;
  roomDate: string;
  targetDisplayName: string | null;
  targetEmail: string;
  actorDisplayName: string | null;
  actorEmail: string;
  delta: number;
  reason: string;
  createdAt: string;
};

export type ModifierBreakdown = {
  cupsMade: number;
  adjustments: number;
  spellEffects: number;
};

export type CardAssignment = {
  cardId: string;
  name: string;
  tier: "common" | "rare" | "epic";
  instanceId: string;
  location: "in_deck" | "held" | "pending_swap";
  heldByPlayerId: string | null;
  heldByDisplayName: string | null;
  heldByEmail: string | null;
  /** A Test Room copy (#644), made by allocating to a Test Player. */
  isTestCopy: boolean;
};

export type MarkChoice = "target" | "beneficiary";
export type DrawRedirectOutcome = "redirected" | "fizzled";

export type AllocationResult = {
  recipientPlayerId: string;
  drawRedirectOutcome: DrawRedirectOutcome | null;
  /** The card went to a Test Player as a new test copy (#644); the real card was not touched. */
  isTestCopy: boolean;
};

export type AdminRoundListing = {
  id: string;
  roomId: string;
  roomDate: string;
  status: RoundStatus;
  startedAt: string;
  startedByDisplayName: string | null;
  startedByEmail: string;
  brewerDisplayName: string | null;
  brewerEmail: string | null;
  cupsMade: number | null;
};

export type WhitelistEntry = { email: string; createdAt: string };
export type AddToWhitelistResult = { added: string[]; alreadyWhitelisted: string[] };

/** Splits a pasted list on commas, semicolons and whitespace (newlines included). */
export function splitEmails(raw: string): string[] {
  return raw.split(/[\s,;]+/).filter((e) => e.length > 0);
}

export type BackfillRollEntry = { playerId: string; value: number };
export type BackfillLayer = BackfillRollEntry[];

export type StatsWindow = "all_time" | "last_30_days";

export function windowFromParam(value: string | undefined): StatsWindow {
  return value === "last_30_days" ? "last_30_days" : "all_time";
}

type LeaderboardPlayer = {
  playerId: string;
  displayName: string | null;
  email: string;
};

export type CupsMadeEntry = LeaderboardPlayer & { cupsMade: number };
export type RoundsLostEntry = LeaderboardPlayer & { roundsLost: number };
export type LossPercentageEntry = LeaderboardPlayer & {
  roundsPlayed: number;
  roundsLost: number;
  lossPercentage: number;
};
export type ModifierPeakEntry = LeaderboardPlayer & { peakModifier: number };

export type PlayerStatsSnapshot = {
  cupsMade: number;
  roundsLost: number;
  roundsPlayed: number;
  lossPercentage: number;
  peakModifier: number;
};

export type RoomHistoryEntry = {
  roomId: string;
  date: string;
  resolvedRoundCount: number;
};

export type RoomRoundEntry = {
  roundId: string;
  resolvedAt: string;
  cupsMade: number;
  starterId: string;
  starterDisplayName: string | null;
  starterEmail: string;
  brewerId: string;
  brewerDisplayName: string | null;
  brewerEmail: string;
  hasProxyRoll: boolean;
  backfilled: boolean;
};

export type RoomAdjustmentEntry = {
  adjustmentId: string;
  createdAt: string;
  delta: number;
  reason: string;
  actorId: string;
  actorDisplayName: string | null;
  actorEmail: string;
  targetId: string;
  targetDisplayName: string | null;
  targetEmail: string;
};
