using System.Text.Json;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// The eager roll-input shim (ADR 0005): forced rerolls, then flip, then swap, then chosen
/// pair, each recording its before and after on the cast. Ported from apply_forced_reroll,
/// apply_roll_flip, apply_roll_swap and apply_roll_pair_transform. Runs before
/// <see cref="Evaluator"/>, which only reads transforms already recorded. It stops
/// at a swap that needs a Swap Roll-off (#707), and runs again from there once that is rolled.
/// </summary>
internal sealed class RollShim
{
    private readonly RoundSnapshot _s;
    private readonly Guid _roundId;
    private readonly int _layer;
    private readonly Dictionary<string, int> _rolls;
    private readonly List<Write> _writes = [];
    private readonly List<SpellCastRow> _windowCasts;
    private readonly IReadOnlyList<ActiveEffectRow> _liveEffects;
    private readonly IReadOnlyDictionary<Guid, SpellCastRow> _casts;

    private RollShim(RoundSnapshot s, RoundRow round, int layer)
    {
        _s = s;
        _roundId = round.Id;
        _layer = layer;
        _rolls = s.Rolls.Where(r => r.RoundId == round.Id && r.Layer == layer).ToDictionary(r => r.PlayerId, r => r.Value);
        var windows = s.Windows.Where(w => w.RoundId == round.Id && w.Layer == layer).Select(w => w.Id).ToHashSet();
        _windowCasts = [.. s.SpellCasts.Where(c => c.ReactionWindowId is { } id && windows.Contains(id) && !c.Negated)];
        _liveEffects = ActiveEffects.AsOf(s, round.RoomId, round.Id);
        _casts = s.SpellCasts.ToDictionary(c => c.Id);
    }

    /// <summary><paramref name="RolloffPlayerIds"/> is null when every transform is applied.</summary>
    public sealed record Result(RoundSnapshot Snapshot, IReadOnlyList<Write> Writes, IReadOnlyList<string>? RolloffPlayerIds = null);

    public static Result Apply(RoundSnapshot s, RoundRow round, int layer, IDieRoller dice)
    {
        var shim = new RollShim(s, round, layer);
        var rolloffs = SwapRolloffs.Of(s, round.Id);
        // Once a roll-off is marked, the rerolls and the flip are already in the rolls.
        if (rolloffs.Count == 0)
        {
            shim.ForcedRerolls(dice);
            if (shim.CastsOf(EffectKind.RollFlip).Count > 0) shim.Flip();
        }
        IReadOnlyList<string>? rolloff = null;
        if (shim.CastsOf(EffectKind.RollSwap).Count > 0) rolloff = shim.SwapOrRollOff(rolloffs, round.CurrentLayer + 1);
        if (rolloff is null) shim.ChosenPairs();
        return new Result(SnapshotPatcher.Apply(s, shim._writes), shim._writes, rolloff);
    }

    private List<SpellCastRow> CastsOf(EffectKind kind) => [.. _windowCasts.Where(c => c.EffectKind == kind.ToWire())];

    private static long? MinSeq(IEnumerable<SpellCastRow> casts) => casts.Select(c => (long?)c.Seq).Min();

    private void ForcedRerolls(IDieRoller dice)
    {
        var all = CastsOf(EffectKind.ForcedReroll).Where(c => c.TargetPlayerId is not null).ToList();
        foreach (var player in all.Select(c => c.TargetPlayerId!).Distinct().Order(StringComparer.Ordinal))
        {
            if (!_rolls.TryGetValue(player, out var old))
                throw new InvalidOperationException($"apply_forced_reroll: no existing roll for {player} at round {_roundId}, layer {_layer}");

            var casts = all.Where(c => c.TargetPlayerId == player).ToList();
            RollTransformPlayer entry;
            if (Ward(player, "negative", MinSeq(casts)) is { } ward)
            {
                entry = Warded(player, old, old, ward);
            }
            else
            {
                var value = dice.Roll(20);
                SetRoll(player, value);
                entry = Moved(player, old, value);
            }
            Record(casts, EffectKind.ForcedReroll, [entry]);
        }
    }

    private void Flip()
    {
        var casts = CastsOf(EffectKind.RollFlip);
        var before = MinSeq(casts);
        var players = new List<RollTransformPlayer>();
        var spared = Spared(casts);
        foreach (var (player, value) in _rolls.OrderBy(r => r.Key, StringComparer.Ordinal).ToList())
        {
            // Seized, it only flips its own caster's die.
            if (spared.Contains(player) || casts.All(c => c.TargetPlayerId is not null && c.TargetPlayerId != player)) continue;
            // 21 - v > v exactly when v <= 10, so that is a raise.
            var polarity = value <= 10 ? "positive" : "negative";
            if (Ward(player, polarity, before) is { } ward)
            {
                players.Add(Warded(player, value, 21 - value, ward));
                continue;
            }
            SetRoll(player, 21 - value);
            players.Add(Moved(player, value, 21 - value));
        }
        Record(casts, EffectKind.RollFlip, players);
    }

    private static HashSet<string> Spared(IEnumerable<SpellCastRow> casts) =>
        [.. casts.SelectMany(c => c.CastInputs.Read<SparedInputs>()?.Spared ?? [])];

    /// <summary>Returns who must roll off on <paramref name="nextLayer"/> first, or null once swapped.</summary>
    private IReadOnlyList<string>? SwapOrRollOff(IReadOnlyList<SwapRolloffLayer> rolloffs, int nextLayer)
    {
        if (_rolls.Count == 0) return null;
        // The highest and lowest rollers go by total, but only their d20s swap (ADR 0014).
        var modifiers = RoundModifiers.When(_s, CastsOf(EffectKind.RollSwap).MinBy(c => c.Seq)!);
        var spared = Spared(CastsOf(EffectKind.RollSwap));
        RollEntry[] entries = [.. _rolls.Where(r => !spared.Contains(r.Key)).Select(r => new RollEntry(r.Key, r.Value, modifiers.GetValueOrDefault(r.Key)))];
        var top = RollRanking.Highest(entries);
        if (top.Count == entries.Length) return null;

        var highest = SwapRolloffs.Contenders(_s, _roundId, SwapEnd.High, top, rolloffs);
        if (highest.Count > 1) return RollOff(SwapEnd.High, highest, rolloffs, nextLayer);
        var lowest = SwapRolloffs.Contenders(_s, _roundId, SwapEnd.Low, RollRanking.Lowest(entries), rolloffs);
        if (lowest.Count > 1) return RollOff(SwapEnd.Low, lowest, rolloffs, nextLayer);

        Swap((highest[0], _rolls[highest[0]]), (lowest[0], _rolls[lowest[0]]));
        return null;
    }

    private IReadOnlyList<string> RollOff(
        SwapEnd end, IReadOnlyList<string> contenders, IReadOnlyList<SwapRolloffLayer> rolloffs, int layer)
    {
        var patch = DomainJson.ToJson(new SwapRolloffInputs([.. rolloffs, new SwapRolloffLayer(end, layer)]));
        foreach (var (instance, caster) in CastsOf(EffectKind.RollSwap).Select(c => (c.CardInstanceId, c.CasterId)).Distinct())
            _writes.Add(new MergeCastInputs(_roundId, instance, caster, patch));
        _writes.Add(new AdvanceTieLayer(_roundId, contenders));
        return contenders;
    }

    private void Swap((string Key, int Value) high, (string Key, int Value) low)
    {
        var casts = CastsOf(EffectKind.RollSwap);
        var before = MinSeq(casts);
        // A swap can't conserve values with one end warded, so a ward on either cancels it.
        var ward = Ward(high.Key, Polarity(high.Value, low.Value), before) ?? Ward(low.Key, Polarity(low.Value, high.Value), before);
        if (ward is { } w)
        {
            Record(casts, EffectKind.RollSwap, [Warded(high.Key, high.Value, low.Value, w), Warded(low.Key, low.Value, high.Value, w)]);
            return;
        }
        SetRoll(high.Key, low.Value);
        SetRoll(low.Key, high.Value);
        Record(casts, EffectKind.RollSwap, [Moved(high.Key, high.Value, low.Value), Moved(low.Key, low.Value, high.Value)]);
    }

    private void ChosenPairs()
    {
        foreach (var cast in CastsOf(EffectKind.RollPairTransform).OrderBy(c => c.Seq))
        {
            var op = cast.EffectParams.Text("op") ?? "swap";
            var pair = cast.CastInputs.Read<string[]>("pair");
            var a = pair is { Length: >= 1 } ? pair[0] : null;
            var b = pair is { Length: >= 2 } ? pair[1] : null;

            // Not two distinct players who both rolled: the by-name cast paths validate this
            // away. The empty transform keeps the cast in the Cast Log with no Trace step.
            if (a is null || b is null || a == b || !_rolls.TryGetValue(a, out var av) || !_rolls.TryGetValue(b, out var bv))
            {
                Record([cast], EffectKind.RollPairTransform, [], op);
                continue;
            }

            var (aAfter, bAfter) = op switch
            {
                "min" => (Math.Min(av, bv), Math.Min(av, bv)),
                "max" => (Math.Max(av, bv), Math.Max(av, bv)),
                _ => (bv, av),
            };
            var ward = Ward(a, Polarity(av, aAfter), cast.Seq) ?? Ward(b, Polarity(bv, bAfter), cast.Seq);
            if (ward is { } w)
            {
                Record([cast], EffectKind.RollPairTransform, [Warded(a, av, aAfter, w), Warded(b, bv, bAfter, w)], op);
                continue;
            }
            SetRoll(a, aAfter);
            SetRoll(b, bAfter);
            Record([cast], EffectKind.RollPairTransform, [Moved(a, av, aAfter), Moved(b, bv, bAfter)], op);
        }
    }

    private static string Polarity(int before, int after) => after > before ? "positive" : after < before ? "negative" : "neutral";

    private WardHit? Ward(string player, string polarity, long? beforeSeq) =>
        WardRules.FindHit(_s, _liveEffects, _casts, _roundId, player, "roll", polarity, beforeSeq);

    private void SetRoll(string player, int value)
    {
        _rolls[player] = value;
        _writes.Add(new SetRollValue(_roundId, _layer, player, value));
    }

    private static RollTransformPlayer Moved(string player, int before, int after) =>
        new(player, before, after);

    private static RollTransformPlayer Warded(string player, int value, int wouldBe, WardHit ward) =>
        new(player, value, value, Warded: true, WouldBeAfter: wouldBe, WardCastId: ward.CastId.ToString(), WardCardName: ward.CardName);

    private void Record(IEnumerable<SpellCastRow> casts, EffectKind kind, IReadOnlyList<RollTransformPlayer> players, string? op = null)
    {
        var json = DomainJson.ToJson(new RollTransformPayload(kind.ToWire(), kind.RollTransformOrder(), players, Op: op));
        foreach (var cast in casts)
            _writes.Add(new SetCastRollTransform(cast.Id, json));
    }
}
