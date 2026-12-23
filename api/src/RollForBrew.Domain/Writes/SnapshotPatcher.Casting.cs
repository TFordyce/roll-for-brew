using System.Text.Json.Nodes;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static partial class SnapshotPatcher
{
    private static bool TryApplyCastingWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case InsertSpellCast w:
                state.Casts().Add(w.Row with { Seq = state.NextSeq() });
                return true;

            case UpdateCastFlags w:
            {
                var seizedPatch = w.Flags.SeizedKept ? new JsonObject { ["seized_kept"] = true } : null;
                SnapshotPatchState.UpdateEach(state.Casts(), c => c.Id == w.Flags.CastId, c => c with
                {
                    Negated = w.Flags.Negated,
                    RedirectedToCastId = w.Flags.RedirectedToCastId,
                    SeizedByCastId = w.Flags.SeizedByCastId,
                    CopiedCastId = w.Flags.CopiedCastId,
                    TargetPlayerId = w.Flags.TargetPlayerId,
                    TargetRole = w.Flags.TargetRole,
                    TargetPending = w.Flags.TargetPending,
                    CastInputs = seizedPatch is not null ? SnapshotPatchState.MergeObject(c.CastInputs, seizedPatch) : c.CastInputs,
                });
                return true;
            }

            case SetCastRollTransform w:
                SnapshotPatchState.PatchCastInputs(state.Casts(), c => c.Id == w.CastId,
                    new JsonObject { ["roll_transform"] = JsonNode.Parse(w.RollTransformJson) });
                return true;

            case MergeCastInputs w:
                SnapshotPatchState.PatchCastInputs(state.Casts(),
                    c => c.RoundId == w.RoundId && c.CardInstanceId == w.CardInstanceId && c.CasterId == w.CasterId,
                    w.PatchJson);
                return true;

            case SetCastTarget w:
                SnapshotPatchState.UpdateEach(state.Casts(), c => c.Id == w.CastId,
                    c => c with { TargetPlayerId = w.TargetPlayerId, TargetPending = false });
                return true;

            case SetCastDiceRoll w:
                SnapshotPatchState.PatchCastInputs(state.Casts(), c => c.Id == w.CastId,
                    new JsonObject { ["dice_roll"] = w.DiceRoll });
                return true;

            case PickRevoltTarget w:
            {
                var ids = w.CastIds.ToHashSet();
                var patch = new JsonObject { ["revolt_picked_by"] = w.PickedBy };
                SnapshotPatchState.UpdateEach(state.Casts(), c => ids.Contains(c.Id),
                    c => c with { TargetPlayerId = w.TargetPlayerId, CastInputs = SnapshotPatchState.MergeObject(c.CastInputs, patch) });
                return true;
            }

            case MarkCastNegated w:
                SnapshotPatchState.UpdateEach(state.Casts(), c => c.Id == w.CastId, c => c with { Negated = true });
                return true;

            case SetCastRedirectedTo w:
                SnapshotPatchState.UpdateEach(state.Casts(), c => c.Id == w.CastId,
                    c => c with { RedirectedToCastId = w.RedirectCastId });
                return true;

            case AbandonHeldCasts w:
            {
                var ids = w.CastIds.ToHashSet();
                var patch = new JsonObject { [w.Flag] = true };
                SnapshotPatchState.UpdateEach(state.Casts(), c => ids.Contains(c.Id), c => c with
                {
                    Negated = true,
                    TargetPending = w.ClearTargetPending ? false : c.TargetPending,
                    CastInputs = SnapshotPatchState.MergeObject(c.CastInputs, patch),
                });
                return true;
            }

            case SetCompelledSet w:
                SnapshotPatchState.PatchCastInputs(state.Casts(),
                    c => c.RoundId == w.RoundId && c.EffectKind == "compel_cast" && !c.Negated,
                    w.CompelledJson);
                return true;

            case ForfeitCompelledCard w:
            {
                var d = state.Deck();
                for (var i = 0; i < d.Count; i++)
                {
                    if (d[i].Id == w.InstanceId && d[i].HeldByPlayer == w.PlayerId && d[i].Location == "held")
                    {
                        var nextLoc = d[i].IsTestCopy ? "test_spent" : "in_deck";
                        d[i] = d[i] with { Location = nextLoc, HeldByPlayer = null };
                        if (nextLoc == "in_deck") state.MarkInDeck(d[i].CardId);
                    }
                }
                var inputs = new JsonObject
                {
                    ["compelled_by"] = w.CompelledBy.ToString(),
                    ["casting_time"] = w.CastingTime,
                    ["reason"] = w.Reason,
                };
                state.Casts().Add(new SpellCastRow(
                    w.CastId, w.RoundId, w.PlayerId, w.InstanceId, w.PlayerId, false, "forfeit",
                    SnapshotPatchState.EmptyObject, null, state.DbNow, null, false, state.NextSeq(), null,
                    SnapshotPatchState.ToElement(inputs), null, null, null, 0, null));
                return true;
            }

            default:
                return false;
        }
    }

    private static bool TryApplyReactionWindowWrite(SnapshotPatchState state, Write write)
    {
        switch (write)
        {
            case InsertReactionPasses w:
            {
                var list = state.Passes();
                foreach (var p in w.PlayerIds)
                {
                    if (!list.Any(x => x.WindowId == w.WindowId && x.PollRound == w.PollRound && x.PlayerId == p))
                        list.Add(new ReactionPassRow(w.WindowId, w.PollRound, p, w.Reason));
                }
                return true;
            }

            case InsertSkipVote w:
            {
                var list = state.SkipVotes();
                if (!list.Any(x => x.WindowId == w.WindowId && x.PollRound == w.PollRound && x.PlayerId == w.PlayerId))
                    list.Add(new ReactionSkipVoteRow(w.WindowId, w.PollRound, w.PlayerId));
                return true;
            }

            case OpenReactionWindow w:
                state.Windows().Add(new ReactionWindowRow(w.WindowId, w.RoundId, w.Layer, "open", 1, state.DbNow, state.DbNow, null));
                return true;

            case AttachCastsToWindow w:
            {
                var ids = w.CastIds.ToHashSet();
                SnapshotPatchState.UpdateEach(state.Casts(), c => ids.Contains(c.Id), c => c with { ReactionWindowId = w.WindowId });
                return true;
            }

            case CloseReactionWindow w:
                SnapshotPatchState.UpdateEach(state.Windows(), x => x.Id == w.WindowId,
                    x => x with { Status = "closed", ClosedAt = state.DbNow });
                return true;

            case BumpReactionPoll w:
                SnapshotPatchState.UpdateEach(state.Windows(), x => x.Id == w.WindowId,
                    x => x with { PollRound = x.PollRound + 1, PollRoundStartedAt = state.DbNow });
                return true;

            default:
                return false;
        }
    }
}
