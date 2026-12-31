using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;

namespace RollForBrew.Domain.Resolver.Phases;

internal abstract class EvalPhase
{
    public abstract string Id { get; }
    public abstract void Run(EvalContext ctx);

    protected static SourceCast Src(WorkingCast c, string? cardName) => new(c.Id, null, cardName, c.CasterId);
}

internal sealed class LoadRollersPhase : EvalPhase
{
    public override string Id => "load-rollers";
    public override void Run(EvalContext ctx)
    {
        foreach (var r in ctx.S.Rolls.Where(r => r.RoundId == ctx.RoundId && r.Layer == 0).OrderBy(r => r.PlayerId, StringComparer.Ordinal))
            ctx.AddRoller(new RollerState(r.PlayerId, r.Value, r.ModifierSnapshot));
    }
}

internal sealed class RollFrozenPhase : EvalPhase
{
    public override string Id => "roll-frozen";
    public override void Run(EvalContext ctx)
    {
        if (ctx.Gen <= 0 || ctx.Round.ReplayFrozenRollers.Count == 0) return;
        foreach (var r in ctx.Rollers)
        {
            if (!ctx.Round.ReplayFrozenRollers.Contains(r.PlayerId)) continue;
            ctx.Emit("roll_frozen", SourceCast.None, r.PlayerId, TraceValue.Roll(r.Roll), TraceValue.Roll(r.Roll));
        }
    }
}

internal sealed class RollExemptionPhase : EvalPhase
{
    public override string Id => "roll-exemption";
    public override void Run(EvalContext ctx)
    {
        foreach (var ex in ctx.GetRollExemptions().OrderBy(e => e.PlayerId, StringComparer.Ordinal))
            ctx.Emit("roll_exemption", new SourceCast(ex.CastId, null, ex.CardName, ex.PlayerId), ex.PlayerId,
                TraceValue.Status("rolls"), TraceValue.Status("skipped"));
    }
}

internal sealed class Phase0aMaterialiseCopies : EvalPhase
{
    public override string Id => "0a";
    public override void Run(EvalContext ctx)
    {
        ctx.HasInvocations = ctx.Casts.Any(c => c.EffectKind is null && (c.CastInputs.Has("copied_cast_id") || c.CastInputs.Has("seized_cast_id")));
        if (!ctx.HasInvocations) return;

        foreach (var inv in ctx.GetInvocationResolution())
        {
            if (inv.Kind != "copy" || inv.Negated || inv.SourceBroken || inv.WardCastId is not null) continue;
            if (ctx.Casts.Any(c => c.SourceCastId == inv.CastId && c.CastInputs.Has("is_copy") && c.Generation == ctx.Gen)) continue;

            var invCast = ctx.AllCasts[inv.CastId];
            var byCast = invCast.CastInputs.Read<CopyInputsPayload>("copy_inputs")?.ByCast;

            foreach (var src in ctx.Casts.Where(c => c.CardInstanceId == inv.SourceGroup && !c.IsCourageSpend).OrderBy(c => c.Seq).ToList())
            {
                var counterLike = EffectKinds.IsCounter(src.EffectKind);
                CopyCastInput? rowCp = byCast is not null && byCast.TryGetValue(src.Id.ToString(), out var found) ? found : null;
                var ci = new Dictionary<string, object?> { ["is_copy"] = true, ["copy_of_cast_id"] = src.Id };
                if (src.EffectKind == EffectKind.ContestedNegate.ToWire() && rowCp?.DcD20 is not null)
                {
                    ci["dc_d20"] = rowCp.DcD20;
                    ci["dc"] = rowCp.Dc;
                }
                else if (src.EffectKind == EffectKind.DiceModifier.ToWire() && rowCp?.DiceRoll is not null)
                {
                    ci["dice_roll"] = rowCp.DiceRoll;
                }
                else if (EffectKinds.IsEagerShim(src.EffectKind) && rowCp?.RollTransform is not null)
                {
                    ci["roll_transform"] = DomainJson.ToElement(rowCp.RollTransform);
                }

                ctx.AddCast(seq => new WorkingCast
                {
                    Id = DeterministicId(inv.CastId, src.Id, ctx.Gen), RoundId = ctx.RoundId, CasterId = inv.Caster,
                    CardInstanceId = invCast.CardInstanceId, TargetPlayerId = counterLike ? null : inv.Caster,
                    TargetPending = false, EffectKind = src.EffectKind, EffectParams = src.EffectParams,
                    ParentCastId = counterLike ? src.ParentCastId : null, CastAt = ctx.S.DbNow,
                    ReactionWindowId = src.ReactionWindowId, Seq = seq, TargetRole = counterLike ? "CARD" : "CASTER",
                    CastInputs = JsonSerializer.SerializeToElement(ci), SourceCastId = inv.CastId, Generation = ctx.Gen,
                    Synthesized = true,
                });
            }
        }
    }

    private static Guid DeterministicId(Guid invocation, Guid source, int gen) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"rfb-copy:{invocation}:{source}:{gen}")));
}

internal sealed class Phase1CastLogResolution : EvalPhase
{
    public override string Id => "1";
    public override void Run(EvalContext ctx)
    {
        ctx.HasCounters = ctx.Casts.Any(c => EffectKinds.IsCounter(c.EffectKind));
        if (ctx.HasCounters)
        {
            ctx.NegatedGroups.Clear();
            ctx.RedirectMap.Clear();
            ctx.ClrRows = ctx.GetCastLogResolution();

            foreach (var r in ctx.ClrRows)
            {
                if (r.CounterKind == EffectKind.ContestedNegate.ToWire() && r.CounterSucceeded && !r.CounterNegated) ctx.NegatedGroups.Add(r.VictimGroup);
                if (r.RedirectTo is not null) ctx.RedirectMap[r.VictimCastId] = r.RedirectTo;
            }

            foreach (var c in ctx.Casts.Where(c => !c.IsCourageSpend))
                c.Negated = RoundQueries.IsNegated(c.Id, c.CardInstanceId, c.Negated, ctx.NegatedGroups, ctx.ClrRows);
            foreach (var c in ctx.Casts) c.RedirectedToCastId = null;
            foreach (var r in ctx.ClrRows.Where(r => r.RedirectTo is not null))
                if (!ctx.NegatedGroups.Contains(r.VictimGroup) && ctx.AllCasts.TryGetValue(r.VictimCastId, out var v))
                    v.RedirectedToCastId = r.CounterCastId;

            foreach (var r in ctx.ClrRows.OrderBy(r => r.CounterSeq))
            {
                var counter = ctx.AllCasts[r.CounterCastId];
                if (ctx.CardOfCast(counter) is not { } card) continue;
                var source = new SourceCast(r.CounterCastId, null, card.Name, r.CounterCaster);
                if (r.CounterKind == EffectKind.ContestedNegate.ToWire())
                {
                    ctx.Emit("contested_negate", source, r.VictimOrigTarget, TraceValue.Status("cast"),
                        TraceValue.Status(r.CounterNegated ? "countered" : r.CounterBackfired ? "backfired" : r.CounterSucceeded ? "negated target" : "no effect"),
                        ("dc_d20", r.CounterDcD20), ("dc", r.CounterDc),
                        ("outcome", r.CounterBackfired ? "backfired" : !r.CounterNegated && r.CounterSucceeded ? "applied" : "no-op"));
                }
                else
                {
                    ctx.Emit("redirect", source, r.RedirectTo, TraceValue.Target(r.VictimOrigTarget),
                        TraceValue.Target(r.CounterNegated ? r.VictimOrigTarget : r.RedirectTo));
                }
            }

            foreach (var g in ctx.Casts.Where(c => ctx.NegatedGroups.Contains(c.CardInstanceId) && !c.IsCourageSpend)
                         .GroupBy(c => c.CardInstanceId).OrderBy(g => g.Key, DomainJson.UuidOrder))
            {
                var first = g.OrderBy(c => c.Seq).First();
                if (ctx.CardOfCast(first) is not { } card) continue;
                ctx.Emit(first.EffectKind ?? "unknown", new SourceCast(null, null, card.Name, first.CasterId), first.TargetPlayerId,
                    TraceValue.Status("negated"), TraceValue.Status("negated"), ("negated", true));
            }
        }

        foreach (var sp in ctx.Casts.Where(c => c.IsCourageSpend))
            if (sp.CastInputs.GuidOf("courage_token_cast_id") is { } gid && ctx.AllCasts.TryGetValue(gid, out var gift))
                sp.Negated = gift.Negated;
    }
}

internal sealed class WardBlockedPrepass : EvalPhase
{
    public override string Id => "1-ward-blocked-prepass";
    public override void Run(EvalContext ctx)
    {
        var groups = ctx.Casts.Where(c => c.CastInputs.Has("ward_blocked_by")).Select(c => c.CardInstanceId).ToHashSet();
        foreach (var c in ctx.Casts.Where(c => groups.Contains(c.CardInstanceId) && !c.IsCourageSpend)) c.Negated = true;

        foreach (var sc in ctx.Casts.Where(c => c.CastInputs.Has("ward_blocked_by") && c.CastInputs.Has("ward_target")).OrderBy(c => c.Seq))
        {
            if (ctx.CardOfCast(sc) is not { } card) continue;
            if (sc.CastInputs.Read<WardBlockMarker>() is not { } marker) continue;
            ctx.Emit("warded", Src(sc, card.Name), marker.WardTarget,
                TraceValue.Modifier(marker.WouldBeBefore), TraceValue.Modifier(marker.WouldBeBefore),
                ("blocked_cast_id", sc.Id), ("ward_cast_id", marker.WardBlockedBy.ToString()),
                ("ward_card_name", marker.WardCardName), ("target", marker.WardTarget),
                ("would_be_before", marker.WouldBeBefore), ("would_be_after", marker.WouldBeAfter), ("outcome", "blocked"));
        }
    }
}

internal sealed class BrewmageddonPrepass : EvalPhase
{
    public override string Id => "1-brewmageddon-prepass";
    public override void Run(EvalContext ctx)
    {
        foreach (var c in ctx.Casts.Where(c => (c.EffectKind == EffectKind.CompelCast.ToWire() && !c.Negated) || c.EffectKind == EffectKind.Forfeit.ToWire()).OrderBy(c => c.Seq))
        {
            if (ctx.CardOfCast(c) is not { } card) continue;
            var source = Src(c, card.Name);
            if (c.EffectKind == EffectKind.CompelCast.ToWire())
            {
                var compelled = c.CastInputs.Read<List<CompelledEntry>>("compelled") ?? [];
                var ids = compelled.OrderBy(h => h.PlayerId, StringComparer.Ordinal).Select(h => (object?)h.PlayerId).ToList();
                ctx.Emit("compel_cast", source, null, TraceValue.Status("cast"), TraceValue.Status("compelled"),
                    ("compelled_player_ids", ids), ("outcome", compelled.Count > 0 ? "applied" : "no-op"));
            }
            else
            {
                ctx.Emit("forfeit", source, c.CasterId, TraceValue.Status("held"), TraceValue.Status("forfeited"),
                    ("compelled_by", c.CastInputs.Get("compelled_by")), ("reason", c.CastInputs.Get("reason")), ("outcome", "no-op"));
            }
        }
    }
}

internal sealed class Phase0bInvocationOutcomes : EvalPhase
{
    public override string Id => "0b";
    public override void Run(EvalContext ctx)
    {
        if (!ctx.HasInvocations) return;
        foreach (var inv in ctx.GetInvocationResolution())
        {
            var invSource = new SourceCast(inv.CastId, null, inv.Kind == "seize" ? "Brew-merang" : "Saucerer's Apprentice", inv.Caster);

            if (inv.WardCastId is not null)
            {
                ClearCaches(ctx, inv);
                var t = inv.SourceCaster ?? inv.Caster;
                ctx.Emit("warded", invSource, t, TraceValue.Status("cast"), TraceValue.Status("blocked"),
                    ("blocked_cast_id", inv.CastId), ("ward_cast_id", inv.WardCastId), ("ward_card_name", inv.WardCardName),
                    ("target", t), ("invocation_kind", inv.Kind), ("outcome", "blocked"));
                continue;
            }

            if (inv.Negated || inv.SourceBroken)
            {
                ClearCaches(ctx, inv);
                ctx.Emit(inv.Kind, invSource, inv.SourceCaster ?? inv.Caster, TraceValue.Status("cast"), TraceValue.Status("no effect"),
                    ("invocation_kind", inv.Kind), ("outcome", "no-op"), ("reason", inv.Negated ? "countered" : "source broken"));
                continue;
            }

            if (inv.Kind == "copy")
            {
                ctx.AllCasts[inv.CastId].CopiedCastId = inv.SourceParentCastId;
                ctx.Emit("copy", invSource, inv.Caster, TraceValue.Status("cast"), TraceValue.Status("copied"),
                    ("copied_cast_id", inv.SourceParentCastId), ("landed_on", inv.Caster), ("outcome", "applied"));
                continue;
            }

            var group = ctx.Casts.Where(c => c.CardInstanceId == inv.SourceGroup && !c.IsCourageSpend).ToList();
            if (!ctx.Casts.Any(c => c.CardInstanceId == inv.SourceGroup && c.SeizedByCastId == inv.CastId))
            {
                var ranked = group
                    .GroupBy(c => (c.EffectKind, Params: c.EffectParams.Canon()))
                    .SelectMany(g => g.OrderBy(c => c.Seq).Select((c, i) => (Cast: c, Rn: i + 1)))
                    .ToList();
                foreach (var (c, rn) in ranked)
                {
                    var keep = rn == 1 && c.EffectKind is not null && !EffectKinds.IsEagerShim(c.EffectKind);
                    if (keep) { c.TargetPlayerId = inv.SourceCaster; c.TargetRole = "CASTER"; }
                    c.TargetPending = false;
                    if (!keep) c.Negated = true;
                    c.SeizedByCastId = inv.CastId;
                    if (keep) c.SeizedKept = true;
                }
            }
            foreach (var c in ctx.Casts.Where(c => c.SeizedByCastId == inv.CastId && !c.SeizedKept)) c.Negated = true;

            ctx.Emit("seize", invSource, inv.SourceCaster, TraceValue.Status("cast"), TraceValue.Status("seized"),
                ("seized_by_cast_id", inv.CastId), ("source_caster", inv.SourceCaster), ("outcome", "applied"));
        }
    }

    private static void ClearCaches(EvalContext ctx, Invocation inv)
    {
        foreach (var c in ctx.Casts.Where(c => c.SeizedByCastId == inv.CastId || c.Id == inv.CastId))
        { c.SeizedByCastId = null; c.CopiedCastId = null; }
    }
}

internal sealed class Phase2WardProjection : EvalPhase
{
    public override string Id => "2";
    public override void Run(EvalContext ctx)
    {
        ctx.RefreshLiveEffects();
        ctx.WardEffects.Clear();
        ctx.WardEffects.AddRange(ctx.LiveEffects.Where(e => e.EffectKind == EffectKind.Ward.ToWire()));
    }
}
