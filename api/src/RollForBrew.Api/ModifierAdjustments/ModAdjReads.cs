using Microsoft.EntityFrameworkCore;
using Npgsql;
using RollForBrew.Api.Data;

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
    /// the spell delta (<c>_rr_spell_modifier_delta</c>'s sum, inlined), which together reconcile to
    /// <c>room_players.modifier</c>.</summary>
    public static async Task<ModifierBreakdown> Breakdown(StoreSession s, Guid roomId, string playerId, CancellationToken ct)
    {
        await s.CurrentPlayerId(ct: ct);
        return await Sums(s, roomId, playerId, ct);
    }

    /// <summary>The three parts of a player's room modifier, with no caller check. Their total is what
    /// <c>room_players.modifier</c> caches (<c>_rr_base_modifier</c> + <c>_rr_spell_modifier_delta</c>).</summary>
    public static async Task<ModifierBreakdown> Sums(StoreSession s, Guid roomId, string playerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select
              coalesce((select sum(r.brewer_modifier_gain) from public.rounds r
                         where r.room_id = @room and r.brewer_id = @player and r.status = 'resolved'), 0)::integer,
              coalesce((select sum(ma.delta) from public.modifier_adjustments ma
                         where ma.room_id = @room and ma.target_player_id = @player), 0)::integer,
              coalesce((select sum((sc.effect_params ->> 'delta')::numeric)
                          from public.spell_casts sc
                          join public.rounds r on r.id = sc.round_id
                         where r.room_id = @room
                           and sc.target_player_id = @player
                           and sc.effect_kind in ('persistent_modifier_transfer', 'persistent_modifier_spend')
                           and coalesce(sc.negated, false) = false
                           and coalesce(sc.generation, 0) = coalesce(r.replay_generation, 0)), 0)::integer
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("room", roomId);
        cmd.Parameters.AddWithValue("player", playerId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new ModifierBreakdown(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
    }
}
