using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

public sealed record ReactionCastRequest(string? TargetPlayerId = null, Guid? TargetCastId = null, int? SpendAmount = null);

/// <summary>
/// Slice 6b (spec #533, #559): what cast_reaction_spell_card and resolve_card_swap decide, as
/// writes and events. The actor, their held card and the window the endpoint locked are resolved
/// before the call, so each method is pure given its inputs and dice. The cast's own RNG helpers
/// (<c>_rr_build_copy_inputs</c>, <c>_rr_record_backfire</c>) had no other SQL caller, so they are
/// C# here. <c>_rr_finish_compelled_cast</c> stays the bridge slice 5a made it. Eligibility after
/// a cast or a swap goes through <see cref="ReactionWindows.IsReactionSource"/>, the one predicate.
/// </summary>
public static class ReactionCasting
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    private static readonly HashSet<string> TableFanOutKinds =
        ["flat_modifier", "dice_modifier", "modifier_multiplier", "set_modifier", "forced_reroll"];

    private static readonly HashSet<string> EagerKinds = ["advantage", "disadvantage", "forced_reroll", "roll_flip", "roll_swap"];

    private static readonly HashSet<string> InvocationCards = ["Saucerer's Apprentice", "Brew-merang", "Genie in the Teapot"];

    /// <summary>cast_reaction_spell_card: arm the caller's held Reaction card into the round's open
    /// window. The result is the cast's first row id (null for a card that emitted none).</summary>
    public static Decision<Guid?> Cast(
        RoundSnapshot? s, Guid roundId, string player, HeldCard? held, OpenWindow? window,
        ReactionCastRequest req, IDieRoller dice, Func<Guid>? newId = null)
    {
        const string fn = "cast_reaction_spell_card";
        if (window is null || s is null)
            throw new CommandRefusal("no_open_reaction_window", $"{fn}: no open reaction window for this round");
        var round = s.Rounds.First(r => r.Id == roundId);
        bool IsParticipant(string id) => s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == id);

        if (!IsParticipant(player))
            throw new CommandRefusal("not_round_participant", $"{fn}: caller is not a participant in this round");
        if (held is null)
            throw new CommandRefusal("no_held_card", $"{fn}: caller is not holding a card");
        var card = s.SpellCards.First(c => c.Id == held.CardId);
        if (card.CastingTime != "R")
            throw new CommandRefusal("not_a_reaction_card", $"{fn}: only Reaction cards can be cast into a reaction window");

        var finalTarget = req.TargetPlayerId;
        string? targetTier = null;
        Guid? targetGroup = null;
        switch (card.Target)
        {
            case "CARD":
                if (req.TargetCastId is null) throw Target($"{fn}: this card requires a target cast");
                // #439: a Courage Token spend isn't a card, so it reads as not found.
                var tc = s.SpellCasts.FirstOrDefault(c => c.Id == req.TargetCastId && c.RoundId == roundId && !c.CastInputs.Has("courage_token_cast_id"));
                var tcCard = tc is null ? null : CardOf(s, tc.CardInstanceId);
                if (tc is null || tcCard is null)
                    throw new CommandRefusal("target_cast_not_found", $"{fn}: target cast not found in this round");
                targetTier = tcCard.Tier;
                targetGroup = tc.CardInstanceId;
                finalTarget = null;
                break;
            case "SELF":
                finalTarget = player;
                break;
            case "OPPONENT" or "PLAYER":
                if (finalTarget is null) throw Target($"{fn}: this card requires a target player");
                if (card.Target == "OPPONENT" && finalTarget == player) throw Target($"{fn}: this card cannot target yourself");
                if (!IsParticipant(finalTarget)) throw Target($"{fn}: target is not a participant in this round");
                break;
            case "TABLE":
                finalTarget = null;
                break;
            default:
                throw new CommandRefusal("target_not_castable_as_reaction", $"{fn}: {card.Target} -targeted cards cannot be cast as a reaction yet");
        }

        var writes = new List<Write> { new ReturnCardToDeck(held.InstanceId) };
        var inserted = new List<SpellCastRow>();
        var mint = newId ?? Guid.NewGuid;
        Guid Insert(string? target, string? kind, JsonNode? effectParams, JsonNode? castInputs, string? role,
            Guid? parent = null, Guid? source = null, JsonElement? rawParams = null)
        {
            var row = new SpellCastRow(
                mint(), roundId, player, held.InstanceId, target, false, kind,
                rawParams?.Clone() ?? SpellCasting.Json(effectParams), parent, s.DbNow, window.Id, false, 0,
                role, SpellCasting.Json(castInputs), null, null, null, 0, source);
            inserted.Add(row);
            writes.Add(new InsertSpellCast(row));
            return row.Id;
        }

        Guid? castId;
        switch (card.Name)
        {
            case "Brew-tal Swap":
                // #318: one roll_pair_transform (swap) over caster + target, applied at finalize.
                castId = Insert(finalTarget, "roll_pair_transform", new JsonObject { ["op"] = "swap" },
                    new JsonObject { ["pair"] = new JsonArray(player, finalTarget) }, "TARGET");
                break;
            case "Saucerer's Apprentice" or "Brew-merang":
                castId = Invoke(s, roundId, player, card.Name, req.TargetCastId, dice, Insert);
                break;
            case "Tea-tally Spent":
                castId = TeaTallySpent(s, round.RoomId, player, req.SpendAmount, Insert);
                break;
            default:
                castId = EffectRows(s, roundId, player, card.Id, finalTarget, req.TargetCastId, targetTier, targetGroup, dice, Insert, writes);
                break;
        }

        // _rr_reopen_or_close_reaction_poll, judged with the card spent and the cast in place.
        var after = s with
        {
            DeckInstances = [.. s.DeckInstances.Select(d => d.Id == held.InstanceId ? d with { Location = "in_deck", HeldByPlayer = null } : d)],
            SpellCasts = [.. s.SpellCasts, .. inserted],
        };
        writes.AddRange(ReactionWindows.ReopenOrClosePoll(after, roundId, window.Id));
        writes.AddRange(LayerReadiness.FinishCompelledCast(s, writes, roundId, player, held.InstanceId, dice));
        return new Decision<Guid?>(writes, Changed, castId);
    }

    private delegate Guid Inserter(string? target, string? kind, JsonNode? effectParams, JsonNode? castInputs, string? role,
        Guid? parent = null, Guid? source = null, JsonElement? rawParams = null);

    /// <summary>#316: Saucerer's Apprentice (copy) and Brew-merang (seize) emit one invoking row
    /// with no effect kind; resolve_round Phase 0 derives the real effect.</summary>
    private static Guid Invoke(RoundSnapshot s, Guid roundId, string player, string name, Guid? targetCastId, IDieRoller dice, Inserter insert)
    {
        const string fn = "cast_reaction_spell_card";
        var src = s.SpellCasts.FirstOrDefault(c => c.Id == targetCastId && c.RoundId == roundId);
        var srcCard = src is null ? null : CardOf(s, src.CardInstanceId);
        if (src is null || srcCard is null)
            throw new CommandRefusal("target_cast_not_found", $"{fn}: target cast not found in this round");
        if (InvocationCards.Contains(srcCard.Name))
            throw new CommandRefusal("invalid_invocation", $"{fn}: an invocation card cannot invoke another invocation card");
        if (name == "Brew-merang" && src.CasterId == player)
            throw new CommandRefusal("invalid_invocation", $"{fn}: Brew-merang can only seize another player's cast");

        var inputs = name == "Brew-merang"
            ? new JsonObject { ["seized_cast_id"] = src.Id.ToString() }
            : new JsonObject { ["copied_cast_id"] = src.Id.ToString(), ["copy_inputs"] = CopyInputs(s, roundId, src.CardInstanceId, player, dice) };
        return insert(null, null, new JsonObject(), inputs, "CARD", parent: src.Id);
    }

    /// <summary>_rr_build_copy_inputs: every fresh copy RNG for Saucerer's Apprentice, drawn now and
    /// keyed by the copied row's id, so resolve_round stays pure.</summary>
    internal static JsonObject CopyInputs(RoundSnapshot s, Guid roundId, Guid sourceGroup, string apprentice, IDieRoller dice)
    {
        var byCast = new JsonObject();
        int? apprRoll = s.Rolls.FirstOrDefault(r => r.RoundId == roundId && r.PlayerId == apprentice && r.Layer == 0)?.Value;
        foreach (var row in s.SpellCasts.Where(c => c.CardInstanceId == sourceGroup).OrderBy(c => c.Seq))
        {
            JsonObject? output = null;
            if (row.EffectKind == "contested_negate")
            {
                output = new JsonObject { ["dc_d20"] = dice.Roll(20), ["dc"] = row.CastInputs.Int("dc") ?? 10 };
            }
            else if (row.EffectKind == "dice_modifier")
            {
                var (count, sides) = ParseDice(row.EffectParams.Text("dice")) ?? (1, 6);
                var total = 0;
                for (var i = 0; i < count; i++) total += dice.Roll(sides);
                output = new JsonObject { ["dice_roll"] = total };
            }
            else if (row.EffectKind is { } kind && EagerKinds.Contains(kind) && apprRoll is { } before)
            {
                var order = EagerOrder(kind);
                JsonObject Transform(int after, JsonArray? rolled = null)
                {
                    var t = new JsonObject { ["kind"] = kind, ["order"] = order };
                    if (rolled is not null) t["dice"] = rolled;
                    t["players"] = new JsonArray(new JsonObject { ["player_id"] = apprentice, ["before"] = before, ["after"] = after });
                    return new JsonObject { ["roll_transform"] = t };
                }
                switch (kind)
                {
                    case "advantage" or "disadvantage":
                        var x = dice.Roll(20);
                        output = Transform(kind == "advantage" ? Math.Max(before, x) : Math.Min(before, x), new JsonArray(before, x));
                        break;
                    case "forced_reroll":
                        output = Transform(dice.Roll(20));
                        break;
                    case "roll_flip":
                        output = Transform(21 - before);
                        break;
                    default:
                        // roll_swap: a zero-impact copy; there is no coherent swap on one player.
                        output = Transform(before);
                        break;
                }
            }
            if (output is not null) byCast[row.Id.ToString()] = output;
        }
        return new JsonObject { ["by_cast"] = byCast };
    }

    /// <summary>#342: Tea-tally Spent spends some of the caster's stored modifier for good and adds
    /// the same amount to this round's roll only.</summary>
    private static Guid TeaTallySpent(RoundSnapshot s, Guid roomId, string player, int? amount, Inserter insert)
    {
        const string fn = "cast_reaction_spell_card";
        if (amount is null)
            throw new CommandRefusal("spend_amount_required", $"{fn}: Tea-tally Spent requires a spend amount");
        var mod = s.RoomPlayers.FirstOrDefault(rp => rp.RoomId == roomId && rp.PlayerId == player)?.Modifier ?? 0;
        if (mod <= 0)
            throw new CommandRefusal("no_modifier_to_spend", $"{fn}: caster has no modifier to spend");
        var spend = Math.Min(Math.Max(amount.Value, 0), mod);

        var first = insert(player, "persistent_modifier_spend", new JsonObject { ["delta"] = -spend },
            new JsonObject { ["spend_amount"] = spend }, "CASTER");
        insert(player, "flat_modifier", new JsonObject { ["delta"] = spend },
            new JsonObject { ["spend_amount"] = spend }, "CASTER", source: first);
        return first;
    }

    /// <summary>The generic path: one cast row per spell_card_effects row, in ordinal order, with a
    /// table-wide modifier fanned out over the participants now, a contested negate's d20, and a
    /// redirect's provisional pointer.</summary>
    private static Guid? EffectRows(
        RoundSnapshot s, Guid roundId, string player, Guid cardId, string? finalTarget, Guid? targetCastId,
        string? targetTier, Guid? targetGroup, IDieRoller dice, Inserter insert, List<Write> writes)
    {
        Guid? castId = null;
        foreach (var e in s.SpellCardEffects.Where(x => x.CardId == cardId).OrderBy(x => x.Ordinal))
        {
            var ep = (JsonElement?)e.EffectParams;
            if (e.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS" && TableFanOutKinds.Contains(e.EffectKind))
            {
                // SQL's loop had no order by; participants go in ordinal id order here.
                foreach (var p in s.RoundParticipants.Where(p => p.RoundId == roundId).Select(p => p.PlayerId).Order(StringComparer.Ordinal))
                {
                    if (e.TargetRole == "ALL_OTHER_PLAYERS" && p == player) continue;
                    // #312: a table-wide reaction die rolls now (raw, unsigned).
                    JsonObject? inputs = e.EffectKind == "dice_modifier"
                        ? new JsonObject { ["dice_roll"] = RollDice(ep.Text("dice"), dice) }
                        : null;
                    var id = insert(p, e.EffectKind, null, inputs, e.TargetRole, parent: targetCastId, rawParams: e.EffectParams);
                    castId ??= id;
                }
                continue;
            }

            var rowTarget = e.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS" ? null
                : e.TargetRole == "CASTER" ? player : finalTarget;

            JsonObject? castInputs = null;
            var roll = 0;
            if (e.EffectKind == "contested_negate")
            {
                // effect_params.dc overrides the tier default (Saving Steep 10; Tannin Tantrum omits it).
                var dc = ep.Int("dc") ?? Rules.TierDefaultDc(targetTier ?? "");
                roll = dice.Roll(20);
                castInputs = new JsonObject { ["dc_d20"] = roll, ["dc"] = dc };
                if (roll == 1 && targetGroup is { } victim && ep.Flag("backfire"))
                    castInputs["backfire"] = Backfire(s, victim, dice);
            }
            else if (e.EffectKind == "redirect")
            {
                castInputs = new JsonObject();
            }

            var rowId = insert(rowTarget, e.EffectKind, null, castInputs, e.TargetRole, parent: targetCastId, rawParams: e.EffectParams);
            castId ??= rowId;

            if (e.EffectKind == "contested_negate" && targetCastId is { } negatedId
                && roll >= (castInputs!["dc"]!.GetValue<int>()))
                // A provisional cache for live readers; resolve_round Phase 1 recomputes negation.
                writes.Add(new MarkCastNegated(negatedId));
            else if (e.EffectKind == "redirect" && targetGroup is not null && targetCastId is { } redirectedId)
                // A provisional pointer only; Phase 1 derives the effective target.
                writes.Add(new SetCastRedirectedTo(redirectedId, rowId));
        }
        return castId;
    }

    /// <summary>_rr_record_backfire (#308): on a natural 1, every server-RNG draw resolve_round needs
    /// to re-apply the victim group's rows onto the reactor.</summary>
    internal static JsonObject Backfire(RoundSnapshot s, Guid victimGroup, IDieRoller dice)
    {
        var group = s.SpellCasts.Where(c => c.CardInstanceId == victimGroup).OrderBy(c => c.Seq).ToList();
        var transforms = new JsonArray();
        foreach (var row in group.Where(c => c.EffectKind is { } k && EagerKinds.Contains(k)))
        {
            var extra = row.EffectKind switch
            {
                "advantage" or "disadvantage" => new JsonArray(dice.Roll(20), dice.Roll(20)),
                "forced_reroll" => new JsonArray(dice.Roll(20)),
                _ => new JsonArray(),
            };
            transforms.Add(new JsonObject { ["kind"] = row.EffectKind, ["order"] = EagerOrder(row.EffectKind!), ["extra_dice"] = extra });
        }

        var diceRolls = new JsonObject();
        foreach (var row in group.Where(c => c.EffectKind == "dice_modifier"))
        {
            if (ParseDice(row.EffectParams.Text("dice")) is not var (count, sides)) continue;
            var total = 0;
            for (var i = 0; i < count; i++) total += dice.Roll(sides);
            diceRolls[row.Id.ToString()] = total;
        }
        return new JsonObject { ["transforms"] = transforms, ["dice_rolls"] = diceRolls };
    }

    /// <summary>resolve_card_swap: the caller settles their keep-or-swap decision. With a room, a
    /// swap that leaves nobody with a Reaction Source closes the live round's open window. The
    /// result is the round whose window this closed, or null.</summary>
    public static Decision<Guid?> ResolveCardSwap(
        RoundSnapshot? s, Guid? roundId, bool keepNew, Guid? heldInstanceId, Guid? pendingInstanceId, OpenWindow? window)
    {
        if (pendingInstanceId is not { } pending)
            throw new CommandRefusal("no_pending_swap_decision", "resolve_card_swap: caller has no pending keep-or-swap decision");

        var writes = new List<Write>();
        if (keepNew)
        {
            if (heldInstanceId is { } held) writes.Add(new ReturnCardToDeck(held));
            writes.Add(new HoldPendingCard(pending));
        }
        else
        {
            writes.Add(new ReturnCardToDeck(pending));
        }

        Guid? closed = null;
        if (s is not null && roundId is { } round && window is not null)
        {
            var after = s with
            {
                DeckInstances = [.. s.DeckInstances.Select(d =>
                    d.Id == pending ? (keepNew ? d with { Location = "held" } : d with { Location = "in_deck", HeldByPlayer = null })
                    : keepNew && d.Id == heldInstanceId ? d with { Location = "in_deck", HeldByPlayer = null }
                    : d)],
            };
            if (ReactionWindows.EligibleCount(after, round) == 0)
            {
                writes.Add(new CloseReactionWindow(window.Id));
                closed = round;
            }
        }
        return new Decision<Guid?>(writes, Changed, closed);
    }

    private static SpellCardRow? CardOf(RoundSnapshot s, Guid instanceId) =>
        s.DeckInstances.FirstOrDefault(d => d.Id == instanceId) is { } inst ? s.SpellCards.FirstOrDefault(c => c.Id == inst.CardId) : null;

    private static int EagerOrder(string kind) => kind switch
    {
        "advantage" or "disadvantage" => 1,
        "forced_reroll" => 2,
        "roll_flip" => 3,
        _ => 4,
    };

    private static (int Count, int Sides)? ParseDice(string? spec)
    {
        var m = Regex.Match(spec ?? "", @"^(\d+)d(\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    private static int RollDice(string? spec, IDieRoller dice)
    {
        var (count, sides) = ParseDice(spec) ?? throw new InvalidOperationException($"cast_reaction_spell_card: bad dice spec {spec}");
        var total = 0;
        for (var i = 0; i < count; i++) total += dice.Roll(sides);
        return total;
    }

    private static CommandRefusal Target(string message) => new("invalid_cast_target", message);
}
