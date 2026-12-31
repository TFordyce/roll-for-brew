using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static partial class SnapshotPatcher
{
    private static bool TryApplyActiveEffectWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case InsertActiveEffect w:
                state.Effects().Add(new ActiveEffectRow(
                    Guid.NewGuid(), w.RoomId, w.TargetPlayerId, w.CasterId, w.SourceCastId, w.CardId,
                    w.EffectKind, SnapshotPatchState.ParseElement(w.EffectParamsJson),
                    w.RoundsRemaining, state.DbNow, w.IsUndispellable, null));
                return true;

            case TransferEarlTitle w:
            {
                var eff = state.Effects();
                if (!eff.Any(e => e.SourceCastId == w.CastId && e.EffectKind == "brewer_immunity")
                    && eff.FirstOrDefault(e => e.Id == w.FromEffectId) is { } old)
                {
                    var roomId = state.CurrentRounds.FirstOrDefault(r => r.Id == w.RoundId)?.RoomId ?? old.RoomId;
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
                        CreatedAt = state.DbNow,
                        IsUndispellable = false,
                        EndedInRoundId = null,
                    });
                }
                return true;
            }

            case RetargetActiveEffect w:
                SnapshotPatchState.UpdateEach(state.Effects(), e => e.Id == w.EffectId, e => e with { TargetPlayerId = w.TargetPlayerId });
                return true;

            case EndEarlTitles w:
            {
                var ids = w.EffectIds.ToHashSet();
                SnapshotPatchState.UpdateEach(state.Effects(), e => ids.Contains(e.Id),
                    e => e with { EndedInRoundId = w.RoundId });
                return true;
            }

            case UnendEffects w:
                SnapshotPatchState.UpdateEach(state.Effects(), e => e.EndedInRoundId == w.RoundId,
                    e => e with { EndedInRoundId = null });
                return true;

            default:
                return false;
        }
    }

    private static bool TryApplyDeckDrawWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case ReturnCardToDeck w:
            {
                var d = state.Deck();
                for (var i = 0; i < d.Count; i++)
                {
                    if (d[i].Id != w.InstanceId) continue;
                    var nextLoc = d[i].IsTestCopy ? "test_spent" : "in_deck";
                    d[i] = d[i] with { Location = nextLoc, HeldByPlayer = null };
                    if (nextLoc == "in_deck") state.MarkInDeck(d[i].CardId);
                }
                return true;
            }

            case MoveHeistCard w:
            {
                var d = state.Deck();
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
                    SnapshotPatchState.PatchCastInputs(state.Casts(), c => c.Id == w.CastId,
                        new JsonObject { ["heist_moved"] = true });
                return true;
            }

            case HoldPendingCard w:
                SnapshotPatchState.UpdateEach(state.Deck(), d => d.Id == w.InstanceId,
                    d => d with { Location = "held" });
                return true;

            case ReturnHeistedCard w:
            {
                var d = state.Deck();
                for (var i = 0; i < d.Count; i++)
                {
                    if (d[i].Id == w.InstanceId && d[i].HeldByPlayer == w.ThiefPlayerId && d[i].Location is "held" or "pending_swap")
                    {
                        var nextLoc = w.Slot == "in_deck" && d[i].IsTestCopy ? "test_spent" : w.Slot;
                        d[i] = d[i] with { Location = nextLoc, HeldByPlayer = w.VictimPlayerId };
                        if (nextLoc == "in_deck") state.MarkInDeck(d[i].CardId);
                    }
                }
                return true;
            }

            case InsertPendingSpellDraw w:
            {
                var list = state.PendingDraws();
                if (!list.Any(d => d.RoundId == w.RoundId && d.PlayerId == w.PlayerId))
                    list.Add(new PendingSpellDrawRow(w.RoundId, w.PlayerId, w.Trigger, state.DbNow));
                return true;
            }

            case DeletePendingSpellDraw w:
                state.PendingDraws().RemoveAll(d => d.RoundId == w.RoundId && d.PlayerId == w.PlayerId);
                return true;

            case LandCardInstance w:
                SnapshotPatchState.UpdateEach(state.Deck(), d => d.Id == w.InstanceId,
                    d => d with { Location = w.Location, HeldByPlayer = w.HeldByPlayer });
                return true;

            case InsertTestCardInstance w:
                state.Deck().Add(new DeckInstanceRow(w.InstanceId, w.CardId, w.Location, w.HeldByPlayer, IsTestCopy: true));
                return true;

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
                SnapshotPatchState.PatchCastInputs(state.Casts(), c => c.Id == w.SourceCastId, patch);
                return true;
            }

            default:
                return false;
        }
    }
}
