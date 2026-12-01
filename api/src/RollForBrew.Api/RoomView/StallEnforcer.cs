using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Reactions;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.RoomView;

namespace RollForBrew.Api.RoomView;

/// <summary>
/// Slice 7 (spec #533, #561): stalls are enforced when the room is loaded, with no scheduler.
/// The view reads as before; only when <see cref="StallCheck"/> fires (and the room's
/// <c>stallCheck</c> port flag is on) does it open a write transaction on the action's round,
/// under the round-row lock and then the open window's lock, decide again there, write, bump
/// <c>rooms.version</c> and send <c>room-changed</c>, and then read the fresh view. Two loads that
/// fire at once serialise on the round lock; the second finds nothing left to do.
/// </summary>
public static class StallEnforcer
{
    /// <summary>The port flag (migration 0177, seeded off). Off, the view never writes, and the
    /// client's interim <c>enforceStall</c> server action does the job.</summary>
    public const string Flag = "stallCheck";

    /// <summary>A load applies at most this many actions before it answers, so a clock that kept
    /// firing could never spin.</summary>
    private const int MaxFires = 3;

    public static async Task<RoomViewInput?> LoadView(
        RoomStore store, Caller caller, Guid roomId, IDieRoller dice, ILogger log, CancellationToken ct)
    {
        for (var fire = 0; ; fire++)
        {
            var mayFire = fire < MaxFires;
            var (view, action) = await store.Read(caller, async s =>
            {
                var v = await s.LoadView(roomId, ct);
                if (v is null || !mayFire || !await s.PortFlagOn(Flag, roomId, ct)) return (v, (StallAction?)null);
                return (v, StallCheck.Check(v.Snapshot, v.Snapshot.DbNow));
            }, ct);
            if (action is null) return view;

            try
            {
                await Enforce(store, caller, action.RoundId, dice, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // As the interim server action did: a failed stall write never breaks the page.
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
