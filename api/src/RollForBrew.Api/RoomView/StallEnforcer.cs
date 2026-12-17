using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Reactions;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.RoomView;

namespace RollForBrew.Api.RoomView;

/// <summary>
/// Slice 7 (spec #533, #561): stalls are enforced when the room is loaded, with no scheduler.
/// The view reads as before; only when <see cref="StallCheck"/> fires does it open a write transaction on the action's round,
/// under the round-row lock and then the open window's lock, decide again there, write, bump
/// <c>rooms.version</c> and send <c>room-changed</c>, and then read the fresh view. Two loads that
/// fire at once serialise on the round lock; the second finds nothing left to do. Since #562 this
/// is the only stall enforcement: the client's interim server action and the SQL stall sweeps are
/// gone, and the <c>stallCheck</c> port flag is no longer read.
/// </summary>
public static class StallEnforcer
{
    /// <summary>A load applies at most this many actions before it answers, so a clock that kept
    /// firing could never spin.</summary>
    private const int MaxFires = 3;

    public static async Task<RoomViewResponse?> LoadView(
        RoomStore store, Caller caller, Guid roomId, IDieRoller dice, ILogger log, CancellationToken ct)
    {
        for (var fire = 0; ; fire++)
        {
            var mayFire = fire < MaxFires;
            var (view, action) = await store.Read(caller, async s =>
            {
                var loaded = await s.LoadView(roomId, ct);
                if (loaded is null) return ((RoomViewResponse?)null, (StallAction?)null);
                // Project inside store.Read so membership refusal (not_room_member) stops before any
                // stall write and RoomStore translates CommandRefusal to a 403 ProblemException.
                var projected = RoomViewProjector.Project(loaded.Snapshot, loaded.Version, loaded.ViewerId, loaded.Extras);
                if (!mayFire) return (projected, (StallAction?)null);
                return (projected, StallCheck.Check(loaded.Snapshot, loaded.Snapshot.DbNow));
            }, ct);
            if (action is null) return view;

            try
            {
                await Enforce(store, caller, action.RoundId, dice, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A failed stall write never breaks the page.
                // It rolled back, and the next load retries it.
                log.LogWarning(e, "rfb-stall-check-failed room {RoomId} round {RoundId} action {Action}",
                    roomId, action.RoundId, action.GetType().Name);
                return view;
            }
        }
    }

    /// <summary>The write half: what the clock says now for <paramref name="roundId"/>, applied
    /// under its lock. Null when another load got there first.</summary>
    public static Task<StallAction?> Enforce(RoomStore store, Caller caller, Guid roundId, IDieRoller dice, CancellationToken ct = default) =>
        store.Advance(caller, roundId, async (round, s) =>
        {
            if (round is null) return null;
            var window = await ReactionWindowEndpoints.LockOpenWindow(s, roundId, ct);
            var enforcement = new StallEnforcement(roundId, window, dice);
            await RoomStore.CommandUnderLock(s, round, enforcement.Decide, ct);
            return enforcement.Applied;
        }, ct);
}
