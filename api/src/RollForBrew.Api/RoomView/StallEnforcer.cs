using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.RoomView;

namespace RollForBrew.Api.RoomView;

/// <summary>
/// Slice 7 (spec #533, #561): stalls are enforced when the room is loaded, with no scheduler.
/// The view reads as before; only when <see cref="StallCheck"/> fires does it run a single-pass
/// <see cref="RoomStore.Command{T}"/> on the action's round, decide again under the round lock,
/// write, bump <c>rooms.version</c> and send <c>room-changed</c>, and then read the fresh view.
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
    /// under its lock in a single pass. Null when another load got there first.</summary>
    public static async Task<StallAction?> Enforce(
        RoomStore store, Caller caller, Guid roundId, IDieRoller dice, CancellationToken ct = default) =>
        (await store.Command(roundId, caller, snap => StallEnforcement.Decide(snap, roundId, dice), ct)).Result;
}
