using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RollForBrew.Domain.Commands;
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

            var rows = Rules.DistinctRows(ctx.Casts.Where(c => c.CardInstanceId == inv.SourceGroup));
            if (rows.Count > 0 && CardCapabilities.NeedsSomeoneElse(ctx.CardOfCast(rows[0])?.Name) && CopyBetweenPlayers(ctx, inv, invCast, rows)) continue;

            foreach (var src in rows)
            {
                var counterLike = EffectKinds.IsCounter(src.EffectKind);
                CopyCastInput? rowCp = byCast is not null && byCast.TryGetValue(src.Id.ToString(), out var found) ? found : null;
                var ci = new Dictionary<string, object?>();
                if (src.EffectKind == EffectKind.ContestedNegate.ToWire() && rowCp?.DcD20 is not null)
                {
                    ci["dc_d20"] = rowCp.DcD20;
                    ci["dc"] = rowCp.Dc;
                }
                else if (src.EffectKind == EffectKind.DiceModifier.ToWire() && rowCp?.DiceRoll is not null)
                {
                    ci["dice_roll"] = rowCp.DiceRoll;
                }
                else if (EffectKinds.IsRollTransform(src.EffectKind) && rowCp?.RollTransform is not null)
                {
                    ci["roll_transform"] = DomainJson.ToElement(rowCp.RollTransform);
                }

                // A mark is only worth having on someone else, so the copy goes on the same player.
                var target = counterLike || src.EffectParams.Has("picker") ? null
                    : src.EffectKind == EffectKind.DrawRedirect.ToWire() ? Partner(inv, rows)
                    : inv.Caster;
                Add(ctx, inv, invCast, src, target, src.EffectParams, ci, counterLike ? "CARD" : "CASTER", counterLike ? src.ParentCastId : null);
            }
        }
    }

    /// <summary>Copies a card that acts between two players: the copier takes the caster's place, against the same target.
    /// It goes by the table as it stood when the copy was played. False when an ordinary copy does the job.</summary>
    private static bool CopyBetweenPlayers(EvalContext ctx, Invocation inv, WorkingCast invCast, List<WorkingCast> rows)
    {
        var partner = Partner(inv, rows);
        var first = rows[0];
        void Emit(WorkingCast src, string target, JsonElement? effect, Dictionary<string, object?>? inputs = null) =>
            Add(ctx, inv, invCast, src, target, effect, inputs ?? [], target == inv.Caster ? "CASTER" : "TARGET", null);

        switch (ctx.CardOfCast(first)?.Name)
        {
            case CardCapabilities.BrewtalSwap or CardCapabilities.SteamingMugBond or CardCapabilities.TeaForTwo or CardCapabilities.StirThePot:
                Emit(first, partner, first.EffectParams, new() { ["pair"] = new[] { inv.Caster, partner } });
                return true;
            case CardCapabilities.BitterLeech:
                Emit(first, partner, first.EffectParams);
                return true;
            case CardCapabilities.TeaLeaf or CardCapabilities.Spillage when rows.Count == 2:
            {
                var now = (int)RoundModifiers.When(ctx.S, invCast.ToRow()).GetValueOrDefault(partner);
                var isTeaLeaf = first.EffectKind == EffectKind.SetModifier.ToWire();
                var steal = isTeaLeaf ? now : (int)Math.Floor(now / 2.0);
                Emit(first, partner, isTeaLeaf ? first.EffectParams : DomainJson.ToElement(new DeltaModifierParams(-steal)));
                Emit(rows[1], inv.Caster, DomainJson.ToElement(new DeltaModifierParams(steal)));
                return true;
            }
            case CardCapabilities.ChaingeOfHeart:
            {
                var (mine, theirs) = (RoundModifiers.ForTheDayWhen(ctx.S, invCast.ToRow(), inv.Caster), RoundModifiers.ForTheDayWhen(ctx.S, invCast.ToRow(), partner));
                bool Blocked(string player, int before, int after) =>
                    WardRules.FindHit(ctx.S, ctx.RoundId, player, "modifier", Rules.Polarity(before, after), inv.Seq) is not null;
                if (Blocked(inv.Caster, mine, theirs) || Blocked(partner, theirs, mine)) return true;
                Emit(first, inv.Caster, DomainJson.ToElement(new DeltaModifierParams(theirs - mine)));
                Emit(first, partner, DomainJson.ToElement(new DeltaModifierParams(mine - theirs)));
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>Who a copy of a card between two players is played on: the card's target, or its caster if that's the copier.</summary>
    private static string Partner(Invocation inv, List<WorkingCast> rows)
    {
        var aimed = rows.SelectMany(r => r.CastInputs.Read<PairTransformInputs>()?.Pair is { } pair ? pair.Reverse() : [r.TargetPlayerId])
            .FirstOrDefault(p => p is not null && p != inv.Caster && p != inv.SourceCaster);
        return aimed ?? inv.SourceCaster!;
    }

    private static void Add(
        EvalContext ctx, Invocation inv, WorkingCast invCast, WorkingCast src, string? target, JsonElement? effect,
        Dictionary<string, object?> inputs, string role, Guid? parent)
    {
        inputs["is_copy"] = true;
        inputs["copy_of_cast_id"] = src.Id;
        ctx.AddCast(seq => new WorkingCast
        {
            // One source row can be copied onto two players.
            Id = target == inv.Caster || target is null ? DeterministicId(inv.CastId, src.Id, ctx.Gen) : Ids.Deterministic($"rfb-copy:{inv.CastId}:{src.Id}:{target}:{ctx.Gen}"),
            RoundId = ctx.RoundId, CasterId = inv.Caster, CardInstanceId = invCast.CardInstanceId, TargetPlayerId = target,
            TargetPending = false, EffectKind = src.EffectKind, EffectParams = effect,
            ParentCastId = parent, CastAt = ctx.S.DbNow, ReactionWindowId = src.ReactionWindowId ?? invCast.ReactionWindowId, Seq = seq, TargetRole = role,
            CastInputs = JsonSerializer.SerializeToElement(inputs), SourceCastId = inv.CastId, Generation = ctx.Gen,
            Synthesized = true,
        });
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
                if (r.RedirectTo is null) continue;
                foreach (var row in Rules.TurnedBackRows(ctx, r)) ctx.RedirectMap[row.Id] = r.RedirectTo;
            }

            foreach (var c in ctx.Casts.Where(c => !c.IsCourageSpend))
                c.Negated = RoundQueries.IsNegated(c.Id, c.CardInstanceId, c.Negated, ctx.NegatedGroups, ctx.ClrRows);
            foreach (var r in ctx.ClrRows.Where(r => r.RedirectTo is not null))
                foreach (var c in ctx.Casts.Where(c => c.CardInstanceId == r.VictimGroup && !c.IsCourageSpend))
                    // Stir the Pot is on two players, so its caster takes the place of the one who turned it back.
                    if (ctx.CardOfCast(c)?.Name is { } name && CardCapabilities.NeedsSomeoneElse(name) && !CardCapabilities.IsStirThePot(name)) c.Negated = true;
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

            var group = ctx.Casts.Where(c => c.CardInstanceId == inv.SourceGroup && !c.IsCourageSpend)
                .OrderBy(c => c.TargetPending ? 1 : 0).ThenBy(c => c.Seq).ToList();
            if (!ctx.Casts.Any(c => c.CardInstanceId == inv.SourceGroup && c.SeizedByCastId == inv.CastId))
            {
                var ranked = group
                    .GroupBy(c => (c.EffectKind, Params: c.EffectParams.Canon()))
                    .SelectMany(g => g.Select((c, i) => (Cast: c, Rn: i + 1)))
                    .ToList();
                foreach (var (c, rn) in ranked)
                {
                    var keep = rn == 1 && !c.Negated && c.EffectKind is not null && c.EffectKind != EffectKind.RollSwap.ToWire()
                        && !CardCapabilities.NeedsSomeoneElse(ctx.CardOfCast(c)?.Name);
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
