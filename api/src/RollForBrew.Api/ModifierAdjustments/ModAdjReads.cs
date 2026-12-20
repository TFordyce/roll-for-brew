using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Queries;

namespace RollForBrew.Api.ModifierAdjustments;

/// <summary>The modifier reads the app used to make over PostgREST (#662): the Settings page's list of today's
/// adjustments, the admin page's recent list, and the roster's modifier breakdown. Any signed-in player may read
/// them, as the <c>modifier_adjustments</c> select policy and SQL <c>get_modifier_breakdown</c> allowed.</summary>
public static class ModAdjReads
{
    public sealed record RoomAdjustment(
        Guid Id, string TargetPlayerId, string? TargetDisplayName, string TargetEmail,
        string ActorPlayerId, string? ActorDisplayName, string ActorEmail,
        int Delta, string Reason, DateTime CreatedAt);

    public sealed record RecentAdjustment(
        Guid Id, Guid RoomId, string RoomDate, string? TargetDisplayName, string TargetEmail,
        string? ActorDisplayName, string ActorEmail, int Delta, string Reason, DateTime CreatedAt);

    public sealed record ModifierBreakdown(int CupsMade, int Adjustments, int SpellEffects);

    public const int MaxRecent = 200;

    public static async Task<IReadOnlyList<RoomAdjustment>> ForRoom(StoreSession s, Guid roomId, CancellationToken ct)
    {
        await s.CurrentPlayerId(ct: ct);
        return await s.Db.ModifierAdjustments.AsNoTracking()
            .Where(a => a.RoomId == roomId)
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new RoomAdjustment(
                a.Id, a.TargetPlayerId, a.TargetPlayer.DisplayName, a.TargetPlayer.Email,
                a.ActorPlayerId, a.ActorPlayer.DisplayName, a.ActorPlayer.Email,
                a.Delta, a.Reason, a.CreatedAt))
            .ToListAsync(ct);
    }

    public static async Task<IReadOnlyList<RecentAdjustment>> Recent(StoreSession s, int limit, CancellationToken ct)
    {
        await s.CurrentPlayerId(ct: ct);
        var rows = await s.Db.ModifierAdjustments.AsNoTracking()
            .OrderByDescending(a => a.CreatedAt)
            .Take(Math.Clamp(limit, 1, MaxRecent))
            .Select(a => new
            {
                a.Id, a.RoomId, a.Room.Date,
                TargetName = a.TargetPlayer.DisplayName, TargetEmail = a.TargetPlayer.Email,
                ActorName = a.ActorPlayer.DisplayName, ActorEmail = a.ActorPlayer.Email,
                a.Delta, a.Reason, a.CreatedAt,
            })
            .ToListAsync(ct);
        return rows.Select(r => new RecentAdjustment(
            r.Id, r.RoomId, r.Date?.ToString("yyyy-MM-dd") ?? "", r.TargetName, r.TargetEmail,
            r.ActorName, r.ActorEmail, r.Delta, r.Reason, r.CreatedAt)).ToList();
    }

    /// <summary>SQL <c>get_modifier_breakdown</c> (0106): the applied tea-making gain as brewer, the adjustments, and
    /// the spell delta, derived from Domain's <see cref="RoundQueries.ModifierBreakdown"/> so there is one source of truth.</summary>
    public static async Task<ModifierBreakdown> Breakdown(StoreSession s, Guid roomId, string playerId, CancellationToken ct)
    {
        await s.CurrentPlayerId(ct: ct);
        var snap = await s.Load(roomId, ct);
        var (cups, adjustments, spellEffects) = RoundQueries.ModifierBreakdown(snap, roomId, playerId);
        return new ModifierBreakdown(cups, adjustments, spellEffects);
    }
}
