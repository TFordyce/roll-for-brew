using Microsoft.EntityFrameworkCore;
using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Api.Data.Schema;
using RollForBrew.Domain;

namespace RollForBrew.Api.ModifierAdjustments;

public static class ModAdjRules
{
    public static async Task<Guid> Log(StoreSession s, string targetPlayerId, int delta, string? reason, CancellationToken ct)
    {
        var actor = await s.CurrentPlayerId(ct: ct);
        if (delta == 0) throw Refusals.AdjustmentDeltaZero.Exception();
        var trimmed = (reason ?? "").Trim();
        if (trimmed.Length == 0) throw Refusals.AdjustmentReasonRequired.Exception();

        await using var q = new NpgsqlCommand(
            "select id from public.rooms where date = ((now() at time zone 'Europe/London')::date)", s.Connection, s.Transaction);
        var roomId = (Guid?)await q.ExecuteScalarAsync(ct)
            ?? throw Refusals.NoRoomToday.Exception();

        var db = s.Db;
        if (!await db.RoomPlayers.AnyAsync(p => p.RoomId == roomId && p.PlayerId == targetPlayerId, ct))
            throw Refusals.AdjustmentTargetNotInRoom.Exception();

        var row = new ModifierAdjustment { RoomId = roomId, TargetPlayerId = targetPlayerId, ActorPlayerId = actor, Delta = delta, Reason = trimmed };
        db.ModifierAdjustments.Add(row);
        await db.SaveChangesAsync(ct);
        await Shift(s, roomId, targetPlayerId, delta, ct);
        return row.Id;
    }

    public static async Task Undo(StoreSession s, Guid id, CancellationToken ct)
    {
        var actor = await s.CurrentPlayerId(ct: ct);
        var db = s.Db;
        var row = await db.ModifierAdjustments.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct)
                  ?? throw Refusals.AdjustmentNotFound.Exception();
        if (row.ActorPlayerId != actor) throw Refusals.AdjustmentNotActor.Exception();

        var latest = await db.ModifierAdjustments.AsNoTracking().Where(r => r.ActorPlayerId == actor)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Select(r => r.Id).FirstAsync(ct);
        if (latest != id) throw Refusals.AdjustmentNotMostRecent.Exception();

        await using var q = new NpgsqlCommand(
            "select now() - created_at > interval '5 minutes' from public.modifier_adjustments where id = @id", s.Connection, s.Transaction);
        q.Parameters.AddWithValue("id", id);
        if ((bool)(await q.ExecuteScalarAsync(ct))!) throw Refusals.AdjustmentUndoWindowPassed.Exception();

        await Shift(s, row.RoomId, row.TargetPlayerId, -row.Delta, ct);
        await db.ModifierAdjustments.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
    }

    public static async Task AdminDelete(StoreSession s, Guid id, string? reason, CancellationToken ct)
    {
        var caller = await s.CurrentPlayerId(ct: ct);
        var db = s.Db;
        var isAdmin = await db.Players.Where(p => p.Id == caller).Select(p => p.IsAdmin).SingleOrDefaultAsync(ct);
        if (!isAdmin) throw Refusals.AdminRequiredDeleteAdjustment.Exception();
        var trimmed = (reason ?? "").Trim();
        if (trimmed.Length == 0) throw Refusals.DeleteAdjustmentReasonRequired.Exception();
        var row = await db.ModifierAdjustments.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct)
                  ?? throw Refusals.AdjustmentNotFound.Exception();

        db.AdminModifierAdjustmentDeletions.Add(new AdminModifierAdjustmentDeletion
        {
            AdjustmentId = row.Id, RoomId = row.RoomId, TargetPlayerId = row.TargetPlayerId,
            OriginalActorPlayerId = row.ActorPlayerId, Delta = row.Delta, OriginalReason = row.Reason,
            ActorPlayerId = caller, Reason = trimmed,
        });
        await db.SaveChangesAsync(ct);
        await Shift(s, row.RoomId, row.TargetPlayerId, -row.Delta, ct);
        await db.ModifierAdjustments.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
    }

    // The modifier shows on everyone's roster, so every shift announces itself.
    private static async Task Shift(StoreSession s, Guid roomId, string playerId, int by, CancellationToken ct)
    {
        await s.Db.RoomPlayers.Where(p => p.RoomId == roomId && p.PlayerId == playerId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.Modifier, p => p.Modifier + by), ct);
        await s.BumpAndAnnounce(roomId, Announce.BestEffort, ct);
    }
}
