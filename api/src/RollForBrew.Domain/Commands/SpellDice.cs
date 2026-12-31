using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Slice 5b (spec #533, #556): what resolve_pending_spell_die_in_app / _manual,
/// set_tea_party_revolt_target and spend_courage_token decide, as writes and events.
/// Pure over the locked round's snapshot and dice.
/// </summary>
public static class SpellDice
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    /// <summary>resolve_pending_spell_die_in_app: the server rolls the affected player's Pending
    /// Spell Die and records the raw, unsigned total. The result is that total.</summary>
    public static Decision<int> Roll(RoundSnapshot? s, Guid roundId, Guid castId, string player, IDieRoller dice)
    {
        const string fn = "resolve_pending_spell_die_in_app";
        var spec = PendingDie(s, roundId, castId, player, fn);
        var total = spec.Roll(dice);
        return new Decision<int>([new SetCastDiceRoll(castId, total)], Changed, total);
    }

    /// <summary>resolve_pending_spell_die_manual: the affected player enters the total they rolled.</summary>
    public static Decision<bool> Enter(RoundSnapshot? s, Guid roundId, Guid castId, string player, int? value)
    {
        const string fn = "resolve_pending_spell_die_manual";
        var spec = PendingDie(s, roundId, castId, player, fn);
        if (value is not { } v || !spec.Contains(v))
            throw Refusals.DieValueOutOfRange.Exception($"{fn}: value must be between {spec.Min} and {spec.Max}");
        return new Decision<bool>([new SetCastDiceRoll(castId, v)], Changed, true);
    }

    private static DiceSpec PendingDie(RoundSnapshot? s, Guid roundId, Guid castId, string player, string fn)
    {
        var cast = s?.SpellCasts.FirstOrDefault(c => c.Id == castId && c.RoundId == roundId)
            ?? throw Refusals.CastNotFound.Exception($"{fn}: cast not found");
        // SQL compared with <>, so a cast with no target (a TABLE placeholder) passed this check.
        if (cast.TargetPlayerId is not null && cast.TargetPlayerId != player)
            throw Refusals.NotDieTarget.Exception($"{fn}: only the affected player can resolve this die");
        if (cast.EffectKind != "dice_modifier" || cast.CastInputs.Has("dice_roll"))
            throw Refusals.NoPendingSpellDie.Exception($"{fn}: this cast has no pending die to resolve");
        return DiceSpec.Parse(((JsonElement?)cast.EffectParams).Text("dice"), $"{fn}: on cast {castId}");
    }

    /// <summary>set_tea_party_revolt_target: the Revolt Picker (the lowest roller once the
    /// dice are final, #717) names who makes tea. Fills every outstanding Revolt cast.</summary>
    public static Decision<bool> PickRevoltTarget(RoundSnapshot? s, Guid roundId, string player, string targetPlayerId)
    {
        const string fn = "set_tea_party_revolt_target";
        var round = s?.Rounds.FirstOrDefault(r => r.Id == roundId)
            ?? throw Refusals.RoundNotFound.Exception($"{fn}: round not found");
        if (round.Status != "closed")
            throw Refusals.RoundNotOpenForCasting.Exception($"{fn}: round is not awaiting a pick");

        var casts = RoundQueries.OutstandingRevoltCasts(s!, roundId);
        var outstanding = casts.Select(c => c.Id).ToList();
        if (outstanding.Count == 0 && s!.SpellCasts.Any(c => c.RoundId == roundId && !c.Negated && c.TargetPlayerId is null
                && c.EffectParams.Text("picker") == "lowest_roller" && !c.CastInputs.Has("revolt_pick_abandoned")))
            throw Refusals.RevoltPickerNotReady.Exception($"{fn}: the dice aren't final yet");
        if (outstanding.Count == 0)
            throw Refusals.NoRevoltPickOutstanding.Exception($"{fn}: no Tea Party Revolt pick is outstanding");

        if (player != RoundQueries.RevoltPick(s!, roundId)!.RevoltPicker)
            throw Refusals.NotRevoltPicker.Exception($"{fn}: only the lowest roller can choose who makes tea");
        if (!s!.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == targetPlayerId && p.ExcludedAt is null))
            throw Refusals.InvalidCastTarget.Exception($"{fn}: target is not a participant in this round");
        // The newest one decides who makes tea.
        var deciding = casts.OrderBy(c => c.CastAt).ThenBy(c => c.Seq).Last();
        if (CardPlayability.RefusesTarget(s, roundId, deciding.CasterId, "TABLE", deciding.EffectKind, deciding.EffectParams, targetPlayerId) is { } refused)
            throw refused.Exception();

        return new Decision<bool>([new PickRevoltTarget(outstanding, targetPlayerId, player)], Changed, true);
    }

    /// <summary>spend_courage_token: the caller spends their oldest live, unspent Courage Token in
    /// the open Layer-0 Reaction Window, as a CASTER Pending Spell Die row, and bumps the poll.
    /// The result is the spend's cast id.</summary>
    public static Decision<Guid> SpendCourageToken(
        RoundSnapshot? s, Guid roundId, string player, Func<Guid>? newId = null)
    {
        const string fn = "spend_courage_token";
        var window = s is null ? null : ReactionWindows.NewestOpen(s, roundId);
        if (window is null || s is null)
            throw Refusals.NoOpenReactionWindow.Exception($"{fn}: no open reaction window for this round");
        if (!s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == player))
            throw Refusals.NotRoundParticipant.Exception($"{fn}: caller is not a participant in this round");
        if (window.Layer != 0)
            throw Refusals.NoCourageTokenPlay.Exception(
                $"{fn}: a Courage Token adds to your first roll, so it can only be spent in the first reaction window");
        if (!s.Rolls.Any(r => r.RoundId == roundId && r.PlayerId == player && r.Layer == 0))
            throw Refusals.NoCourageTokenPlay.Exception($"{fn}: you have no roll this round to add to");

        // _unspent_courage_tokens: the live projection, oldest first.
        var round = s.Rounds.First(r => r.Id == roundId);
        var token = ActiveEffects.AsOf(s, round.RoomId, roundId)
            .FirstOrDefault(e => e.EffectKind == "courage_token" && e.TargetPlayerId == player)
            ?? throw Refusals.NoCourageTokenPlay.Exception($"{fn}: you have no Courage Token to spend");
        var gift = s.SpellCasts.First(c => c.Id == token.SourceCastId);
        var diceSpec = ((JsonElement?)token.EffectParams).Text("dice") ?? "1d6";

        var castId = (newId ?? Guid.NewGuid)();
        var row = new SpellCastRow(
            castId, roundId, player, gift.CardInstanceId, player, false, EffectKind.DiceModifier.ToWire(),
            DomainJson.ToElement(new JsonObject { ["dice"] = diceSpec }), null, s.DbNow, window.Id, false, 0, "CASTER",
            DomainJson.ToElement(new JsonObject { ["courage_token_cast_id"] = token.SourceCastId.ToString() }),
            null, null, null, 0, null);
        var insert = new InsertSpellCast(row);
        var after = SnapshotPatcher.Apply(s, insert);
        return new Decision<Guid>(
            [insert, .. ReactionWindows.ReopenOrClosePoll(after, roundId, window.Id)],
            Changed, castId);
    }
}
