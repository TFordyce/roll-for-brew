using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>The round's newest open Reaction Window, read and locked before the call, because
/// the snapshot's window rows carry no <c>opened_at</c> and SQL serialised spends on that lock.</summary>
public sealed record OpenWindow(Guid Id, int Layer);

/// <summary>
/// Slice 5b (spec #533, #556): what resolve_pending_spell_die_in_app / _manual,
/// set_tea_party_revolt_target and spend_courage_token decide, as writes and events. The actor
/// and (for a spend) the open window are resolved before the call, so each method is pure given
/// its inputs and dice. The poll bump after a spend is <see cref="ReactionWindows.ReopenOrClosePoll"/> (a bridge until #558).
/// </summary>
public static class SpellDice
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    /// <summary>resolve_pending_spell_die_in_app: the server rolls the affected player's Pending
    /// Spell Die and records the raw, unsigned total. The result is that total.</summary>
    public static Decision<int> Roll(RoundSnapshot? s, Guid roundId, Guid castId, string player, IDieRoller dice)
    {
        const string fn = "resolve_pending_spell_die_in_app";
        var (count, sides) = PendingDie(s, roundId, castId, player, fn);
        var total = 0;
        for (var i = 0; i < count; i++) total += dice.Roll(sides);
        return new Decision<int>([new SetCastDiceRoll(castId, total)], Changed, total);
    }

    /// <summary>resolve_pending_spell_die_manual: the affected player enters the total they rolled.</summary>
    public static Decision<bool> Enter(RoundSnapshot? s, Guid roundId, Guid castId, string player, int? value)
    {
        const string fn = "resolve_pending_spell_die_manual";
        var (count, sides) = PendingDie(s, roundId, castId, player, fn);
        if (value is not { } v || v < count || v > count * sides)
            throw new CommandRefusal("die_value_out_of_range", $"{fn}: value must be between {count} and {count * sides}");
        return new Decision<bool>([new SetCastDiceRoll(castId, v)], Changed, true);
    }

    private static (int Count, int Sides) PendingDie(RoundSnapshot? s, Guid roundId, Guid castId, string player, string fn)
    {
        var cast = s?.SpellCasts.FirstOrDefault(c => c.Id == castId && c.RoundId == roundId)
            ?? throw new CommandRefusal("cast_not_found", $"{fn}: cast not found");
        // SQL compared with <>, so a cast with no target (a TABLE placeholder) passed this check.
        if (cast.TargetPlayerId is not null && cast.TargetPlayerId != player)
            throw new CommandRefusal("not_die_target", $"{fn}: only the affected player can resolve this die");
        if (cast.EffectKind != "dice_modifier" || cast.CastInputs.Has("dice_roll"))
            throw new CommandRefusal("no_pending_spell_die", $"{fn}: this cast has no pending die to resolve");
        var m = Regex.Match(((JsonElement?)cast.EffectParams).Text("dice") ?? "", @"^(\d+)d(\d+)$");
        if (!m.Success) throw new InvalidOperationException($"{fn}: bad dice spec on cast {castId}");
        return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
    }

    /// <summary>set_tea_party_revolt_target: the Revolt Picker (the lowest raw Layer-0 roller,
    /// ties to the smallest player id) names who makes tea. Fills every outstanding Revolt cast.</summary>
    public static Decision<bool> PickRevoltTarget(RoundSnapshot? s, Guid roundId, string player, string targetPlayerId)
    {
        const string fn = "set_tea_party_revolt_target";
        var round = s?.Rounds.FirstOrDefault(r => r.Id == roundId)
            ?? throw new CommandRefusal("round_not_found", $"{fn}: round not found");
        if (round.Status != "closed")
            throw new CommandRefusal("round_not_open_for_casting", $"{fn}: round is not awaiting a pick");

        // _revolt_outstanding_casts: over the stored rows, as SQL read them.
        var outstanding = s!.SpellCasts
            .Where(c => c.RoundId == roundId && c.EffectKind == "tea_maker_override"
                && ((JsonElement?)c.EffectParams).Text("picker") == "lowest_roller"
                && !c.Negated && c.TargetPlayerId is null && !c.CastInputs.Has("revolt_pick_abandoned"))
            .Select(c => c.Id).ToList();
        if (outstanding.Count == 0)
            throw new CommandRefusal("no_revolt_pick_outstanding", $"{fn}: no Tea Party Revolt pick is outstanding");

        var picker = RevoltPicker(s, roundId)
            ?? throw new CommandRefusal("revolt_picker_not_ready", $"{fn}: not everyone has rolled yet");
        if (player != picker)
            throw new CommandRefusal("not_revolt_picker", $"{fn}: only the lowest roller can choose who makes tea");
        if (!s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == targetPlayerId && p.ExcludedAt is null))
            throw new CommandRefusal("invalid_cast_target", $"{fn}: target is not a participant in this round");

        return new Decision<bool>([new PickRevoltTarget(outstanding, targetPlayerId, player)], Changed, true);
    }

    /// <summary>_revolt_picker: null until every expected Layer-0 roller has rolled.</summary>
    private static string? RevoltPicker(RoundSnapshot s, Guid roundId)
    {
        var rolls = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == 0).ToList();
        if (rolls.Count < LayerReadiness.Of(s, roundId, 0).ExpectedRollerIds.Count) return null;
        return rolls.OrderBy(r => r.Value).ThenBy(r => r.PlayerId, StringComparer.Ordinal).FirstOrDefault()?.PlayerId;
    }

    /// <summary>spend_courage_token: the caller spends their oldest live, unspent Courage Token in
    /// the open Layer-0 Reaction Window, as a CASTER Pending Spell Die row, and bumps the poll.
    /// The result is the spend's cast id.</summary>
    public static Decision<Guid> SpendCourageToken(
        RoundSnapshot? s, Guid roundId, string player, OpenWindow? window, Func<Guid>? newId = null)
    {
        const string fn = "spend_courage_token";
        if (window is null || s is null)
            throw new CommandRefusal("no_open_reaction_window", $"{fn}: no open reaction window for this round");
        if (!s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == player))
            throw new CommandRefusal("not_round_participant", $"{fn}: caller is not a participant in this round");
        if (window.Layer != 0)
            throw new CommandRefusal("no_courage_token_play",
                $"{fn}: a Courage Token adds to your first roll, so it can only be spent in the first reaction window");
        if (!s.Rolls.Any(r => r.RoundId == roundId && r.PlayerId == player && r.Layer == 0))
            throw new CommandRefusal("no_courage_token_play", $"{fn}: you have no roll this round to add to");

        // _unspent_courage_tokens: the live projection, oldest first.
        var round = s.Rounds.First(r => r.Id == roundId);
        var token = ActiveEffects.AsOf(s, round.RoomId, roundId)
            .FirstOrDefault(e => e.EffectKind == "courage_token" && e.TargetPlayerId == player)
            ?? throw new CommandRefusal("no_courage_token_play", $"{fn}: you have no Courage Token to spend");
        var gift = s.SpellCasts.First(c => c.Id == token.SourceCastId);
        var diceSpec = ((JsonElement?)token.EffectParams).Text("dice") ?? "1d6";

        var castId = (newId ?? Guid.NewGuid)();
        var row = new SpellCastRow(
            castId, roundId, player, gift.CardInstanceId, player, false, "dice_modifier",
            Json(new JsonObject { ["dice"] = diceSpec }), null, s.DbNow, window.Id, false, 0, "CASTER",
            Json(new JsonObject { ["courage_token_cast_id"] = token.SourceCastId.ToString() }),
            null, null, null, 0, null);
        // _rr_reopen_or_close_reaction_poll, in C# since #558: judged with the spend in place,
        // because the spend is what can leave nobody with a Reaction Source.
        var after = s with { SpellCasts = [.. s.SpellCasts, row] };
        return new Decision<Guid>(
            [new InsertSpellCast(row), .. ReactionWindows.ReopenOrClosePoll(after, roundId, window.Id)],
            Changed, castId);
    }

    private static JsonElement Json(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement;
}
