using System.Text.Json;
using System.Text.RegularExpressions;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// record_active_effect_if_persistent and _fan_out_table_placeholder_casts, ported at #672. Both
/// run inside a command's decision, after the writes it has made so far: SQL ran them after those
/// rows were in, so they judge the snapshot with <paramref name="prior"/> writes in place (cast rows
/// get the next <c>seq</c> values in write order, as the identity column gives them).
/// </summary>
public static class ActiveEffectPersistence
{
    private static readonly HashSet<string> PersistKinds = ["advantage", "disadvantage", "brewer_immunity", "draw_redirect", "courage_token"];

    /// <summary>record_active_effect_if_persistent: the active-effect row a cast row leaves behind, or null.
    /// A card with no duration leaves none, except a ward (unbounded) and a <c>persist = true</c> effect of
    /// the kinds above. An incoming ward is suppressed by an earlier ward on the same target in this room
    /// whose domain and polarity sets both overlap it (spec section 7).</summary>
    public static InsertActiveEffect? Record(
        RoundSnapshot s, IEnumerable<Write> prior, Guid roomId, string casterId, string targetPlayerId,
        Guid cardId, string? effectKind, JsonElement? effectParams, Guid sourceCastId)
    {
        var duration = s.SpellCards.FirstOrDefault(c => c.Id == cardId)?.DurationRounds;
        if (duration is null && effectKind != "ward"
            && !(effectKind is not null && PersistKinds.Contains(effectKind) && effectParams.Flag("persist")))
            return null;

        if (effectKind == "ward")
        {
            var pending = Pending.Of(s, prior);
            var source = pending.Cast(sourceCastId);
            var newRound = source?.RoundId;

            IEnumerable<ActiveEffectRow> candidates = [.. s.ActiveEffects.Where(e => e.RoomId == roomId), .. pending.Effects];
            // Carried Effects (#475): a duration ward cast in an earlier room still stands on this target.
            if (newRound is { } nr && s.Rounds.Any(r => r.Id == nr))
                candidates = candidates.Concat(ActiveEffects.AsOf(pending.Snapshot, roomId, nr));

            var blocked = candidates.Any(e =>
                e.TargetPlayerId == targetPlayerId && e.EffectKind == "ward"
                && WardWardsWard(e.EffectParams, effectParams)
                && (pending.Cast(e.SourceCastId) is not { } wc
                    || source is null
                    || wc.RoundId != newRound
                    || wc.Seq < source.Seq));
            if (blocked) return null;
        }

        return new InsertActiveEffect(
            roomId, targetPlayerId, casterId, sourceCastId, cardId, effectKind!,
            effectParams is { } ep ? ep.GetRawText() : "null", duration, effectParams.Flag("undispellable"));
    }

    /// <summary>_rr_ward_wards_ward: the earlier ward's domain and polarity sets each share a value with the later one's.</summary>
    public static bool WardWardsWard(JsonElement? earlier, JsonElement? later) =>
        earlier.Get("domain").Items().Any(d => d.ValueKind == JsonValueKind.String && Contains(later.Get("domain"), d.GetString()!))
        && earlier.Get("polarity").Items().Any(p => p.ValueKind == JsonValueKind.String && Contains(later.Get("polarity"), p.GetString()!));

    /// <summary>jsonb's <c>?</c>: a string element of an array, a key of an object, or the string itself.</summary>
    private static bool Contains(JsonElement? j, string value) => j is { } e && e.ValueKind switch
    {
        JsonValueKind.Object => e.TryGetProperty(value, out _),
        _ => ((JsonElement?)e).ContainsString(value),
    };

    /// <summary>_fan_out_table_placeholder_casts: each TABLE or ALL_OTHER_PLAYERS placeholder of the round
    /// (of one card instance, when given) becomes one targeted row per round participant (all but the caster
    /// for ALL_OTHER_PLAYERS), each recorded as persistent when it is. A <c>dice_modifier</c> row rolls its
    /// dice now. The placeholder itself stays as it is, as in SQL. SQL took placeholders and participants in
    /// no stated order; this takes them by <c>seq</c> and by ordinal player id.</summary>
    public static IReadOnlyList<Write> FanOut(
        RoundSnapshot s, IEnumerable<Write> prior, Guid roundId, Guid? instance, IDieRoller dice, Func<Guid>? newId = null)
    {
        newId ??= Guid.NewGuid;
        var priorList = prior.ToList();
        var pending = Pending.Of(s, priorList);
        var round = s.Rounds.First(r => r.Id == roundId);
        var participants = s.RoundParticipants.Where(p => p.RoundId == roundId)
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal).ToList();

        var writes = new List<Write>();
        var placeholders = pending.Casts
            .Where(c => c.RoundId == roundId && c.TargetPending && c.TargetPlayerId is null
                && c.TargetRole is ("TABLE" or "ALL_OTHER_PLAYERS")
                && (instance is null || c.CardInstanceId == instance))
            .OrderBy(c => c.Seq).ToList();
        foreach (var ph in placeholders)
        {
            var cardId = s.DeckInstances.FirstOrDefault(i => i.Id == ph.CardInstanceId)?.CardId ?? Guid.Empty;
            foreach (var player in participants)
            {
                if (ph.TargetRole == "ALL_OTHER_PLAYERS" && player == ph.CasterId) continue;
                JsonElement? inputs = ph.EffectKind == "dice_modifier"
                    ? SpellCasting.Json(new System.Text.Json.Nodes.JsonObject { ["dice_roll"] = RollDice(ph.EffectParams.Text("dice"), dice) })
                    : null;
                writes.Add(new InsertSpellCast(new SpellCastRow(
                    newId(), roundId, ph.CasterId, ph.CardInstanceId, player, false, ph.EffectKind, ph.EffectParams,
                    null, s.DbNow, null, false, 0, ph.TargetRole, inputs, null, null, null, 0, null)));
                if (Record(s, [.. priorList, .. writes], round.RoomId, ph.CasterId, player, cardId, ph.EffectKind, ph.EffectParams, ph.Id) is { } effect)
                    writes.Add(effect);
            }
        }
        return writes;
    }

    private static int RollDice(string? spec, IDieRoller dice)
    {
        var m = Regex.Match(spec ?? "", @"^(\d+)d(\d+)$");
        if (!m.Success) throw new InvalidOperationException($"_fan_out_table_placeholder_casts: bad dice spec {spec}");
        var (count, sides) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        var total = 0;
        for (var i = 0; i < count; i++) total += dice.Roll(sides);
        return total;
    }

    /// <summary>The snapshot with a decision's earlier cast and active-effect inserts in place.</summary>
    internal sealed class Pending
    {
        public required RoundSnapshot Snapshot { get; init; }
        public required List<SpellCastRow> Casts { get; init; }
        public required List<ActiveEffectRow> Effects { get; init; }

        public SpellCastRow? Cast(Guid id) => Casts.FirstOrDefault(c => c.Id == id);

        public static Pending Of(RoundSnapshot s, IEnumerable<Write> writes)
        {
            var seq = s.SpellCasts.Select(c => c.Seq).DefaultIfEmpty(0).Max();
            var casts = s.SpellCasts.ToList();
            var effects = new List<ActiveEffectRow>();
            foreach (var w in writes)
            {
                switch (w)
                {
                    case InsertSpellCast c:
                        casts.Add(c.Row with { Seq = ++seq });
                        break;
                    case InsertActiveEffect e:
                        effects.Add(new ActiveEffectRow(
                            Guid.NewGuid(), e.RoomId, e.TargetPlayerId, e.CasterId, e.SourceCastId, e.CardId, e.EffectKind,
                            JsonDocument.Parse(e.EffectParamsJson).RootElement.Clone(), e.RoundsRemaining, s.DbNow, e.IsUndispellable, null));
                        break;
                }
            }
            return new Pending
            {
                Snapshot = s with { SpellCasts = casts, ActiveEffects = [.. s.ActiveEffects, .. effects] },
                Casts = casts,
                Effects = effects,
            };
        }
    }
}
