using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static partial class SnapshotPatcher
{
    private static bool TryApplyRoundWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case SetRoomPlayerModifier w:
                SnapshotPatchState.UpdateEach(state.RoomPlayers(),
                    rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId,
                    rp => rp with { Modifier = w.Value });
                return true;

            case IncrementRoomPlayerModifier w:
                SnapshotPatchState.UpdateEach(state.RoomPlayers(),
                    rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId,
                    rp => rp with { Modifier = rp.Modifier + w.Delta });
                return true;

            case EnsureRoomPlayer w:
            {
                var list = state.RoomPlayers();
                if (!list.Any(rp => rp.RoomId == w.RoomId && rp.PlayerId == w.PlayerId))
                    list.Add(new RoomPlayerRow(w.RoomId, w.PlayerId, 0));
                return true;
            }

            case SetRoundResolution w:
                SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == w.RoundId, r => r with
                {
                    Status = "resolved",
                    BrewerId = w.BrewerId,
                    CupsMade = w.CupsMade,
                    BrewerModifierGain = w.BrewerModifierGain,
                    ResolvedAt = w.ResolvedAt,
                });
                return true;

            case SetBrewerSource w:
                SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == w.RoundId, r => r with
                {
                    BrewerSource = w.Source,
                    BrewerSourceCastId = w.CastId,
                });
                return true;

            case CloseRound w:
                SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == w.RoundId,
                    r => r with { Status = "closed", ClosedAt = state.DbNow });
                return true;

            case CancelRound w:
                SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == w.RoundId && r.Status is "open" or "closed",
                    r => r with { Status = "cancelled" });
                return true;

            case InsertRoundParticipant w:
            {
                var list = state.Participants();
                if (!list.Any(p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId))
                    list.Add(new RoundParticipantRow(w.RoundId, w.PlayerId, state.DbNow, null));
                return true;
            }

            case DeleteRoundParticipant w:
                state.Participants().RemoveAll(p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId);
                return true;

            case ExcludeParticipant { Layer: 0 } w:
                SnapshotPatchState.UpdateEach(state.Participants(),
                    p => p.RoundId == w.RoundId && p.PlayerId == w.PlayerId && p.ExcludedAt is null,
                    p => p with { ExcludedAt = state.DbNow });
                return true;

            case ExcludeParticipant w:
                SnapshotPatchState.UpdateEach(state.LayerParticipants(),
                    p => p.RoundId == w.RoundId && p.Layer == w.Layer && p.PlayerId == w.PlayerId && p.ExcludedAt is null,
                    p => p with { ExcludedAt = state.DbNow });
                return true;

            case AdvanceTieLayer w:
            {
                var rounds = state.Rounds();
                var nextLayer = 0;
                for (var i = 0; i < rounds.Count; i++)
                {
                    if (rounds[i].Id == w.RoundId)
                    {
                        nextLayer = rounds[i].CurrentLayer + 1;
                        rounds[i] = rounds[i] with { CurrentLayer = nextLayer };
                        break;
                    }
                }
                var lp = state.LayerParticipants();
                foreach (var p in w.TiedPlayerIds)
                {
                    if (!lp.Any(x => x.RoundId == w.RoundId && x.Layer == nextLayer && x.PlayerId == p))
                        lp.Add(new RoundLayerParticipantRow(w.RoundId, nextLayer, p, state.DbNow, null));
                }
                return true;
            }

            case InsertRoll w:
            {
                var gen = state.CurrentRounds.FirstOrDefault(r => r.Id == w.RoundId)?.ReplayGeneration ?? 0;
                state.Rolls().Add(new RollRow(w.RoundId, w.PlayerId, w.Layer, w.Value, w.InputMode, w.ModifierSnapshot,
                    state.DbNow, w.DiscardedValue, w.EnteredByAdmin, gen));
                return true;
            }

            case ReplaceRoll w:
                SnapshotPatchState.UpdateEach(state.Rolls(),
                    r => r.RoundId == w.RoundId && r.Layer == 0 && r.PlayerId == w.PlayerId,
                    r => r with { Value = w.Value, DiscardedValue = w.DiscardedValue });
                return true;

            case SetRollValue w:
                SnapshotPatchState.UpdateEach(state.Rolls(),
                    r => r.RoundId == w.RoundId && r.Layer == w.Layer && r.PlayerId == w.PlayerId,
                    r => r with { Value = w.Value });
                return true;

            // RoundRow intentionally omits rounds.resolution_trace and rounds.resolution_summary because no
            // domain rule reads them; stash only for a same-batch AppendScrappedGeneration.
            case SetRoundTraceAndSummary w:
                state.StashRoundTrace(w.RoundId, w.TraceJson, w.SummaryJson);
                return true;

            default:
                return false;
        }
    }

    private static bool TryApplyReplayWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case RecordPendingReplay w:
            {
                var list = state.PendingReplays();
                if (!list.Any(p => p.RoundId == w.RoundId))
                    list.Add(new PendingRoundReplayRow(w.RoundId, w.RoomId, w.CasterId, state.DbNow));
                return true;
            }

            case ClearPendingReplay w:
                state.PendingReplays().RemoveAll(p => p.RoundId == w.RoundId);
                return true;

            case MarkReplayKept w:
                SnapshotPatchState.PatchCastInputs(state.Casts(),
                    c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                    new JsonObject { ["scrapped"] = false });
                return true;

            case MarkReplayScrapped w:
                SnapshotPatchState.PatchCastInputs(state.Casts(),
                    c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                    new JsonObject { ["scrapped"] = true });
                return true;

            case DetachReplayCastWindow w:
                SnapshotPatchState.UpdateEach(state.Casts(),
                    c => c.RoundId == w.RoundId && c.EffectKind == "round_replay",
                    c => c with { ReactionWindowId = null });
                return true;

            case DeleteScrappedCasts w:
            {
                var cs = state.Casts();
                var removedIds = cs.Where(c => c.RoundId == w.RoundId && c.EffectKind != "round_replay")
                    .Select(c => c.Id).ToHashSet();
                cs.RemoveAll(c => removedIds.Contains(c.Id));
                if (removedIds.Count > 0)
                    state.Effects().RemoveAll(e => removedIds.Contains(e.SourceCastId));
                return true;
            }

            case DeleteScrappedRolls w:
            {
                var frozen = w.FrozenRollers.ToHashSet(StringComparer.Ordinal);
                state.Rolls().RemoveAll(r => r.RoundId == w.RoundId && !(r.Layer == 0 && frozen.Contains(r.PlayerId)));
                return true;
            }

            case DeleteRoundLayerParticipants w:
                state.LayerParticipants().RemoveAll(p => p.RoundId == w.RoundId);
                return true;

            case DeleteReactionWindows w:
            {
                var ws = state.Windows();
                var removed = ws.Where(x => x.RoundId == w.RoundId).Select(x => x.Id).ToHashSet();
                ws.RemoveAll(x => removed.Contains(x.Id));
                if (removed.Count > 0)
                {
                    state.Passes().RemoveAll(p => removed.Contains(p.WindowId));
                    state.SkipVotes().RemoveAll(v => removed.Contains(v.WindowId));
                }
                return true;
            }

            case ResetRoundForReplay w:
                state.ClearRoundTrace(w.RoundId);
                SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == w.RoundId, r => r with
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
                    ClosedAt = state.DbNow,
                });
                return true;

            case AppendScrappedGeneration w:
                AppendScrappedGeneration(state, w.RoundId);
                return true;

            default:
                return false;
        }
    }

    private static void AppendScrappedGeneration(SnapshotPatchState state, Guid roundId)
    {
        var currentRolls = state.CurrentRolls;
        var currentLayerParticipants = state.CurrentLayerParticipants;
        SnapshotPatchState.UpdateEach(state.Rounds(), r => r.Id == roundId, r =>
        {
            var arr = r.ScrappedGenerations is { ValueKind: JsonValueKind.Array } existing
                ? JsonArray.Create(existing) ?? new JsonArray()
                : new JsonArray();

            var rollsArr = new JsonArray();
            foreach (var x in currentRolls
                .Where(x => x.RoundId == r.Id)
                .OrderBy(x => x.Layer)
                .ThenBy(x => x.PlayerId, StringComparer.Ordinal))
            {
                rollsArr.Add(new JsonObject
                {
                    ["player_id"] = x.PlayerId,
                    ["layer"] = x.Layer,
                    ["value"] = x.Value,
                    ["modifier_snapshot"] = x.ModifierSnapshot,
                    ["discarded_value"] = x.DiscardedValue,
                    ["entered_by_admin"] = x.EnteredByAdmin,
                });
            }

            var lpArr = new JsonArray();
            foreach (var rlp in currentLayerParticipants
                .Where(rlp => rlp.RoundId == r.Id)
                .OrderBy(rlp => rlp.Layer)
                .ThenBy(rlp => rlp.PlayerId, StringComparer.Ordinal))
            {
                lpArr.Add(new JsonObject
                {
                    ["layer"] = rlp.Layer,
                    ["player_id"] = rlp.PlayerId,
                });
            }

            // RoundRow intentionally omits resolution_trace/resolution_summary, so default to [] / null
            // unless SetRoundTraceAndSummary ran earlier in the same Apply batch.
            JsonNode traceNode = new JsonArray();
            JsonNode? summaryNode = null;
            if (state.TryGetRoundTrace(r.Id, out var ts))
            {
                traceNode = JsonNode.Parse(ts.TraceJson) ?? new JsonArray();
                summaryNode = JsonNode.Parse(ts.SummaryJson);
            }

            var entry = new JsonObject
            {
                ["generation"] = r.ReplayGeneration,
                ["brewer_id"] = r.BrewerId,
                ["cups_made"] = r.CupsMade,
                ["brewer_modifier_gain"] = r.BrewerModifierGain,
                ["resolved_at"] = r.ResolvedAt is { } resolvedAt ? JsonValue.Create(resolvedAt) : null,
                ["resolution_trace"] = traceNode,
                ["players"] = summaryNode,
                ["rolls"] = rollsArr,
                ["layer_participants"] = lpArr,
            };
            arr.Add(entry);
            return r with { ScrappedGenerations = SnapshotPatchState.ToElement(arr) };
        });
    }
}
