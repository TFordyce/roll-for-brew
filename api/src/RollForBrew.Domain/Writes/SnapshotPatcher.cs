using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>
/// Pure in-memory projection of <see cref="Write"/>s onto a <see cref="RoundSnapshot"/>.
/// Lets multi-step commands (<c>AdvanceRound</c>, <c>RoundLifecycle.Close</c>, <c>StallEnforcement</c>,
/// <c>ActiveEffectPersistence</c>, <c>Compelled</c>, <c>ReactionCasting</c>, <c>SpellDice</c>,
/// <c>RollShim</c>, <c>ReplayScrap</c>, <c>Committer</c>) observe the exact post-write state in a
/// single pass with zero database reloads.
/// </summary>
public static class SnapshotPatcher
{
    public static RoundSnapshot Apply(RoundSnapshot s, Write write) => Apply(s, [write]);

    public static RoundSnapshot Apply(RoundSnapshot s, IEnumerable<Write> writes)
    {
        List<RoundRow>? rounds = null;
        List<RoundParticipantRow>? participants = null;
        List<RoundLayerParticipantRow>? layerParticipants = null;
        List<RollRow>? rolls = null;
        List<SpellCastRow>? casts = null;
        List<ActiveEffectRow>? effects = null;
        List<DeckInstanceRow>? deck = null;
        List<RoomPlayerRow>? roomPlayers = null;
        List<ReactionWindowRow>? windows = null;
        List<ReactionPassRow>? passes = null;
        List<ReactionSkipVoteRow>? skipVotes = null;
        List<PendingRoundReplayRow>? pendingReplays = null;
        List<Guid>? inDeck = null;
        List<PendingSpellDrawRow>? pendingDraws = null;

        long? maxSeq = null;
        long NextSeq()
        {
            maxSeq ??= (casts ?? s.SpellCasts).Select(c => c.Seq).DefaultIfEmpty(0).Max();
            maxSeq = maxSeq.Value + 1;
            return maxSeq.Value;
        }

        List<RoundRow> Rounds() => rounds ??= [.. s.Rounds];
        List<RoundParticipantRow> Participants() => participants ??= [.. s.RoundParticipants];
        List<RoundLayerParticipantRow> LayerParticipants() => layerParticipants ??= [.. s.RoundLayerParticipants];
        List<RollRow> Rolls() => rolls ??= [.. s.Rolls];
        List<SpellCastRow> Casts() => casts ??= [.. s.SpellCasts];
        List<ActiveEffectRow> Effects() => effects ??= [.. s.ActiveEffects];
        List<DeckInstanceRow> Deck() => deck ??= [.. s.DeckInstances];
        List<RoomPlayerRow> RoomPlayers() => roomPlayers ??= [.. s.RoomPlayers];
        List<ReactionWindowRow> Windows() => windows ??= [.. s.Windows];
        List<ReactionPassRow> Passes() => passes ??= [.. s.Passes];
        List<ReactionSkipVoteRow> SkipVotes() => skipVotes ??= [.. s.SkipVotes];
        List<PendingRoundReplayRow> PendingReplays() => pendingReplays ??= [.. s.PendingReplays];
        List<Guid> InDeck() => inDeck ??= [.. s.InDeck];
        List<PendingSpellDrawRow> PendingDraws() => pendingDraws ??= [.. s.PendingDraws];

        void MarkInDeck(Guid cardId)
        {
            var list = InDeck();
            if (!list.Contains(cardId)) list.Add(cardId);
        }

        var touched = false;
        foreach (var write in writes)
        {
            touched = true;
            switch (write)
            {
                case InsertSpellCast w:
                    Casts().Add(w.Row with { Seq = NextSeq() });
                    break;

                case UpdateCastFlags w:
                    UpdateEach(Casts(), c => c.Id == w.Flags.CastId, c => c with
                    {
                        Negated = w.Flags.Negated,
                        RedirectedToCastId = w.Flags.RedirectedToCastId,
                        SeizedByCastId = w.Flags.SeizedByCastId,
                        CopiedCastId = w.Flags.CopiedCastId,
                        TargetPlayerId = w.Flags.TargetPlayerId,
                        TargetRole = w.Flags.TargetRole,
                        TargetPending = w.Flags.TargetPending,
                        CastInputs = w.Flags.SeizedKept ? MergePatch(c.CastInputs, """{"seized_kept": true}""") : c.CastInputs,
                    });
                    break;

                case SetRoomPlayerModifier w:
                    UpdateEach(RoomPlayers(), rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId,
                        rp => rp with { Modifier = w.Value });
                    break;

                case IncrementRoomPlayerModifier w:
                    UpdateEach(RoomPlayers(), rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId,
                        rp => rp with { Modifier = rp.Modifier + w.Delta });
                    break;

                case ResetRoomModifiers w:
                    UpdateEach(RoomPlayers(), rp => rp.RoomId == w.RoomId, rp => rp with { Modifier = 0 });
                    break;

                case SetRoundResolution w:
                    UpdateEach(Rounds(), r => r.Id == w.RoundId, r => r with
                    {
                        Status = "resolved",
                        BrewerId = w.BrewerId,
                        CupsMade = w.CupsMade,
                        BrewerModifierGain = w.BrewerModifierGain,
                        ResolvedAt = w.ResolvedAt,
                    });
                    break;

                case SetBrewerSource w:
                    UpdateEach(Rounds(), r => r.Id == w.RoundId, r => r with
                    {
                        BrewerSource = w.Source,
                        BrewerSourceCastId = w.CastId,
                    });
                    break;

                case MoveHeistCard w:
                {
                    var d = Deck();
                    var moved = false;
                    for (var i = 0; i < d.Count; i++)
                    {
                        if (d[i].Id == w.InstanceId && d[i].Location == "held" && d[i].HeldByPlayer == w.VictimPlayerId)
                        {
                            d[i] = d[i] with { Location = w.Location, HeldByPlayer = w.ThiefPlayerId };
                            moved = true;
                        }
                    }
                    if (moved)
                        UpdateEach(Casts(), c => c.Id == w.CastId,
                            c => c with { CastInputs = MergePatch(c.CastInputs, """{"heist_moved": true}""") });
                    break;
                }

                case TransferEarlTitle w:
                {
                    var eff = Effects();
                    if (!eff.Any(e => e.SourceCastId == w.CastId && e.EffectKind == "brewer_immunity")
                        && eff.FirstOrDefault(e => e.Id == w.FromEffectId) is { } old)
                    {
                        var roomId = (rounds ?? s.Rounds).FirstOrDefault(r => r.Id == w.RoundId)?.RoomId ?? old.RoomId;
                        eff.Add(old with
                        {
                            Id = w.ToEffectId,
                            RoomId = roomId,
                            TargetPlayerId = w.ToPlayerId,
                            CasterId = w.ToPlayerId,
                            SourceCastId = w.CastId,
                            EffectKind = "brewer_immunity",
                            EffectParams = JsonSerializer.SerializeToElement(new
                            {
                                mode = "earl",
                                persist = true,
                                transferred_from_effect_id = old.Id,
                            }),
                            RoundsRemaining = null,
                            CreatedAt = s.DbNow,
                            IsUndispellable = false,
                            EndedInRoundId = null,
                        });
                    }
                    break;
                }

                case EndEarlTitles w:
                {
                    var ids = w.EffectIds.ToHashSet();
                    UpdateEach(Effects(), e => ids.Contains(e.Id), e => e with { EndedInRoundId = w.RoundId });
                    break;
                }

                case RecordPendingReplay w:
                {
                    var list = PendingReplays();
                    if (!list.Any(p => p.RoundId == w.RoundId))
                        list.Add(new PendingRoundReplayRow(w.RoundId, w.RoomId, w.CasterId, s.DbNow));
                    break;
                }

                case ClearPendingReplay w:
                    PendingReplays().RemoveAll(p => p.RoundId == w.RoundId);
                    break;

                case AdvanceTieLayer w:
                {
                    var rnds = Rounds();
                    var nextLayer = 0;
                    for (var i = 0; i < rnds.Count; i++)
                    {
                        if (rnds[i].Id == w.RoundId)
                        {
                            nextLayer = rnds[i].CurrentLayer + 1;
                            rnds[i] = rnds[i] with { CurrentLayer = nextLayer };
                            break;
                        }
                    }
                    var lp = LayerParticipants();
                    foreach (var p in w.TiedPlayerIds)
                    {
                        if (!lp.Any(x => x.RoundId == w.RoundId && x.Layer == nextLayer && x.PlayerId == p))
                            lp.Add(new RoundLayerParticipantRow(w.RoundId, nextLayer, p, s.DbNow, null));
                    }
                    break;
                }

                case SetRollValue w:
                    UpdateEach(Rolls(), r => r.RoundId == w.RoundId && r.Layer == w.Layer && r.PlayerId == w.PlayerId,
                        r => r with { Value = w.Value });
                    break;

                case SetCastRollTransform w:
                {
                    var patch = new JsonObject { ["roll_transform"] = JsonNode.Parse(w.RollTransformJson) };
                    UpdateEach(Casts(), c => c.Id == w.CastId, c => c with { CastInputs = MergeObject(c.CastInputs, patch) });
                    break;
                }

                case InsertRoundParticipant w:
                {
                    var list = Participants();
                    if (!list.Any(p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId))
                        list.Add(new RoundParticipantRow(w.RoundId, w.PlayerId, s.DbNow, null));
                    break;
                }

                case DeleteRoundParticipant w:
                    Participants().RemoveAll(p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId);
                    break;

                case CloseRound w:
                    UpdateEach(Rounds(), r => r.Id == w.RoundId, r => r with { Status = "closed", ClosedAt = s.DbNow });
                    break;

                case CancelRound w:
                    UpdateEach(Rounds(), r => r.Id == w.RoundId && r.Status is "open" or "closed",
                        r => r with { Status = "cancelled" });
                    break;

                case ExcludeParticipant { Layer: 0 } w:
                    UpdateEach(Participants(), p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId && p.ExcludedAt is null,
                        p => p with { ExcludedAt = s.DbNow });
                    break;

                case ExcludeParticipant w:
                    UpdateEach(LayerParticipants(),
                        p => p.RoundId == w.RoundId && p.Layer == w.Layer && p.PlayerId == w.PlayerId && p.ExcludedAt is null,
                        p => p with { ExcludedAt = s.DbNow });
                    break;

                case MarkReplayKept w:
                    UpdateEach(Casts(), c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                        c => c with { CastInputs = MergePatch(c.CastInputs, """{"scrapped": false}""") });
                    break;

                case InsertRoll w:
                {
                    var gen = (rounds ?? s.Rounds).FirstOrDefault(r => r.Id == w.RoundId)?.ReplayGeneration ?? 0;
                    Rolls().Add(new RollRow(w.RoundId, w.PlayerId, w.Layer, w.Value, w.InputMode, w.ModifierSnapshot,
                        s.DbNow, w.DiscardedValue, w.EnteredByAdmin, gen));
                    break;
                }

                case EnsureRoomPlayer w:
                {
                    var list = RoomPlayers();
                    if (!list.Any(rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId))
                        list.Add(new RoomPlayerRow(w.RoomId, w.PlayerId, 0));
                    break;
                }

                case ReturnCardToDeck w:
                {
                    var d = Deck();
                    for (var i = 0; i < d.Count; i++)
                    {
                        if (d[i].Id != w.InstanceId) continue;
                        var nextLoc = d[i].IsTestCopy ? "test_spent" : "in_deck";
                        d[i] = d[i] with { Location = nextLoc, HeldByPlayer = null };
                        if (nextLoc == "in_deck") MarkInDeck(d[i].CardId);
                    }
                    break;
                }

                case InsertActiveEffect w:
                    Effects().Add(new ActiveEffectRow(
                        Guid.NewGuid(), w.RoomId, w.TargetPlayerId, w.CasterId, w.SourceCastId, w.CardId,
                        w.EffectKind, JsonDocument.Parse(w.EffectParamsJson).RootElement.Clone(),
                        w.RoundsRemaining, s.DbNow, w.IsUndispellable, null));
                    break;

                case MergeCastInputs w:
                    UpdateEach(Casts(),
                        c => c.RoundId == w.RoundId && c.CardInstanceId == w.CardInstanceId && c.CasterId == w.CasterId,
                        c => c with { CastInputs = MergePatch(c.CastInputs, w.PatchJson) });
                    break;

                case SetCastTarget w:
                    UpdateEach(Casts(), c => c.Id == w.CastId,
                        c => c with { TargetPlayerId = w.TargetPlayerId, TargetPending = false });
                    break;

                case SetCastDiceRoll w:
                {
                    var patch = new JsonObject { ["dice_roll"] = w.DiceRoll };
                    UpdateEach(Casts(), c => c.Id == w.CastId, c => c with { CastInputs = MergeObject(c.CastInputs, patch) });
                    break;
                }

                case PickRevoltTarget w:
                {
                    var ids = w.CastIds.ToHashSet();
                    var patch = new JsonObject { ["revolt_picked_by"] = w.PickedBy };
                    UpdateEach(Casts(), c => ids.Contains(c.Id),
                        c => c with { TargetPlayerId = w.TargetPlayerId, CastInputs = MergeObject(c.CastInputs, patch) });
                    break;
                }

                case InsertReactionPasses w:
                {
                    var list = Passes();
                    foreach (var p in w.PlayerIds)
                    {
                        if (!list.Any(x => x.WindowId == w.WindowId && x.PollRound == w.PollRound && x.PlayerId == p))
                            list.Add(new ReactionPassRow(w.WindowId, w.PollRound, p, w.Reason));
                    }
                    break;
                }

                case InsertSkipVote w:
                {
                    var list = SkipVotes();
                    if (!list.Any(x => x.WindowId == w.WindowId && x.PollRound == w.PollRound && x.PlayerId == w.PlayerId))
                        list.Add(new ReactionSkipVoteRow(w.WindowId, w.PollRound, w.PlayerId));
                    break;
                }

                case OpenReactionWindow w:
                    Windows().Add(new ReactionWindowRow(w.WindowId, w.RoundId, w.Layer, "open", 1, s.DbNow, s.DbNow, null));
                    break;

                case AttachCastsToWindow w:
                {
                    var ids = w.CastIds.ToHashSet();
                    UpdateEach(Casts(), c => ids.Contains(c.Id), c => c with { ReactionWindowId = w.WindowId });
                    break;
                }

                case CloseReactionWindow w:
                    UpdateEach(Windows(), x => x.Id == w.WindowId, x => x with { Status = "closed", ClosedAt = s.DbNow });
                    break;

                case BumpReactionPoll w:
                    UpdateEach(Windows(), x => x.Id == w.WindowId,
                        x => x with { PollRound = x.PollRound + 1, PollRoundStartedAt = s.DbNow });
                    break;

                case MarkCastNegated w:
                    UpdateEach(Casts(), c => c.Id == w.CastId, c => c with { Negated = true });
                    break;

                case SetCastRedirectedTo w:
                    UpdateEach(Casts(), c => c.Id == w.CastId, c => c with { RedirectedToCastId = w.RedirectCastId });
                    break;

                case HoldPendingCard w:
                    UpdateEach(Deck(), d => d.Id == w.InstanceId, d => d with { Location = "held" });
                    break;

                case AbandonHeldCasts w:
                {
                    var ids = w.CastIds.ToHashSet();
                    var patch = new JsonObject { [w.Flag] = true };
                    UpdateEach(Casts(), c => ids.Contains(c.Id), c => c with
                    {
                        Negated = true,
                        TargetPending = w.ClearTargetPending ? false : c.TargetPending,
                        CastInputs = MergeObject(c.CastInputs, patch),
                    });
                    break;
                }

                case SetCompelledSet w:
                    UpdateEach(Casts(), c => c.RoundId == w.RoundId && c.EffectKind == "compel_cast" && !c.Negated,
                        c => c with { CastInputs = MergePatch(c.CastInputs, w.CompelledJson) });
                    break;

                case ForfeitCompelledCard w:
                {
                    var d = Deck();
                    for (var i = 0; i < d.Count; i++)
                    {
                        if (d[i].Id == w.InstanceId && d[i].HeldByPlayer == w.PlayerId && d[i].Location == "held")
                        {
                            var nextLoc = d[i].IsTestCopy ? "test_spent" : "in_deck";
                            d[i] = d[i] with { Location = nextLoc, HeldByPlayer = null };
                            if (nextLoc == "in_deck") MarkInDeck(d[i].CardId);
                        }
                    }
                    var inputs = new JsonObject
                    {
                        ["compelled_by"] = w.CompelledBy.ToString(),
                        ["casting_time"] = w.CastingTime,
                        ["reason"] = w.Reason,
                    };
                    Casts().Add(new SpellCastRow(
                        Guid.NewGuid(), w.RoundId, w.PlayerId, w.InstanceId, w.PlayerId, false, "forfeit",
                        JsonDocument.Parse("{}").RootElement.Clone(), null, s.DbNow, null, false, NextSeq(), null,
                        JsonDocument.Parse(inputs.ToJsonString()).RootElement.Clone(), null, null, null, 0, null));
                    break;
                }

                case MarkReplayScrapped w:
                    UpdateEach(Casts(), c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                        c => c with { CastInputs = MergePatch(c.CastInputs, """{"scrapped": true}""") });
                    break;

                case ReturnHeistedCard w:
                {
                    var d = Deck();
                    for (var i = 0; i < d.Count; i++)
                    {
                        if (d[i].Id == w.InstanceId && d[i].HeldByPlayer == w.ThiefPlayerId && d[i].Location is "held" or "pending_swap")
                        {
                            var nextLoc = w.Slot == "in_deck" && d[i].IsTestCopy ? "test_spent" : w.Slot;
                            d[i] = d[i] with { Location = nextLoc, HeldByPlayer = w.VictimPlayerId };
                            if (nextLoc == "in_deck") MarkInDeck(d[i].CardId);
                        }
                    }
                    break;
                }

                case UnendEffects w:
                    UpdateEach(Effects(), e => e.EndedInRoundId == w.RoundId, e => e with { EndedInRoundId = null });
                    break;

                case DeleteScrappedCasts w:
                {
                    var cs = Casts();
                    var removedIds = cs.Where(c => c.RoundId == w.RoundId && c.EffectKind != "round_replay")
                        .Select(c => c.Id).ToHashSet();
                    cs.RemoveAll(c => removedIds.Contains(c.Id));
                    if (removedIds.Count > 0)
                        Effects().RemoveAll(e => removedIds.Contains(e.SourceCastId));
                    break;
                }

                case DetachReplayCastWindow w:
                    UpdateEach(Casts(), c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                        c => c with { ReactionWindowId = null });
                    break;

                case DeleteScrappedRolls w:
                {
                    var frozen = w.FrozenRollers.ToHashSet(StringComparer.Ordinal);
                    Rolls().RemoveAll(r => r.RoundId == w.RoundId && !(r.Layer == 0 && frozen.Contains(r.PlayerId)));
                    break;
                }

                case DeleteRoundLayerParticipants w:
                    LayerParticipants().RemoveAll(p => p.RoundId == w.RoundId);
                    break;

                case DeleteReactionWindows w:
                {
                    var ws = Windows();
                    var removed = ws.Where(x => x.RoundId == w.RoundId).Select(x => x.Id).ToHashSet();
                    ws.RemoveAll(x => removed.Contains(x.Id));
                    if (removed.Count > 0)
                    {
                        Passes().RemoveAll(p => removed.Contains(p.WindowId));
                        SkipVotes().RemoveAll(v => removed.Contains(v.WindowId));
                    }
                    break;
                }

                case ResetRoundForReplay w:
                    UpdateEach(Rounds(), r => r.Id == w.RoundId, r => r with
                    {
                        Status = "closed",
                        CurrentLayer = 0,
                        BrewerId = null,
                        CupsMade = null,
                        BrewerModifierGain = 0,
                        BrewerSource = null,
                        BrewerSourceCastId = null,
                        ResolvedAt = null,
                        ReplayGeneration = r.ReplayGeneration + 1,
                        ReplayFrozenRollers = w.FrozenRollers,
                        ClosedAt = s.DbNow,
                    });
                    break;

                case InsertPendingSpellDraw w:
                {
                    var list = PendingDraws();
                    if (!list.Any(d => d.RoundId == w.RoundId && d.PlayerId == w.PlayerId))
                        list.Add(new PendingSpellDrawRow(w.RoundId, w.PlayerId, w.Trigger, s.DbNow));
                    break;
                }

                case DeletePendingSpellDraw w:
                    PendingDraws().RemoveAll(d => d.RoundId == w.RoundId && d.PlayerId == w.PlayerId);
                    break;

                case LandCardInstance w:
                    UpdateEach(Deck(), d => d.Id == w.InstanceId,
                        d => d with { Location = w.Location, HeldByPlayer = w.HeldByPlayer });
                    break;

                case InsertTestCardInstance w:
                    Deck().Add(new DeckInstanceRow(w.InstanceId, w.CardId, w.Location, w.HeldByPlayer, IsTestCopy: true));
                    break;

                case ConsumeDrawRedirectMark w:
                {
                    var patch = new JsonObject { ["draw_redirect_outcome"] = w.Outcome };
                    if (w.ConsumedByDraw is { } drawId)
                    {
                        patch["consumed_by_draw"] = drawId.ToString();
                    }
                    else if (w.ConsumedByRound is { } roundId)
                    {
                        patch["consumed_by_round"] = roundId.ToString();
                        patch["consumed_at_layer"] = w.ConsumedAtLayer;
                        patch["consumed_in_generation"] = w.ConsumedInGeneration;
                    }
                    UpdateEach(Casts(), c => c.Id == w.SourceCastId,
                        c => c with { CastInputs = MergeObject(c.CastInputs, patch) });
                    break;
                }

                case SetRoundTraceAndSummary:
                case AppendScrappedGeneration:
                case DeleteBrewRatings:
                case RecordSpellDraw:
                    break;

                default:
                    throw new NotSupportedException($"SnapshotPatcher has no handler for {write.GetType().Name}");
            }
        }

        if (!touched) return s;

        return s with
        {
            Rounds = rounds ?? s.Rounds,
            RoundParticipants = participants ?? s.RoundParticipants,
            RoundLayerParticipants = layerParticipants ?? s.RoundLayerParticipants,
            Rolls = rolls ?? s.Rolls,
            SpellCasts = casts ?? s.SpellCasts,
            ActiveEffects = effects ?? s.ActiveEffects,
            DeckInstances = deck ?? s.DeckInstances,
            RoomPlayers = roomPlayers ?? s.RoomPlayers,
            ReactionWindows = windows ?? s.ReactionWindows,
            ReactionPasses = passes ?? s.ReactionPasses,
            ReactionSkipVotes = skipVotes ?? s.ReactionSkipVotes,
            PendingRoundReplays = pendingReplays ?? s.PendingRoundReplays,
            InDeckCardIds = inDeck ?? s.InDeckCardIds,
            PendingSpellDraws = pendingDraws ?? s.PendingSpellDraws,
        };
    }

    private static void UpdateEach<T>(List<T> list, Func<T, bool> match, Func<T, T> update)
    {
        for (var i = 0; i < list.Count; i++)
            if (match(list[i])) list[i] = update(list[i]);
    }

    private static JsonElement MergePatch(JsonElement? existing, string patchJson) =>
        MergeObject(existing, JsonNode.Parse(patchJson)!.AsObject());

    private static JsonElement MergeObject(JsonElement? existing, JsonObject patch)
    {
        var merged = existing is { ValueKind: JsonValueKind.Object } obj
            ? JsonNode.Parse(obj.GetRawText())!.AsObject()
            : new JsonObject();
        foreach (var (k, v) in patch)
            merged[k] = v?.DeepClone();
        return JsonDocument.Parse(merged.ToJsonString()).RootElement.Clone();
    }
}
