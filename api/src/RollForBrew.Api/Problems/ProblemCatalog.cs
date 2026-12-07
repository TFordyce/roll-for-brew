using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Api.Problems;

public enum ProblemClass
{
    State = 409,
    Rule = 422,
    Input = 400,
    Auth = 403,
    Missing = 404,
    Unavailable = 503,
}

public sealed record ProblemInfo(string SqlState, string Code, ProblemClass Class, string Title);

public static class ProblemCatalog
{
    private static readonly ProblemInfo[] Rows =
    [
        new("RFB01", "round_not_open_for_rolling", ProblemClass.State, "The round is not open for rolling."),
        new("RFB02", "not_expected_roller", ProblemClass.State, "You are not expected to roll in the current layer."),
        new("RFB03", "round_not_open_for_casting", ProblemClass.State, "The round is not open for casting."),
        new("RFB04", "no_open_reaction_window", ProblemClass.State, "There is no open reaction window for this round."),
        new("RFB05", "round_not_open_for_declarations", ProblemClass.State, "The round is not open for declarations."),
        new("RFB06", "card_not_in_deck", ProblemClass.State, "That card is not currently in the deck."),
        new("RFB07", "card_already_held", ProblemClass.State, "That card is already held by someone."),
        new("RFB08", "player_already_holds_card", ProblemClass.State, "That player already holds a card."),
        new("RFB09", "card_not_assigned", ProblemClass.State, "That card is not assigned to anyone."),
        new("RFB10", "adjustment_delta_zero", ProblemClass.Input, "The adjustment must be non-zero."),
        new("RFB11", "adjustment_reason_required", ProblemClass.Input, "A reason is required."),
        new("RFB12", "adjustment_target_not_in_room", ProblemClass.Rule, "The target is not in today's room."),
        new("RFB13", "adjustment_not_actor", ProblemClass.Auth, "Only the actor can undo their own adjustment."),
        new("RFB14", "adjustment_not_most_recent", ProblemClass.Rule, "Only the most recent adjustment can be undone."),
        new("RFB15", "adjustment_undo_window_passed", ProblemClass.State, "The undo window has passed."),
        new("RFB16", "admin_required_delete_round", ProblemClass.Auth, "Only an admin can delete a round."),
        new("RFB17", "delete_round_reason_required", ProblemClass.Input, "A reason is required."),
        new("RFB18", "round_not_found", ProblemClass.Missing, "Round not found."),
        new("RFB19", "admin_required_delete_adjustment", ProblemClass.Auth, "Only an admin can delete an adjustment."),
        new("RFB20", "delete_adjustment_reason_required", ProblemClass.Input, "A reason is required."),
        new("RFB21", "adjustment_not_found", ProblemClass.Missing, "Adjustment not found."),
        new("RFB22", "brew_rating_score_out_of_range", ProblemClass.Input, "The score must be between 1 and 5."),
        new("RFB23", "brew_rating_round_not_rateable", ProblemClass.Missing, "Round not found or not resolved."),
        new("RFB24", "brew_rating_not_participant", ProblemClass.Auth, "You did not participate in this round."),
        new("RFB25", "brew_rating_self", ProblemClass.Rule, "The brewer cannot rate themself."),
        new("RFB26", "brew_rating_not_most_recent", ProblemClass.Rule, "Only your most recent non-brewer round can be rated."),
        new("RFB27", "brew_rating_window_closed", ProblemClass.State, "The rating window has closed."),
        new("RFB28", "order_drink_type_invalid", ProblemClass.Input, "The drink type must be tea or coffee."),
        new("RFB29", "order_round_not_open", ProblemClass.State, "The round is not open for ordering."),
        new("RFB30", "order_window_closed", ProblemClass.State, "The order window has closed."),
        new("RFB31", "round_closed_for_late_declare", ProblemClass.State, "The round is no longer open for a late declare."),
        new("RFB32", "round_closed_for_proxy_roll", ProblemClass.State, "The round is no longer open for a proxy roll."),
        new("RFB33", "admin_required_backfill", ProblemClass.Auth, "Only an admin can backfill a round."),
        new("RFB34", "backfill_too_few_participants", ProblemClass.Input, "At least 2 participants are required."),
        new("RFB35", "backfill_no_layers", ProblemClass.Input, "At least one layer of rolls is required."),
        new("RFB36", "backfill_round_in_progress", ProblemClass.State, "Another round is already in progress in today's room."),
        new("RFB37", "backfill_layer_roster_mismatch", ProblemClass.Input, "A layer roster or a roll is missing."),
        new("RFB38", "backfill_roll_out_of_range", ProblemClass.Input, "A roll must be between 1 and 20."),
        new("RFB39", "backfill_extra_layer", ProblemClass.Input, "The round already resolved; no further layers are expected."),
        new("RFB40", "backfill_layer_still_tied", ProblemClass.Input, "The layer is still tied; a further layer is required."),
        new("RFB41", "card_rating_score_out_of_range", ProblemClass.Input, "The score must be between 1 and 5."),
        new("RFB42", "card_not_found", ProblemClass.Missing, "Card not found."),
        new("RFB43", "card_rating_no_eligible_cast", ProblemClass.Auth, "You have no eligible cast of this card."),
        new("RFB44", "no_modifier_to_spend", ProblemClass.Rule, "The caster has no modifier to spend."),
        new("RFB45", "spend_amount_required", ProblemClass.Input, "A spend amount is required."),
        new("RFB46", "invalid_cast_target", ProblemClass.Rule, "That is not a valid cast target."),
        new("RFB47", "replay_decision_state", ProblemClass.State, "The replay decision state does not allow this."),
        new("RFB48", "replay_not_caster", ProblemClass.Auth, "Only the caster can keep or scrap the round."),
        new("RFB49", "invalid_invocation", ProblemClass.Rule, "That is not a valid invocation."),
        new("RFB50", "cast_choice_required", ProblemClass.Rule, "A cast choice is required."),
        new("RFB51", "skip_vote_too_early", ProblemClass.State, "Voting has not opened yet."),
        new("RFB52", "skip_vote_not_allowed", ProblemClass.Auth, "You cannot vote to skip."),
        new("RFB53", "heist_target_empty_hand", ProblemClass.Rule, "That player is not holding a card to steal."),
        new("RFB54", "rolling_held_for_compelled_casts", ProblemClass.State, "Rolling is held until every compelled cast is in."),
        new("RFB55", "compelled_cast_required", ProblemClass.Rule, "A compelled cast must be made now."),
        new("RFB56", "no_courage_token_play", ProblemClass.Rule, "There is no Courage Token play available."),
        new("RFB57", "stale_biscuit_choice_required", ProblemClass.State, "The target has a live Stale Biscuit mark; choose where the card lands."),
        new("RFB58", "stale_biscuit_mark_gone", ProblemClass.State, "The Stale Biscuit mark is no longer live."),
    ];

    private static readonly Dictionary<string, ProblemInfo> BySqlState = Rows.ToDictionary(r => r.SqlState);

    public static IReadOnlyList<ProblemInfo> All => Rows;

    public static ProblemInfo? FromSqlState(string? sqlState) =>
        sqlState is not null && BySqlState.TryGetValue(sqlState, out var p) ? p : null;

    /// <summary>Refusals with no RFBnn: SQL raised them as a plain P0001 (or a constraint), so the
    /// code is the API's own. A refusal whose code a catalog row already names keeps that row's class.</summary>
    private static readonly Dictionary<string, (ProblemClass Class, string Title)> ApiOnly = new()
    {
        ["not_present_in_room"] = (ProblemClass.Auth, "You are not present in this round's room."),
        ["not_room_member"] = (ProblemClass.Auth, "You are not a player in this room."),
        ["starter_cannot_withdraw"] = (ProblemClass.Rule, "The round starter cannot withdraw their own declaration."),
        ["close_not_starter"] = (ProblemClass.Auth, "Only the round starter can close declarations."),
        ["close_too_few_declared"] = (ProblemClass.Rule, "At least 2 players must declare in before closing."),
        ["no_room_today"] = (ProblemClass.Missing, "There is no room for today."),
        ["admin_required"] = (ProblemClass.Auth, "Only an admin can do that."),
        ["round_not_in_test_room"] = (ProblemClass.Rule, "That round is not in the Test Room."),
        ["roll_value_out_of_range"] = (ProblemClass.Input, "A roll must be between 1 and 20."),
        ["target_player_not_found"] = (ProblemClass.Missing, "That player was not found."),
        ["round_already_active"] = (ProblemClass.State, "A round is already in progress in this room."),
        ["invalid_draw_trigger"] = (ProblemClass.Input, "A spell draw's trigger must be nat1 or nat20."),
        ["no_pending_spell_draw"] = (ProblemClass.State, "You have no pending spell draw for this round."),
        ["pending_swap_decision_open"] = (ProblemClass.State, "A keep-or-swap decision is still waiting on that player."),
        ["not_round_participant"] = (ProblemClass.Rule, "You are not a participant in this round."),
        ["no_held_card"] = (ProblemClass.State, "You are not holding a card."),
        ["not_an_action_card"] = (ProblemClass.Rule, "Only Action cards can be cast pre-roll."),
        ["target_not_castable_pre_roll"] = (ProblemClass.Rule, "Cards with this target cannot be cast pre-roll yet."),
        ["invalid_declared_number"] = (ProblemClass.Input, "The declared number must be between 1 and 20."),
        ["cast_not_found"] = (ProblemClass.Missing, "Cast not found."),
        ["not_cast_caster"] = (ProblemClass.Auth, "Only the caster can set this cast's target."),
        ["cast_not_awaiting_target"] = (ProblemClass.State, "This cast is not awaiting a target."),
        ["held_card_cannot_dispel"] = (ProblemClass.Rule, "Your held card cannot end that effect."),
        ["active_effect_not_found"] = (ProblemClass.Missing, "Active effect not found."),
        ["effect_undispellable"] = (ProblemClass.Rule, "That effect cannot be dispelled."),
        ["active_effect_not_in_room"] = (ProblemClass.Rule, "That active effect is not in this room."),
        ["not_die_target"] = (ProblemClass.Auth, "Only the affected player can resolve this die."),
        ["no_pending_spell_die"] = (ProblemClass.State, "This cast has no pending die to resolve."),
        ["die_value_out_of_range"] = (ProblemClass.Input, "That total is not possible on these dice."),
        ["no_revolt_pick_outstanding"] = (ProblemClass.State, "No Tea Party Revolt pick is outstanding."),
        ["revolt_picker_not_ready"] = (ProblemClass.State, "Not everyone has rolled yet."),
        ["not_revolt_picker"] = (ProblemClass.Auth, "Only the lowest roller can choose who makes tea."),
        ["not_a_reaction_card"] = (ProblemClass.Rule, "Only Reaction cards can be cast into a reaction window."),
        ["target_not_castable_as_reaction"] = (ProblemClass.Rule, "Cards with this target cannot be cast as a reaction yet."),
        ["target_cast_not_found"] = (ProblemClass.Missing, "The target cast is not in this round."),
        ["no_pending_swap_decision"] = (ProblemClass.State, "You have no keep-or-swap decision waiting."),
        ["room_not_found"] = (ProblemClass.Missing, "Room not found."),
        ["invalid_mark_choice"] = (ProblemClass.Input, "The Stale Biscuit choice must be target or beneficiary."),
        ["test_room_not_found"] = (ProblemClass.Missing, "The Test Room was not found."),
        ["whitelist_emails_required"] = (ProblemClass.Input, "Send at least one email."),
        ["whitelist_too_many_emails"] = (ProblemClass.Input, "Too many emails in one request."),
        ["whitelist_email_invalid"] = (ProblemClass.Input, "Not a valid email."),
        ["whitelist_email_not_found"] = (ProblemClass.Missing, "That email is not on the whitelist."),
    };

    public static ProblemException FromRefusal(CommandRefusal e) =>
        Rows.FirstOrDefault(r => r.Code == e.Code) is { } info ? ProblemException.FromInfo(info, e.Message)
        : ApiOnly.TryGetValue(e.Code, out var api) ? new(e.Code, api.Class, api.Title, e.Message)
        : throw new InvalidOperationException($"no problem mapping for refusal {e.Code}", e);

    /// <summary>The resolver's refusals. SQL raises these as a plain P0001, so they have no
    /// RFBnn; the code is the resolver's and the detail its message.</summary>
    public static ProblemException FromResolveException(ResolveException e) => e.Code switch
    {
        "resolve_round_not_found" => new(e.Code, ProblemClass.Missing, "Round not found.", e.Message),
        "resolve_round_not_all_rolled" => new(e.Code, ProblemClass.State, "Not everyone has rolled yet.", e.Message),
        "resolve_round_not_participant" => new(e.Code, ProblemClass.Rule, "The tea maker is not in this round.", e.Message),
        _ => throw new InvalidOperationException($"no problem mapping for resolver code {e.Code}", e),
    };
}
