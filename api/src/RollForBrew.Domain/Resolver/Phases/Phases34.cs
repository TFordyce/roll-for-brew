using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;

namespace RollForBrew.Domain.Resolver.Phases;

internal sealed class Phase3PreDiceTick : EvalPhase
{
    public override string Id => "3-pre";
    public override void Run(EvalContext ctx)
    {
        foreach (var e in ctx.LiveEffects.Where(e => e.EffectKind == EffectKind.PerRoundDiceTick.ToWire())
                     .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id, DomainJson.UuidOrder))
        {
            if (!ctx.HasRoller(e.TargetPlayerId)) continue;
            if (!ctx.AllCasts.TryGetValue(e.SourceCastId, out var src)) continue;
            var ep = (JsonElement?)e.EffectParams;
            var die = ep.Int("die") ?? 4;
            var sign = ep.Int("sign") ?? -1;

            // Already rolled if a card's roll-off came first.
            var earlier = ctx.AllCasts.Values.FirstOrDefault(t => t.RoundId == ctx.RoundId && t.SourceCastId == e.SourceCastId
                && t.CastInputs.Flag("dice_tick") && t.Generation == ctx.Gen);
            // A preview never rolls: the step reads as pending and the die moves nothing.
            int? rolled = earlier is not null ? earlier.EffectParams.Int("rolled") : ctx.IsPreview ? null : ctx.Dice.Roll(die);
            var ward = Rules.WardHit(ctx, e.TargetPlayerId, "roll", "negative", null);
            var victim = e.TargetPlayerId;

            var transform = new RollTransformPayload(
                EffectKind.PerRoundDiceTick.ToWire(),
                EffectKind.PerRoundDiceTick.RollTransformOrder(),
                [new RollTransformPlayer(victim, null, null, Warded: ward is not null)],
                Die: die, Sign: sign, Rolled: rolled);
            var inputs = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["dice_tick"] = true,
                ["roll_transform"] = DomainJson.ToElement(transform),
            });
            if (earlier is null) ctx.AddCast(seq => new WorkingCast
            {
                // Round-scoped: a persistent effect living into a later round
                // re-derives this salt there, and replay_generation is 0 in both —
                // an unscoped id collides with the earlier round's persisted tick
                // on spell_casts_pkey (the 2026-10-22 22:29Z 500).
                Id = Ids.Deterministic($"rfb-dice-tick:{ctx.RoundId}:{e.SourceCastId}:{ctx.Gen}"),
                RoundId = ctx.RoundId, CasterId = e.CasterId, CardInstanceId = src.CardInstanceId, TargetPlayerId = victim,
                EffectKind = EffectKind.PerRoundDiceTick.ToWire(),
                EffectParams = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["die"] = die, ["sign"] = sign, ["rolled"] = rolled }),
                CastAt = ctx.S.DbNow, Seq = seq, CastInputs = inputs, SourceCastId = e.SourceCastId, Generation = ctx.Gen,
                Negated = ward is not null, Synthesized = true,
            });

            if (ward is null) continue;
            decimal? roll = ctx.S.Rolls.FirstOrDefault(r => r.RoundId == ctx.RoundId && r.Layer == 0 && r.PlayerId == victim)?.Value;
            ctx.Emit("warded", new SourceCast(null, null, "Calami-Tea", e.CasterId), victim, TraceValue.Roll(roll), TraceValue.Roll(roll),
                ("blocked_cast_id", null), ("ward_cast_id", ward.CastId), ("ward_card_name", ward.CardName),
                ("target", victim), ("would_be_before", roll), ("would_be_after", rolled is null ? 1 : roll is null ? null : Math.Max(1, roll.Value + sign * rolled.Value)),
                ("outcome", "blocked"));
        }
    }
}

internal sealed class Phase3RollInputs : EvalPhase
{
    public override string Id => "3";

    private sealed record Row(
        WorkingCast Cast, string CardName, RollTransformPayload Transform, RollTransformPlayer Player);

    public override void Run(EvalContext ctx)
    {
        foreach (var roller in ctx.Rollers)
        {
            var pid = roller.PlayerId;
            decimal? running = null;

            if (!ctx.Casts.Any(c => c.TargetPlayerId == pid && !c.TargetPending && c.EffectKind is "advantage" or "disadvantage"))
            {
                foreach (var e in ctx.LiveEffects.Where(e => e.EffectKind is "advantage" or "disadvantage" && e.TargetPlayerId == pid)
                             .OrderBy(e => e.CreatedAt))
                {
                    if (ctx.Card(e.CardId) is not { } pcard) continue;
                    var l0 = ctx.S.Rolls.FirstOrDefault(r => r.RoundId == ctx.RoundId && r.Layer == 0 && r.PlayerId == pid);
                    var first = RowsFor(ctx, pid).FirstOrDefault();
                    decimal? kept = first?.Player.Before is { } fb ? Math.Round(fb, MidpointRounding.AwayFromZero) : l0?.Value;
                    decimal? pAfter = kept, pBefore;
                    if (l0?.DiscardedValue is not { } disc) pBefore = pAfter;
                    else pBefore = e.EffectKind == EffectKind.Advantage.ToWire() ? Math.Min(kept ?? 0, disc) : Math.Max(kept ?? 0, disc);
                    running = pAfter;
                    ctx.Emit(e.EffectKind, new SourceCast(null, e.Id, pcard.Name, e.CasterId), pid, TraceValue.Roll(pBefore), TraceValue.Roll(pAfter));
                }
            }

            var rows = RowsFor(ctx, pid).ToList();
            foreach (var row in rows.Where(r => r.Cast.EffectKind != EffectKind.PerRoundDiceTick.ToWire() && !IsOwnDieCopy(r)))
            {
                var rt = row.Transform;
                var p = row.Player;
                decimal? before, after;
                if (p.Warded == true)
                {
                    before = running ?? p.Before;
                    ctx.Emit("warded", Src(row.Cast, row.CardName), pid, TraceValue.Roll(before), TraceValue.Roll(before),
                        [("blocked_cast_id", row.Cast.Id), ("ward_cast_id", p.WardCastId), ("ward_card_name", p.WardCardName),
                        ("target", pid), ("would_be_before", before), ("would_be_after", p.WouldBeAfter ?? before), ("outcome", "blocked"),
                        .. SwapRolloffExtras(ctx, row)]);
                    continue;
                }
                if (row.Cast.Negated) { running ??= p.Before; continue; }

                before = running ?? p.Before;
                after = p.After;
                running = after;
                var kind = row.Cast.EffectKind!;
                if (rt.Condition is not null)
                    kind = rt.Condition.Branch switch { "advantage" => "advantage", "disadvantage" => "disadvantage", _ => "conditional_advantage" };
                var extras = rt.Op is not null ? new (string, object?)[] { ("op", rt.Op) }
                    : rt.Condition is not null ? [("condition", DomainJson.ToElement(rt.Condition))]
                    : SwapRolloffExtras(ctx, row);
                ctx.Emit(kind, Src(row.Cast, row.CardName), pid, TraceValue.Roll(before), TraceValue.Roll(after), extras);
            }

            // A copy resolves right after everything it could have copied, on the die its player has by then.
            foreach (var row in rows.Where(r => IsOwnDieCopy(r) && !r.Cast.Negated).OrderBy(r => r.Cast.Seq))
            {
                var before = running ?? roller.Roll;
                var kind = row.Cast.EffectKind!;
                running = kind is "fixed_roll" or "forced_reroll" ? row.Player.After : OnOwnDie(kind, before, [.. (row.Transform.Dice ?? []).Skip(1)]);
                ctx.Emit(kind, Src(row.Cast, row.CardName), pid, TraceValue.Roll(before), TraceValue.Roll(running));
            }

            if (ctx.HasCounters)
            {
                foreach (var bf in ctx.ClrRows.Where(r => r.CounterBackfired && r.CounterCaster == pid).OrderBy(r => r.CounterSeq))
                {
                    var counter = ctx.AllCasts[bf.CounterCastId];
                    if (ctx.CardOfCast(counter) is not { } card) continue;
                    var backfire = counter.CastInputs.Read<BackfirePayload>("backfire");
                    if (backfire?.Transforms is null) continue;
                    foreach (var t in backfire.Transforms.OrderBy(t => t.Order))
                    {
                        var before = running ?? roller.Roll;
                        var after = OnOwnDie(t.Kind, before, t.ExtraDice ?? []);
                        running = after;
                        ctx.Emit(t.Kind ?? "unknown", new SourceCast(counter.Id, null, card.Name, counter.CasterId), pid,
                            TraceValue.Roll(before), TraceValue.Roll(after), ("backfire", true));
                    }
                }
            }

            // Calami-Tea's d4 comes off the die the player ends up with (#724).
            foreach (var row in rows.Where(r => r.Cast.EffectKind == EffectKind.PerRoundDiceTick.ToWire() && !r.Cast.Negated))
            {
                var before = running ?? roller.Roll;
                var sign = (decimal)(row.Transform.Sign ?? -1);
                var after = Math.Max(1, before + sign * (row.Transform.Rolled ?? 0));
                running = after;
                if (after < before) roller.DiceReduced = true;
                ctx.Emit("dice_tick", Src(row.Cast, row.CardName), pid, TraceValue.Roll(before), TraceValue.Roll(after),
                    ("die", row.Transform.Die), ("rolled", (decimal?)row.Transform.Rolled), ("sign", sign));
            }

            if (running is { } r) roller.Roll = (int)Math.Round(r, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>A copied dice card that only touches the copier's own die. Its dice were rolled when the copy was played.</summary>
    private static bool IsOwnDieCopy(Row row) =>
        row.Cast.CastInputs.Flag("is_copy") && row.Cast.EffectKind != EffectKind.RollPairTransform.ToWire();

    private static decimal OnOwnDie(string? kind, decimal before, IReadOnlyList<int> dice) => kind switch
    {
        "disadvantage" when dice.Count > 0 => Math.Min(before, dice.Min()),
        "advantage" when dice.Count > 0 => Math.Max(before, dice.Max()),
        "forced_reroll" when dice.Count > 0 => dice[0],
        "roll_flip" => 21 - before,
        _ => before,
    };

    /// <summary>The Swap Roll-offs (#707) that picked this player.</summary>
    private static (string, object?)[] SwapRolloffExtras(EvalContext ctx, Row row)
    {
        if (row.Cast.EffectKind != EffectKind.RollSwap.ToWire()) return [];
        // A swap records the highest roller first.
        var end = row.Transform.Players?.FirstOrDefault() == row.Player ? SwapEnd.High : SwapEnd.Low;
        var held = SwapRolloffs.Of(ctx.S, ctx.RoundId).Where(r => r.End == end)
            .Select(r => new SwapRolloffTrace(r.End, r.Layer, Rules.RolloffRolls(ctx, r.Layer)))
            .ToList();
        return held.Count == 0 ? [] : [(SwapRolloffs.InputsKey, DomainJson.ToElement(held))];
    }

    private static IEnumerable<Row> RowsFor(EvalContext ctx, string pid)
    {
        var rows = new List<Row>();
        foreach (var c in ctx.Casts)
        {
            if (!EffectKinds.IsRollTransform(c.EffectKind)) continue;
            if (c.CastInputs.Read<RollTransformPayload>("roll_transform") is not { } rt) continue;
            if (ctx.CardOfCast(c) is not { } card) continue;
            foreach (var p in rt.Players ?? [])
            {
                if (p.PlayerId != pid) continue;
                rows.Add(new Row(c, card.Name, rt, p));
            }
        }
        return rows.OrderBy(r => r.Transform.Order).ThenBy(r => r.Cast.Seq);
    }
}
