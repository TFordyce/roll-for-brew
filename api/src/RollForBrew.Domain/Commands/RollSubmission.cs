using System.Text.Json;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Roll submission (spec #533, slice 3b): what submit_roll, submit_manual_roll, their Test
/// Room <c>_as</c> twins and admin_proxy_roll decide, as writes and events (ADR 0012). Who the
/// roller is, and whether a caller is an admin, are resolved before the call (they read the JWT
/// and <c>players</c>, which the snapshot does not hold), so every method is pure given its
/// snapshot and dice. A roll that completes a Layer is advanced by the caller's next
/// AdvanceRound, as before.
/// </summary>
public static class RollSubmission
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    /// <summary>The server rolls: advantage and disadvantage, a Fixed Roll and the wards against them.</summary>
    public static Decision<int> Auto(RoundSnapshot? s, Guid roundId, string player, IDieRoller dice, bool asAdmin = false)
    {
        var round = Rollable(s, roundId, player, asAdmin);
        var layer = round.CurrentLayer;
        var live = layer == 0 ? ActiveEffects.AsOf(s!, round.RoomId, roundId) : [];
        var casts = s!.SpellCasts.ToDictionary(c => c.Id);
        var mine = layer == 0
            ? s.SpellCasts.Where(c => c.RoundId == roundId && c.TargetPlayerId == player && !c.TargetPending).ToList()
            : [];

        static bool Conditional(SpellCastRow c) => ((JsonElement?)c.EffectParams).Has("condition");
        var plainAdvantage = mine.Where(c => c.EffectKind == EffectKind.Advantage.ToWire() && !Conditional(c)).ToList();
        var plainDisadvantage = mine.Where(c => c.EffectKind == EffectKind.Disadvantage.ToWire()).ToList();
        var hasAdvantage = plainAdvantage.Count > 0;
        var hasDisadvantage = plainDisadvantage.Count > 0;

        JsonElement? condition = null;
        WardHit? advWard = null, disWard = null;
        if (layer == 0)
        {
            // Rest-of-day persistent advantage (Prophe-Tea) is an active-effect projection, not a cast row.
            hasAdvantage |= live.Any(e => e.EffectKind == EffectKind.Advantage.ToWire() && e.TargetPlayerId == player);
            hasDisadvantage |= live.Any(e => e.EffectKind == EffectKind.Disadvantage.ToWire() && e.TargetPlayerId == player);
            condition = mine.Where(c => c.EffectKind == EffectKind.Advantage.ToWire() && Conditional(c))
                .Select(c => ((JsonElement?)c.EffectParams).Get("condition")).FirstOrDefault();

            // A roll-domain ward wards a STATIC advantage / disadvantage off before the roll (#335).
            // A projection-only persistent advantage has no cast row to date the ward against.
            if (hasAdvantage && plainAdvantage.Count > 0)
                advWard = WardRules.FindHit(s, live, casts, roundId, player, "roll", "positive", plainAdvantage.Min(c => c.Seq));
            if (hasDisadvantage && plainDisadvantage.Count > 0)
                disWard = WardRules.FindHit(s, live, casts, roundId, player, "roll", "negative", plainDisadvantage.Min(c => c.Seq));
            if (advWard is not null) hasAdvantage = false;
            if (disWard is not null) hasDisadvantage = false;
        }

        var writes = new List<Write>();
        var first = dice.Roll(20);
        var pin = FixedRoll(s, round, player, first, writes);
        var value = pin ?? first;
        var fixedApplied = pin is not null;

        string? branch = null;
        int condAdv = 15, condDis = 5;
        if (condition is { } cond)
        {
            JsonElement? c = cond;
            condAdv = c.Int("advantage_at_or_above") ?? 15;
            condDis = c.Int("disadvantage_at_or_below") ?? 5;
            branch = first >= condAdv ? "advantage" : first <= condDis ? "disadvantage" : "none";
        }

        var effAdvantage = hasAdvantage || branch == "advantage";
        var effDisadvantage = hasDisadvantage || branch == "disadvantage";
        var cancelled = effAdvantage && effDisadvantage;

        int? second = null, discarded = null;
        if (!fixedApplied && effAdvantage != effDisadvantage)
        {
            second = dice.Roll(20);
            discarded = effAdvantage ? Math.Min(value, second.Value) : Math.Max(value, second.Value);
            value = effAdvantage ? Math.Max(value, second.Value) : Math.Min(value, second.Value);
        }

        writes.Add(new InsertRoll(roundId, player, layer, value, "in_app", Modifier(s, round, player), discarded));

        var warded = advWard is not null || disWard is not null;
        if (!fixedApplied && (effAdvantage || effDisadvantage || condition is not null || warded))
        {
            IReadOnlyList<int> dieValues = cancelled || second is null ? [first] : [first, second.Value];
            foreach (var c in mine.Where(c => c.EffectKind is "advantage" or "disadvantage" && !Conditional(c)))
            {
                var kind = EffectKinds.Parse(c.EffectKind!);
                var wardHit = kind == EffectKind.Advantage ? advWard : disWard;
                var entry = wardHit is { } w
                    ? new RollTransformPlayer(player, first, first, Warded: true, WouldBeAfter: first, WardCastId: w.CastId.ToString(), WardCardName: w.CardName)
                    : new RollTransformPlayer(player, first, value);
                writes.Add(Transform(c.Id, kind, entry, cancelled, dieValues));
            }

            if (condition is not null)
                foreach (var c in mine.Where(c => c.EffectKind == EffectKind.Advantage.ToWire() && Conditional(c)))
                    writes.Add(Transform(c.Id, EffectKind.Advantage,
                        new RollTransformPlayer(player, first, value), cancelled, dieValues,
                        new RollTransformCondition(first, branch, condAdv, condDis)));
        }

        return new Decision<int>(writes, Changed, value);
    }

    /// <summary>The roller reads the number off a physical die. The result is what it counts as after a Fixed Roll.</summary>
    public static Decision<int> Manual(RoundSnapshot? s, Guid roundId, string player, int value, bool asAdmin = false)
    {
        CheckValue(value);
        var round = Rollable(s, roundId, player, asAdmin);
        var writes = new List<Write>();
        value = FixedRoll(s!, round, player, value, writes) ?? value;
        writes.Add(new InsertRoll(roundId, player, round.CurrentLayer, value, "manual", Modifier(s!, round, player)));
        return new Decision<int>(writes, Changed, value);
    }

    /// <summary>What a Fixed Roll (Steady Hand, Sleeping Camomile) pins a first roll to, or null when there is none
    /// or a ward blocks it. Either way the outcome is recorded on the cast.</summary>
    private static int? FixedRoll(RoundSnapshot s, RoundRow round, string player, int rolled, List<Write> writes)
    {
        if (round.CurrentLayer > 0) return null;
        var casts = s.SpellCasts
            .Where(c => c.RoundId == round.Id && c.TargetPlayerId == player && !c.TargetPending
                && c.EffectKind == EffectKind.FixedRoll.ToWire() && !c.Negated)
            .OrderBy(c => c.Seq).ToList();
        if (casts.FirstOrDefault() is not { } first || ((JsonElement?)first.EffectParams).Int("value") is not { } pinned) return null;

        var polarity = pinned > rolled ? "positive" : pinned < rolled ? "negative" : "neutral";
        var ward = WardRules.FindHit(s, round.Id, player, "roll", polarity, first.Seq);
        var entry = ward is { } w
            ? new RollTransformPlayer(player, rolled, rolled, Warded: true, WouldBeAfter: pinned, WardCastId: w.CastId.ToString(), WardCardName: w.CardName)
            : new RollTransformPlayer(player, rolled, pinned);
        foreach (var c in casts) writes.Add(Transform(c.Id, EffectKind.FixedRoll, entry));
        return ward is null ? pinned : null;
    }

    /// <summary>An admin enters the number a player at the table read out, folding them into a
    /// live round (#273). Eligible in the declaration window, or closed with nobody rolled yet.</summary>
    public static Decision<bool> Proxy(RoundSnapshot? s, Guid roundId, string player, int value)
    {
        CheckValue(value);
        var round = Find(s, roundId);
        if (round.Status is not ("open" or "closed") || s!.Rolls.Any(r => r.RoundId == roundId))
            throw Refusals.RoundClosedForProxyRoll.Exception("admin_proxy_roll: round is no longer open for a proxy roll");
        // Nobody rolls during the Compelled Cast step (Brewmageddon, #440), a Proxy Roll included.
        if (round.Status == "closed"
            && LayerReadiness.Of(s, roundId, round.CurrentLayer).Holds.Any(h => h.Kind == LayerHoldKind.CompelledCast))
            throw Refusals.RollingHeldForCompelledCasts.Exception("admin_proxy_roll: rolling is held until every compelled cast is in");

        // The target needs no prior login: this creates their seat and declaration if missing.
        List<Write> writes =
        [
            new EnsureRoomPlayer(round.RoomId, player),
            new InsertRoundParticipant(roundId, player),
            new InsertRoll(roundId, player, round.CurrentLayer, value, "manual", Modifier(s, round, player), EnteredByAdmin: true),
        ];
        if (value is 1 or 20)
            writes.AddRange(DrawLanding.RecordCritDraw(s, roundId, player, value == 1 ? "nat1" : "nat20").Writes);
        return new Decision<bool>(writes, Changed, true);
    }

    private static void CheckValue(int value)
    {
        if (value is < 1 or > 20)
            throw Refusals.RollValueOutOfRange.Exception("a roll must be between 1 and 20");
    }

    private static RoundRow Find(RoundSnapshot? s, Guid roundId) =>
        s?.Rounds.FirstOrDefault(r => r.Id == roundId) ?? throw Refusals.RoundNotFound.Exception("round not found");

    /// <summary>The checks every roll shares. A Test Room puppet ("_as") also needs a test room.</summary>
    private static RoundRow Rollable(RoundSnapshot? s, Guid roundId, string player, bool asAdmin)
    {
        var round = Find(s, roundId);
        if (asAdmin && !s!.Rooms.Any(r => r.Id == round.RoomId && r.IsTest))
            throw Refusals.RoundNotInTestRoom.Exception("the round is not in the Test Room");
        if (round.Status != "closed")
            throw Refusals.RoundNotOpenForRolling.Exception("round is not closed for rolling");
        // A second roll in the same Layer is the same stale click as a roll out of turn.
        if (s!.Rolls.Any(r => r.RoundId == roundId && r.Layer == round.CurrentLayer && r.PlayerId == player)
            || !LayerReadiness.Of(s, roundId, round.CurrentLayer).MayRoll(player))
            throw Refusals.NotExpectedRoller.Exception("player is not expected to roll in the current layer");
        return round;
    }

    /// <summary>A roll-off compares bare d20s (ADR 0014), so only a first roll carries a modifier.</summary>
    private static int Modifier(RoundSnapshot s, RoundRow round, string player) =>
        round.CurrentLayer > 0 ? 0 : s.RoomPlayers.FirstOrDefault(p => p.RoomId == round.RoomId && p.PlayerId == player)?.Modifier ?? 0;

    private static SetCastRollTransform Transform(
        Guid castId, EffectKind kind, RollTransformPlayer player, bool? cancelled = null,
        IReadOnlyList<int>? dice = null, RollTransformCondition? condition = null) =>
        new(castId, DomainJson.ToJson(new RollTransformPayload(
            kind.ToWire(), kind.RollTransformOrder(), [player], Cancelled: cancelled, Condition: condition, Dice: dice)));
}
