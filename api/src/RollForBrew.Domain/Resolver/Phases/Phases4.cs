using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver.Phases;

/// <summary>Every change to a modifier that counts this round, in the order the cards were played (#725): a set
/// replaces what came before it, and nothing that comes after.</summary>
internal sealed class Phase4aModifiers : EvalPhase
{
    public override string Id => "4a";

    /// <summary><paramref name="PlayedAt"/> is null for what was already in force when the round started.</summary>
    private sealed record Change(long? PlayedAt, DateTimeOffset Ts, Action Apply);

    public override void Run(EvalContext ctx)
    {
        foreach (var rp in ctx.S.RoomPlayers.Where(rp => rp.RoomId == ctx.RoomId)) ctx.Modifiers[rp.PlayerId] = rp.Modifier;
        foreach (var r in ctx.Rollers) ctx.Modifiers[r.PlayerId] = r.SnapshotModifier;

        // Each player's steps are reported together, in roller order.
        var steps = ctx.Rollers.ToDictionary(r => r.PlayerId, _ => new List<Action>());
        var changes = new List<Change>();
        changes.AddRange(CardModifiers(ctx, steps));
        changes.AddRange(LastingModifiers(ctx, steps));
        changes.AddRange(Backfires(ctx, steps));
        changes.AddRange(Transfers(ctx, steps));
        changes.AddRange(HighestModifierPicks(ctx));
        foreach (var change in changes.OrderBy(c => c.PlayedAt is null ? 0 : 1).ThenBy(c => c.PlayedAt ?? 0).ThenBy(c => c.Ts)) change.Apply();

        foreach (var roller in ctx.Rollers)
        {
            foreach (var step in steps[roller.PlayerId]) step();
            roller.ComposedModifier = ctx.Modifiers[roller.PlayerId];
        }
    }

    private static IEnumerable<Change> CardModifiers(EvalContext ctx, Dictionary<string, List<Action>> steps)
    {
        foreach (var c in ctx.Casts.Where(c => !c.TargetPending && !c.Negated && EffectKinds.IsModifier(c.EffectKind)))
        {
            if (ctx.CardOfCast(c) is not { DurationRounds: null } card) continue;
            var target = ctx.RedirectMap.TryGetValue(c.Id, out var redirected) ? redirected : c.TargetPlayerId;
            var dice = c.CastInputs.Has("dice_roll") ? c.CastInputs.Dec("dice_roll") ?? 0 : 0;
            var playedAt = PlayedAt(ctx, c);
            yield return new Change(playedAt, c.CastAt, () => Apply(ctx, steps,
                Effect(playedAt, c.EffectKind!, c.EffectParams, dice, target, c.Id, null, card.Name, c.CasterId) with
                {
                    CourageToken = c.IsCourageSpend,
                }));
        }

        // A table card played before the round closed has no row per player yet.
        foreach (var c in ctx.Casts.Where(c => c.TargetPending && !c.Negated && EffectKinds.IsModifier(c.EffectKind)
                     && c.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS"))
        {
            if (ctx.CardOfCast(c) is not { } card || ctx.Casts.Any(r => !r.TargetPending && PlaceholderOf(ctx, r)?.Id == c.Id)) continue;
            foreach (var p in ctx.S.RoundParticipants.Where(p => p.RoundId == ctx.RoundId && (c.TargetRole == "TABLE" || p.PlayerId != c.CasterId)))
                yield return new Change(c.Seq, c.CastAt, () => Apply(ctx, steps,
                    Effect(c.Seq, c.EffectKind!, c.EffectParams, 0, p.PlayerId, c.Id, null, card.Name, c.CasterId)));
        }
    }

    private static IEnumerable<Change> LastingModifiers(EvalContext ctx, Dictionary<string, List<Action>> steps)
    {
        foreach (var e in ctx.LiveEffects.Where(e => EffectKinds.IsModifier(e.EffectKind)))
        {
            if (ctx.Card(e.CardId) is not { } card) continue;
            var playedAt = SourcePlayedAt(ctx, e.SourceCastId);
            yield return new Change(playedAt, e.CreatedAt, () => Apply(ctx, steps,
                Effect(playedAt, e.EffectKind, e.EffectParams, 0, e.TargetPlayerId, null, e.Id, card.Name, e.CasterId)));
        }
    }

    private static IEnumerable<Change> Backfires(EvalContext ctx, Dictionary<string, List<Action>> steps)
    {
        if (!ctx.HasCounters) yield break;
        foreach (var bf in ctx.ClrRows.Where(r => r.CounterBackfired))
        {
            var counter = ctx.AllCasts[bf.CounterCastId];
            if (ctx.CardOfCast(counter) is not { } card) continue;
            var diceRolls = counter.CastInputs.Read<BackfirePayload>("backfire")?.DiceRolls;
            foreach (var pr in ctx.AllCasts.Values
                         .Where(p => p.CardInstanceId == bf.VictimGroup && EffectKinds.IsModifier(p.EffectKind) && !p.IsCourageSpend)
                         .OrderBy(p => p.Seq))
            {
                var dice = diceRolls is not null && diceRolls.TryGetValue(pr.Id.ToString(), out var rolled) ? rolled : 0;
                yield return new Change(bf.CounterSeq, counter.CastAt, () => Apply(ctx, steps,
                    Effect(bf.CounterSeq, pr.EffectKind!, pr.EffectParams, dice, bf.CounterCaster, counter.Id, null, card.Name, counter.CasterId) with
                    {
                        Backfire = true,
                    }));
            }
        }
    }

    /// <summary>Rest-of-day changes count in the round they're played too. A swap exchanges what the two players have by then.</summary>
    private static IEnumerable<Change> Transfers(EvalContext ctx, Dictionary<string, List<Action>> steps)
    {
        var transfers = ctx.Casts.Where(c => c.EffectKind == EffectKind.PersistentModifierTransfer.ToWire() && !c.Negated
            && c.TargetPlayerId is not null && c.EffectParams.Has("delta") && c.Generation == ctx.Gen).ToList();
        foreach (var c in transfers)
        {
            if (ctx.CardOfCast(c) is not { } card) continue;
            var isTick = c.CastInputs.Flag("bitter_leech_tick");
            if (!isTick && transfers.Any(first => first.Id == c.SourceCastId)) continue; // The other half of a swap.
            var playedAt = isTick ? SourcePlayedAt(ctx, c.SourceCastId!.Value) : PlayedAt(ctx, c);
            var other = isTick ? null : transfers.FirstOrDefault(x => x.SourceCastId == c.Id);

            yield return new Change(playedAt, c.CastAt, () =>
            {
                if (other is null)
                {
                    Apply(ctx, steps, new ModEffect(playedAt, c.EffectKind!, c.Id, null, card.Name, c.CasterId, c.TargetPlayerId!,
                        Flat: c.EffectParams.Dec("delta") ?? 0));
                    return;
                }
                if (!ctx.Modifiers.TryGetValue(c.TargetPlayerId!, out var mine) || !ctx.Modifiers.TryGetValue(other.TargetPlayerId!, out var theirs)) return;
                // Protection was settled when the swap was played.
                Move(ctx, steps, new ModEffect(playedAt, c.EffectKind!, c.Id, null, card.Name, c.CasterId, c.TargetPlayerId!), theirs);
                Move(ctx, steps, new ModEffect(playedAt, c.EffectKind!, other.Id, null, card.Name, c.CasterId, other.TargetPlayerId!), mine);
            });
        }
    }

    /// <summary>Drip Tray goes by the modifiers players have when it's played.</summary>
    private static IEnumerable<Change> HighestModifierPicks(EvalContext ctx) =>
        ctx.Casts.Where(c => c.EffectKind == EffectKind.TeaMakerOverride.ToWire() && c.EffectParams.Text("mode") == "highest_modifier")
            .Select(c => new Change(PlayedAt(ctx, c), c.CastAt, () => ctx.ModifiersWhenPlayed[c.Id] = new Dictionary<string, decimal>(ctx.Modifiers)));

    private static ModEffect Effect(
        long? playedAt, string kind, JsonElement? ep, decimal dice, string? target, Guid? castId, Guid? effectId, string cardName, string caster) =>
        new(playedAt, kind, castId, effectId, cardName, caster, target ?? "",
            Flat: kind switch { "flat_modifier" => ep.Dec("delta") ?? 0, "dice_modifier" => dice * (ep.Dec("sign") ?? 1), _ => null },
            Mult: kind == "modifier_multiplier" ? ep.Dec("multiplier") ?? 1 : null,
            Set: kind == "set_modifier" ? ep.Dec("value") ?? 0 : null);

    private static void Apply(EvalContext ctx, Dictionary<string, List<Action>> steps, ModEffect el)
    {
        if (!ctx.Modifiers.TryGetValue(el.TargetPlayer, out var before)) return;
        var after = el.Set ?? (el.Mult is { } m ? before * m : before + (el.Flat ?? 0));
        var ward = Rules.WardHit(ctx, el.TargetPlayer, "modifier", Rules.Polarity(before, after), el.PlayedAt);
        if (ward is null)
        {
            Move(ctx, steps, el, after);
            return;
        }

        if (!steps.TryGetValue(el.TargetPlayer, out var mine)) return;
        var extras = new List<(string, object?)>
        {
            ("blocked_cast_id", el.CastId), ("ward_cast_id", ward.CastId), ("ward_card_name", ward.CardName),
            ("target", el.TargetPlayer), ("would_be_before", before), ("would_be_after", after), ("outcome", "blocked"),
        };
        if (el.Backfire) extras.Add(("backfire", true));
        mine.Add(() => ctx.Emit("warded", Source(el), el.TargetPlayer, TraceValue.Modifier(before), TraceValue.Modifier(after), [.. extras]));
    }

    private static void Move(EvalContext ctx, Dictionary<string, List<Action>> steps, ModEffect el, decimal after)
    {
        var before = ctx.Modifiers[el.TargetPlayer];
        ctx.Modifiers[el.TargetPlayer] = after;
        if (!steps.TryGetValue(el.TargetPlayer, out var mine)) return;
        // The rest-of-day step reports a swap that changes nothing.
        if (before == after && EffectKinds.IsPersistentTransfer(el.Kind)) return;
        (string, object?)[] extras = el.Backfire ? [("backfire", true)] : el.CourageToken ? [("courage_token", true)] : [];
        mine.Add(() => ctx.Emit(el.Kind, Source(el), el.TargetPlayer, TraceValue.Modifier(before), TraceValue.Modifier(after), extras));
    }

    private static SourceCast Source(ModEffect el) => new(el.CastId, el.ActiveEffectId, el.CardName, el.CasterPlayerId);

    /// <summary>When the card behind a cast row was played. A table card's rows are only written once the round
    /// closes, and a copy's once it resolves.</summary>
    private static long PlayedAt(EvalContext ctx, WorkingCast c) =>
        c.CastInputs.Flag("is_copy") && c.SourceCastId is { } copier && ctx.AllCasts.TryGetValue(copier, out var invocation) ? invocation.Seq
        : PlaceholderOf(ctx, c)?.Seq ?? c.Seq;

    private static SpellCastRow? PlaceholderOf(EvalContext ctx, WorkingCast c) =>
        ctx.S.SpellCasts.Where(p => p.RoundId == ctx.RoundId && p.TargetPending && p.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS"
                && p.CardInstanceId == c.CardInstanceId && p.CasterId == c.CasterId && p.EffectKind == c.EffectKind && p.Seq < c.Seq)
            .MaxBy(p => p.Seq);

    private static long? SourcePlayedAt(EvalContext ctx, Guid sourceCastId) =>
        ctx.AllCasts.TryGetValue(sourceCastId, out var src) && src.RoundId == ctx.RoundId ? PlayedAt(ctx, src) : null;
}

internal sealed class Phase4cLowestGainsHighest : EvalPhase
{
    public override string Id => "4c";
    public override void Run(EvalContext ctx)
    {
        if (ctx.Rollers.Count == 0) return;
        var cast = ctx.Casts
            .Where(c => c.EffectKind == EffectKind.LowestGainsHighestModifier.ToWire() && !c.Negated && c.ReactionWindowId is not null
                && ctx.CardOfCast(c) is not null)
            .OrderBy(c => c.Seq)
            .FirstOrDefault();
        if (cast is null) return;
        var card = ctx.CardOfCast(cast)!;

        var lowestRoll = ctx.Rollers.Min(r => r.Roll);
        var order = ctx.Rollers
            .OrderByDescending(r => r.Roll)
            .ThenBy(r => r.PlayerId, StringComparer.Ordinal)
            .ToList();
        var plainHigh = order[0];
        var high = order.FirstOrDefault(r => !ctx.SkipMap.ContainsKey(r.PlayerId)) ?? plainHigh;
        var highComposed = high.ComposedModifier;

        if (plainHigh != high && ctx.SkipMap.ContainsKey(plainHigh.PlayerId))
            Rules.EmitTargetingSkip(ctx, plainHigh.PlayerId);

        var natural = ctx.Rollers
            .Where(r => r.Roll == lowestRoll)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal)
            .Select(r => r.PlayerId)
            .ToList();

        List<string> beneficiaries;
        if (ctx.SkipMap.Count == 0 || !natural.Any(ctx.SkipMap.ContainsKey))
        {
            beneficiaries = natural;
        }
        else
        {
            beneficiaries = ctx.Rollers
                .Where(r => !ctx.SkipMap.ContainsKey(r.PlayerId))
                .OrderBy(r => r.Roll)
                .ThenBy(r => r.PlayerId, StringComparer.Ordinal)
                .Select(r => r.PlayerId)
                .Take(natural.Count)
                .ToList();
            if (beneficiaries.Count == 0) beneficiaries = natural;
        }

        foreach (var pid in natural)
            if (ctx.SkipMap.ContainsKey(pid) && !beneficiaries.Contains(pid))
                Rules.EmitTargetingSkip(ctx, pid);

        foreach (var pid in beneficiaries)
        {
            var roller = ctx.FindRoller(pid)!;
            var src = new SourceCast(cast.Id, null, card.Name, cast.CasterId);
            var hit = Rules.WardHit(ctx, pid, "modifier", "positive", cast.Seq);
            if (hit is not null)
            {
                ctx.Emit("warded", src, pid, TraceValue.Modifier(roller.ComposedModifier), TraceValue.Modifier(roller.ComposedModifier),
                    ("blocked_cast_id", cast.Id), ("ward_cast_id", hit.CastId), ("ward_card_name", hit.CardName),
                    ("target", pid), ("would_be_before", roller.ComposedModifier), ("would_be_after", highComposed), ("outcome", "blocked"));
                continue;
            }

            var before = roller.ComposedModifier;
            roller.ComposedModifier = highComposed;
            ctx.Emit("lowest_gains_highest_modifier", src, pid, TraceValue.Modifier(before), TraceValue.Modifier(highComposed));
        }
    }
}

internal sealed class Phase4bPreBitterLeech : EvalPhase
{
    public override string Id => "4b-pre";

    public override void Run(EvalContext ctx)
    {
        foreach (var e in ctx.LiveEffects
                     .Where(e => e.EffectKind == EffectKind.PersistentModifierTransfer.ToWire() && ((JsonElement?)e.EffectParams).Has("per_round_delta"))
                     .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id, DomainJson.UuidOrder))
        {
            if (!ctx.AllCasts.TryGetValue(e.SourceCastId, out var src)) continue;
            if (ctx.AllCasts.Values.Any(t => t.RoundId == ctx.RoundId && t.SourceCastId == e.SourceCastId
                    && t.CastInputs.Flag("bitter_leech_tick") && t.Generation == ctx.Gen))
                continue;

            var delta = ((JsonElement?)e.EffectParams).Dec("per_round_delta") ?? 1;
            var victim = e.TargetPlayerId;
            ctx.AddCast(seq => Tick(ctx, seq, src, e, victim, -delta));
            if (ctx.S.RoundParticipants.Any(p => p.RoundId == ctx.RoundId && p.PlayerId == e.CasterId))
                ctx.AddCast(seq => Tick(ctx, seq, src, e, e.CasterId, delta));
        }

        foreach (var g in ctx.AllCasts.Values
                     .Where(t => t.RoundId == ctx.RoundId && t.CastInputs.Flag("bitter_leech_tick")
                         && (((JsonElement?)t.EffectParams).Dec("delta") ?? 0) < 0 && t.Generation == ctx.Gen)
                     .GroupBy(t => (t.SourceCastId!.Value, t.TargetPlayerId!))
                     .OrderBy(g => g.Key.Item1, DomainJson.UuidOrder).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
        {
            var victim = g.Key.Item2;
            var ward = Rules.WardHit(ctx, victim, "modifier", "negative", null);
            if (ward is null)
            {
                BlockGain(ctx, g.Key.Item1);
                continue;
            }

            foreach (var t in ctx.AllCasts.Values.Where(t => t.RoundId == ctx.RoundId && t.SourceCastId == g.Key.Item1
                         && t.CastInputs.Flag("bitter_leech_tick") && t.Generation == ctx.Gen))
                t.Negated = true;

            var before = RoundQueries.BaseModifier(ctx.S, ctx.RoomId, victim) + RoundQueries.SpellModifierDelta(ctx.S, ctx.RoomId, victim, ctx.RoundId);
            ctx.Emit("warded", new SourceCast(null, null, "Bitter Leech", null), victim,
                TraceValue.Modifier(before), TraceValue.Modifier(before),
                ("blocked_cast_id", null), ("ward_cast_id", ward.CastId), ("ward_card_name", ward.CardName),
                ("target", victim), ("would_be_before", before), ("would_be_after", before - 1), ("outcome", "blocked"));
        }
    }

    /// <summary>A caster whose own modifier can't change still drains the target, but gains nothing.</summary>
    private static void BlockGain(EvalContext ctx, Guid sourceCastId)
    {
        foreach (var t in ctx.AllCasts.Values.Where(t => t.RoundId == ctx.RoundId && t.SourceCastId == sourceCastId
                     && t.CastInputs.Flag("bitter_leech_tick") && t.Generation == ctx.Gen && !t.Negated
                     && (t.EffectParams.Dec("delta") ?? 0) > 0).ToList())
        {
            if (Rules.WardHit(ctx, t.TargetPlayerId!, "modifier", "positive", null) is not { } ward) continue;
            t.Negated = true;
            var before = RoundQueries.BaseModifier(ctx.S, ctx.RoomId, t.TargetPlayerId!) + RoundQueries.SpellModifierDelta(ctx.S, ctx.RoomId, t.TargetPlayerId!, ctx.RoundId);
            ctx.Emit("warded", new SourceCast(null, null, "Bitter Leech", null), t.TargetPlayerId,
                TraceValue.Modifier(before), TraceValue.Modifier(before),
                ("blocked_cast_id", null), ("ward_cast_id", ward.CastId), ("ward_card_name", ward.CardName),
                ("target", t.TargetPlayerId), ("would_be_before", before), ("would_be_after", before + 1), ("outcome", "blocked"));
        }
    }

    private static WorkingCast Tick(EvalContext ctx, long seq, WorkingCast src, ActiveEffectRow e, string target, decimal delta) => new()
    {
        // Round-scoped like rfb-dice-tick: an unscoped salt collides across the
        // rounds a persistent effect lives through.
        Id = Ids.Deterministic($"rfb-bitter-leech-tick:{ctx.RoundId}:{e.SourceCastId}:{target}:{ctx.Gen}"),
        RoundId = ctx.RoundId, CasterId = e.CasterId, CardInstanceId = src.CardInstanceId, TargetPlayerId = target,
        EffectKind = EffectKind.PersistentModifierTransfer.ToWire(),
        EffectParams = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["delta"] = delta }),
        CastAt = ctx.S.DbNow, Seq = seq,
        CastInputs = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["bitter_leech_tick"] = true }),
        SourceCastId = e.SourceCastId, Generation = ctx.Gen, Synthesized = true,
    };
}

internal sealed class Phase4bPersistentModifiers : EvalPhase
{
    public override string Id => "4b";
    public override void Run(EvalContext ctx)
    {
        var targets = ctx.Casts
            .Where(c => EffectKinds.IsPersistentTransfer(c.EffectKind) && c.TargetPlayerId is not null)
            .Select(c => c.TargetPlayerId!)
            .Distinct()
            .OrderBy(t => t, StringComparer.Ordinal);

        foreach (var pid in targets)
        {
            var running = RoundQueries.BaseModifier(ctx.S, ctx.RoomId, pid) + RoundQueries.SpellModifierDelta(ctx.S, ctx.RoomId, pid, ctx.RoundId);
            foreach (var c in ctx.Casts.Where(c => c.TargetPlayerId == pid && EffectKinds.IsPersistentTransfer(c.EffectKind)
                         && !c.Negated && ((JsonElement?)c.EffectParams).Has("delta") && c.Generation == ctx.Gen))
            {
                if (ctx.CardOfCast(c) is not { } card) continue;
                var delta = ((JsonElement?)c.EffectParams).Dec("delta") ?? 0;
                var before = running;
                running += delta;
                ctx.Emit(c.EffectKind!, new SourceCast(c.Id, null, card.Name, c.CasterId), pid,
                    TraceValue.Modifier(before), TraceValue.Modifier(running),
                    ("delta", delta), ("rest_of_day", true));
            }
            ctx.RoomPlayerModifierWrites[pid] = (int)Math.Round(running, MidpointRounding.AwayFromZero);
        }
    }
}
