using Microsoft.EntityFrameworkCore;

namespace RollForBrew.Api.Data;

/// <summary>The few <c>rounds</c> columns the Filler rules check, read without the trace and
/// summary jsonb a whole <see cref="Schema.Round"/> would carry.</summary>
public sealed record RoundHeader(Guid Id, Guid RoomId, string Status, DateTime StartedAt, DateTime? ResolvedAt, string? BrewerId)
{
    public static Task<RoundHeader?> Find(RfbDbContext db, Guid roundId, CancellationToken ct) =>
        db.Rounds.AsNoTracking().Where(r => r.Id == roundId)
            .Select(r => new RoundHeader(r.Id, r.RoomId, r.Status, r.StartedAt, r.ResolvedAt, r.BrewerId))
            .SingleOrDefaultAsync(ct);
}
