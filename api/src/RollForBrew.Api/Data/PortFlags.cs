using Npgsql;
using NpgsqlTypes;

namespace RollForBrew.Api.Data;

/// <summary>The C# read of <c>public.port_flags</c> (0158), the same rule as the TS
/// <c>isPortEnabled</c>: a room row beats the global row, and no row means off.</summary>
public static class PortFlags
{
    public static async Task<bool> PortFlagOn(this StoreSession s, string slice, Guid roomId, CancellationToken ct = default)
    {
        await using var cmd = new NpgsqlCommand("""
            select enabled from public.port_flags
             where slice = @slice and (room_id = @room or room_id is null)
             order by room_id nulls last
             limit 1
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("slice", slice);
        cmd.Parameters.Add(new NpgsqlParameter("room", NpgsqlDbType.Uuid) { Value = roomId });
        return await cmd.ExecuteScalarAsync(ct) is true;
    }
}
