using System.Reflection;

namespace RollForBrew.Domain;

/// <summary>HTTP problem category for a domain refusal (numeric value is the HTTP status code).</summary>
public enum RefusalKind
{
    Input = 400,
    Auth = 403,
    Missing = 404,
    State = 409,
    Rule = 422,
    Unavailable = 503,
}

/// <summary>One compile-time refusal entry: stable wire <see cref="Code"/>, HTTP category, and default title.</summary>
public sealed record Refusal(string Code, RefusalKind Kind, string Title)
{
    public int Status => (int)Kind;

    public RefusalException Exception(string? detail = null, Exception? inner = null) => new(this, detail, inner);
}

/// <summary>The single typed refusal exception thrown by domain commands, the resolver, and API rules.</summary>
public sealed class RefusalException(Refusal refusal, string? detail = null, Exception? inner = null)
    : Exception(detail ?? refusal.Title, inner)
{
    public Refusal Refusal { get; } = refusal;
    public string Code => Refusal.Code;
    public RefusalKind Kind => Refusal.Kind;
    public string Title => Refusal.Title;
    public string? Detail { get; } = detail;
    public int Status => Refusal.Status;
}

/// <summary>Single compile-time catalog of every domain, resolver, and API refusal.</summary>
public static class Refusals
{
    // --- Rounds & rolling ---
    public static readonly Refusal RoundNotFound = new("round_not_found", RefusalKind.Missing, "Round not found.");
    public static readonly Refusal RoundNotOpenForRolling = new("round_not_open_for_rolling", RefusalKind.State, "The round is not open for rolling.");
    public static readonly Refusal NotExpectedRoller = new("not_expected_roller", RefusalKind.State, "You are not expected to roll in the current layer.");
    public static readonly Refusal RoundNotOpenForCasting = new("round_not_open_for_casting", RefusalKind.State, "The round is not open for casting.");
    public static readonly Refusal NoOpenReactionWindow = new("no_open_reaction_window", RefusalKind.State, "There is no open reaction window for this round.");
    public static readonly Refusal RoundNotOpenForDeclarations = new("round_not_open_for_declarations", RefusalKind.State, "The round is not open for declarations.");
    public static readonly Refusal RoundClosedForLateDeclare = new("round_closed_for_late_declare", RefusalKind.State, "The round is no longer open for a late declare.");
    public static readonly Refusal RoundClosedForProxyRoll = new("round_closed_for_proxy_roll", RefusalKind.State, "The round is no longer open for a proxy roll.");
    public static readonly Refusal RoundAlreadyActive = new("round_already_active", RefusalKind.State, "A round is already in progress in this room.");
    public static readonly Refusal RoundNotInTestRoom = new("round_not_in_test_room", RefusalKind.Rule, "That round is not in the Test Room.");
    public static readonly Refusal RollValueOutOfRange = new("roll_value_out_of_range", RefusalKind.Input, "A roll must be between 1 and 20.");
    public static readonly Refusal StarterCannotWithdraw = new("starter_cannot_withdraw", RefusalKind.Rule, "The round starter cannot withdraw their own declaration.");
    public static readonly Refusal CloseNotStarter = new("close_not_starter", RefusalKind.Auth, "Only the round starter can close declarations.");
    public static readonly Refusal CloseTooFewDeclared = new("close_too_few_declared", RefusalKind.Rule, "At least 2 players must declare in before closing.");
    public static readonly Refusal NotRoundParticipant = new("not_round_participant", RefusalKind.Rule, "You are not a participant in this round.");
    public static readonly Refusal RollingHeldForCompelledCasts = new("rolling_held_for_compelled_casts", RefusalKind.State, "Rolling is held until every compelled cast is in.");
    public static readonly Refusal CompelledCastRequired = new("compelled_cast_required", RefusalKind.Rule, "A compelled cast must be made now.");

    // --- Resolver ---
    public static readonly Refusal ResolveRoundNotFound = new("resolve_round_not_found", RefusalKind.Missing, "Round not found.");
    public static readonly Refusal ResolveRoundNotAllRolled = new("resolve_round_not_all_rolled", RefusalKind.State, "Not everyone has rolled yet.");
    public static readonly Refusal ResolveRoundNotParticipant = new("resolve_round_not_participant", RefusalKind.Rule, "The tea maker is not in this round.");

    // --- Rooms & membership ---
    public static readonly Refusal RoomNotFound = new("room_not_found", RefusalKind.Missing, "Room not found.");
    public static readonly Refusal NoRoomToday = new("no_room_today", RefusalKind.Missing, "There is no room for today.");
    public static readonly Refusal TestRoomNotFound = new("test_room_not_found", RefusalKind.Missing, "The Test Room was not found.");
    public static readonly Refusal NotPresentInRoom = new("not_present_in_room", RefusalKind.Auth, "You are not present in this round's room.");
    public static readonly Refusal NotPresentInRoundRoom = new("not_present_in_round_room", RefusalKind.Auth, "You are not present in this round's room.");
    public static readonly Refusal NotRoomMember = new("not_room_member", RefusalKind.Auth, "You are not a player in this room.");
    public static readonly Refusal RecapNotInRoom = new("recap_not_in_room", RefusalKind.Auth, "You are not in this round's room.");
    public static readonly Refusal PlayerNotFound = new("player_not_found", RefusalKind.Missing, "Player not found.");
    public static readonly Refusal TargetPlayerNotFound = new("target_player_not_found", RefusalKind.Missing, "That player was not found.");

    // --- Cards, draws & deck ---
    public static readonly Refusal CardNotFound = new("card_not_found", RefusalKind.Missing, "Card not found.");
    public static readonly Refusal CardNotInDeck = new("card_not_in_deck", RefusalKind.State, "That card is not currently in the deck.");
    public static readonly Refusal CardAlreadyHeld = new("card_already_held", RefusalKind.State, "That card is already held by someone.");
    public static readonly Refusal PlayerAlreadyHoldsCard = new("player_already_holds_card", RefusalKind.State, "That player already holds a card.");
    public static readonly Refusal CardNotAssigned = new("card_not_assigned", RefusalKind.State, "That card is not assigned to anyone.");
    public static readonly Refusal InvalidDrawTrigger = new("invalid_draw_trigger", RefusalKind.Input, "A spell draw's trigger must be nat1 or nat20.");
    public static readonly Refusal NoPendingSpellDraw = new("no_pending_spell_draw", RefusalKind.State, "You have no pending spell draw for this round.");
    public static readonly Refusal PendingSwapDecisionOpen = new("pending_swap_decision_open", RefusalKind.State, "A keep-or-swap decision is still waiting on that player.");
    public static readonly Refusal NoPendingSwapDecision = new("no_pending_swap_decision", RefusalKind.State, "You have no keep-or-swap decision waiting.");
    public static readonly Refusal NoHeldCard = new("no_held_card", RefusalKind.State, "You are not holding a card.");
    public static readonly Refusal StaleBiscuitChoiceRequired = new("stale_biscuit_choice_required", RefusalKind.State, "The target has a live Stale Biscuit mark; choose where the card lands.");
    public static readonly Refusal StaleBiscuitMarkGone = new("stale_biscuit_mark_gone", RefusalKind.State, "The Stale Biscuit mark is no longer live.");
    public static readonly Refusal InvalidMarkChoice = new("invalid_mark_choice", RefusalKind.Input, "The Stale Biscuit choice must be target or beneficiary.");

    // --- Casting, reactions, dice & replays ---
    public static readonly Refusal NotAnActionCard = new("not_an_action_card", RefusalKind.Rule, "Only Action cards can be cast pre-roll.");
    public static readonly Refusal NotAReactionCard = new("not_a_reaction_card", RefusalKind.Rule, "Only Reaction cards can be cast into a reaction window.");
    public static readonly Refusal TargetNotCastablePreRoll = new("target_not_castable_pre_roll", RefusalKind.Rule, "Cards with this target cannot be cast pre-roll yet.");
    public static readonly Refusal TargetNotCastableAsReaction = new("target_not_castable_as_reaction", RefusalKind.Rule, "Cards with this target cannot be cast as a reaction yet.");
    public static readonly Refusal InvalidCastTarget = new("invalid_cast_target", RefusalKind.Rule, "That is not a valid cast target.");
    public static readonly Refusal InvalidInvocation = new("invalid_invocation", RefusalKind.Rule, "That is not a valid invocation.");
    public static readonly Refusal CastChoiceRequired = new("cast_choice_required", RefusalKind.Rule, "A cast choice is required.");
    public static readonly Refusal InvalidDeclaredNumber = new("invalid_declared_number", RefusalKind.Input, "The declared number must be between 1 and 20.");
    public static readonly Refusal CastNotFound = new("cast_not_found", RefusalKind.Missing, "Cast not found.");
    public static readonly Refusal TargetCastNotFound = new("target_cast_not_found", RefusalKind.Missing, "The target cast is not in this round.");
    public static readonly Refusal NotCastCaster = new("not_cast_caster", RefusalKind.Auth, "Only the caster can set this cast's target.");
    public static readonly Refusal CastNotAwaitingTarget = new("cast_not_awaiting_target", RefusalKind.State, "This cast is not awaiting a target.");
    public static readonly Refusal HeldCardCannotDispel = new("held_card_cannot_dispel", RefusalKind.Rule, "Your held card cannot end that effect.");
    public static readonly Refusal ActiveEffectNotFound = new("active_effect_not_found", RefusalKind.Missing, "Active effect not found.");
    public static readonly Refusal EffectUndispellable = new("effect_undispellable", RefusalKind.Rule, "That effect cannot be dispelled.");
    public static readonly Refusal ActiveEffectNotInRoom = new("active_effect_not_in_room", RefusalKind.Rule, "That active effect is not in this room.");
    public static readonly Refusal NoModifierToSpend = new("no_modifier_to_spend", RefusalKind.Rule, "The caster has no modifier to spend.");
    public static readonly Refusal SpendAmountRequired = new("spend_amount_required", RefusalKind.Input, "A spend amount is required.");
    public static readonly Refusal NoPreviousRound = new("no_previous_round", RefusalKind.Rule, "There is no previous round to pick a tea maker from.");
    public static readonly Refusal LastTeaMakerAbsent = new("last_tea_maker_absent", RefusalKind.Rule, "Last round's tea maker is not in this round.");
    public static readonly Refusal NoValidTarget = new("no_valid_target", RefusalKind.Rule, "That card has nobody to act on right now.");
    public static readonly Refusal TargetCannotMakeTea = new("target_cannot_make_tea", RefusalKind.Rule, "That player cannot be made to brew.");
    public static readonly Refusal TargetNotRolling = new("target_not_rolling", RefusalKind.Rule, "That player is not rolling this round.");
    public static readonly Refusal HeistTargetEmptyHand = new("heist_target_empty_hand", RefusalKind.Rule, "That player is not holding a card to steal.");
    public static readonly Refusal NotDieTarget = new("not_die_target", RefusalKind.Auth, "Only the affected player can resolve this die.");
    public static readonly Refusal NoPendingSpellDie = new("no_pending_spell_die", RefusalKind.State, "This cast has no pending die to resolve.");
    public static readonly Refusal DieValueOutOfRange = new("die_value_out_of_range", RefusalKind.Input, "That total is not possible on these dice.");
    public static readonly Refusal NoRevoltPickOutstanding = new("no_revolt_pick_outstanding", RefusalKind.State, "No Tea Party Revolt pick is outstanding.");
    public static readonly Refusal RevoltPickerNotReady = new("revolt_picker_not_ready", RefusalKind.State, "The dice are not final yet.");
    public static readonly Refusal NotRevoltPicker = new("not_revolt_picker", RefusalKind.Auth, "Only the lowest roller can choose who makes tea.");
    public static readonly Refusal NoCourageTokenPlay = new("no_courage_token_play", RefusalKind.Rule, "There is no Courage Token play available.");
    public static readonly Refusal SkipVoteTooEarly = new("skip_vote_too_early", RefusalKind.State, "Voting has not opened yet.");
    public static readonly Refusal SkipVoteNotAllowed = new("skip_vote_not_allowed", RefusalKind.Auth, "You cannot vote to skip.");
    public static readonly Refusal ReplayDecisionState = new("replay_decision_state", RefusalKind.State, "The replay decision state does not allow this.");
    public static readonly Refusal ReplayNotCaster = new("replay_not_caster", RefusalKind.Auth, "Only the caster can keep or scrap the round.");

    // --- Modifier adjustments ---
    public static readonly Refusal AdjustmentDeltaZero = new("adjustment_delta_zero", RefusalKind.Input, "The adjustment must be non-zero.");
    public static readonly Refusal AdjustmentReasonRequired = new("adjustment_reason_required", RefusalKind.Input, "A reason is required.");
    public static readonly Refusal AdjustmentTargetNotInRoom = new("adjustment_target_not_in_room", RefusalKind.Rule, "The target is not in today's room.");
    public static readonly Refusal AdjustmentNotActor = new("adjustment_not_actor", RefusalKind.Auth, "Only the actor can undo their own adjustment.");
    public static readonly Refusal AdjustmentNotMostRecent = new("adjustment_not_most_recent", RefusalKind.Rule, "Only the most recent adjustment can be undone.");
    public static readonly Refusal AdjustmentUndoWindowPassed = new("adjustment_undo_window_passed", RefusalKind.State, "The undo window has passed.");
    public static readonly Refusal AdjustmentNotFound = new("adjustment_not_found", RefusalKind.Missing, "Adjustment not found.");

    // --- Brew & spell card ratings ---
    public static readonly Refusal BrewRatingScoreOutOfRange = new("brew_rating_score_out_of_range", RefusalKind.Input, "The score must be between 1 and 5.");
    public static readonly Refusal BrewRatingRoundNotRateable = new("brew_rating_round_not_rateable", RefusalKind.Missing, "Round not found or not resolved.");
    public static readonly Refusal BrewRatingNotParticipant = new("brew_rating_not_participant", RefusalKind.Auth, "You did not participate in this round.");
    public static readonly Refusal BrewRatingSelf = new("brew_rating_self", RefusalKind.Rule, "The brewer cannot rate themself.");
    public static readonly Refusal BrewRatingNotMostRecent = new("brew_rating_not_most_recent", RefusalKind.Rule, "Only your most recent non-brewer round can be rated.");
    public static readonly Refusal BrewRatingWindowClosed = new("brew_rating_window_closed", RefusalKind.State, "The rating window has closed.");
    public static readonly Refusal CardRatingScoreOutOfRange = new("card_rating_score_out_of_range", RefusalKind.Input, "The score must be between 1 and 5.");
    public static readonly Refusal CardRatingNoEligibleCast = new("card_rating_no_eligible_cast", RefusalKind.Auth, "You have no eligible cast of this card.");

    // --- Orders ---
    public static readonly Refusal OrderDrinkTypeInvalid = new("order_drink_type_invalid", RefusalKind.Input, "The drink type must be tea or coffee.");
    public static readonly Refusal OrderRoundNotOpen = new("order_round_not_open", RefusalKind.State, "The round is not open for ordering.");
    public static readonly Refusal OrderWindowClosed = new("order_window_closed", RefusalKind.State, "The order window has closed.");

    // --- Round backfill ---
    public static readonly Refusal AdminRequiredBackfill = new("admin_required_backfill", RefusalKind.Auth, "Only an admin can backfill a round.");
    public static readonly Refusal BackfillTooFewParticipants = new("backfill_too_few_participants", RefusalKind.Input, "At least 2 participants are required.");
    public static readonly Refusal BackfillNoLayers = new("backfill_no_layers", RefusalKind.Input, "At least one layer of rolls is required.");
    public static readonly Refusal BackfillRoundInProgress = new("backfill_round_in_progress", RefusalKind.State, "Another round is already in progress in today's room.");
    public static readonly Refusal BackfillLayerRosterMismatch = new("backfill_layer_roster_mismatch", RefusalKind.Input, "A layer roster or a roll is missing.");
    public static readonly Refusal BackfillRollOutOfRange = new("backfill_roll_out_of_range", RefusalKind.Input, "A roll must be between 1 and 20.");
    public static readonly Refusal BackfillExtraLayer = new("backfill_extra_layer", RefusalKind.Input, "The round already resolved; no further layers are expected.");
    public static readonly Refusal BackfillLayerStillTied = new("backfill_layer_still_tied", RefusalKind.Input, "The layer is still tied; a further layer is required.");
    public static readonly Refusal BackfillNotResolvable = new("backfill_not_resolvable", RefusalKind.Rule, "Those rolls do not belong to the round's participants.");

    // --- Admin, Acting As, whitelist & misc API ---
    public static readonly Refusal AdminRequired = new("admin_required", RefusalKind.Auth, "Only an admin can do that.");
    public static readonly Refusal AdminRequiredDeleteRound = new("admin_required_delete_round", RefusalKind.Auth, "Only an admin can delete a round.");
    public static readonly Refusal DeleteRoundReasonRequired = new("delete_round_reason_required", RefusalKind.Input, "A reason is required.");
    public static readonly Refusal AdminRequiredDeleteAdjustment = new("admin_required_delete_adjustment", RefusalKind.Auth, "Only an admin can delete an adjustment.");
    public static readonly Refusal DeleteAdjustmentReasonRequired = new("delete_adjustment_reason_required", RefusalKind.Input, "A reason is required.");
    public static readonly Refusal AdminRequiredSetActingAs = new("admin_required_set_acting_as", RefusalKind.Auth, "Only an admin can set Acting As.");
    public static readonly Refusal ActingAsTargetNotFound = new("acting_as_target_not_found", RefusalKind.Missing, "The target player was not found.");
    public static readonly Refusal AdminRequiredInDeckCards = new("admin_required_in_deck_cards", RefusalKind.Auth, "Only an admin can list the in-deck cards.");
    public static readonly Refusal InDeckCardsTestRoomOnly = new("in_deck_cards_test_room_only", RefusalKind.State, "The in-deck cards are listed only for the Test Room.");
    public static readonly Refusal StatsWindowInvalid = new("stats_window_invalid", RefusalKind.Input, "The window must be all_time or last_30_days.");
    public static readonly Refusal WhitelistEmailsRequired = new("whitelist_emails_required", RefusalKind.Input, "Send at least one email.");
    public static readonly Refusal WhitelistTooManyEmails = new("whitelist_too_many_emails", RefusalKind.Input, "Too many emails in one request.");
    public static readonly Refusal WhitelistEmailInvalid = new("whitelist_email_invalid", RefusalKind.Input, "Not a valid email.");
    public static readonly Refusal WhitelistEmailNotFound = new("whitelist_email_not_found", RefusalKind.Missing, "That email is not on the whitelist.");
    public static readonly Refusal BroadcastFailed = new("broadcast_failed", RefusalKind.Unavailable, "The change could not be announced, so it was not applied.");
    public static readonly Refusal UsualDrinkTypeInvalid = new("usual_drink_type_invalid", RefusalKind.Input, "The drink type must be tea or coffee.");
    public static readonly Refusal UsualDrinkMilkInvalid = new("usual_drink_milk_invalid", RefusalKind.Input, "The milk is not one of the options.");
    public static readonly Refusal UsualDrinkSugarInvalid = new("usual_drink_sugar_invalid", RefusalKind.Input, "The sugar is not one of the options.");
    public static readonly Refusal RollInputModeInvalid = new("roll_input_mode_invalid", RefusalKind.Input, "The roll input mode is not one of the options.");

    public static readonly IReadOnlyList<Refusal> All =
        typeof(Refusals).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Refusal))
            .Select(f => (Refusal)f.GetValue(null)!)
            .ToList();

    private static readonly Dictionary<string, Refusal> ByCode = All.ToDictionary(r => r.Code, StringComparer.Ordinal);

    public static Refusal? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code, out var r) ? r : null;
}
