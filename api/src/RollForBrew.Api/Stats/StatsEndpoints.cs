using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Problems;

namespace RollForBrew.Api.Stats;

/// <summary>Reads of the <c>stats_*</c> views (#663). The views stay in Postgres as read-only
/// projections of stored outcomes (ADR 0009); the API only reads them. They were readable by
/// every signed-in player, so these are too. <c>window</c> is <c>all_time</c> (the default) or
/// <c>last_30_days</c>.</summary>
public static class StatsEndpoints
{
    public sealed record CupsMadeEntry(string PlayerId, string? DisplayName, string Email, long CupsMade);
    public sealed record RoundsLostEntry(string PlayerId, string? DisplayName, string Email, long RoundsLost);
    public sealed record LossPercentageEntry(string PlayerId, string? DisplayName, string Email, long RoundsPlayed, long RoundsLost, decimal LossPercentage);
    public sealed record ModifierPeakEntry(string PlayerId, string? DisplayName, string Email, long PeakModifier);
    public sealed record RoomHistoryEntry(Guid RoomId, DateOnly? Date, long ResolvedRoundCount);
    public sealed record RoomRoundEntry(
        Guid RoundId, DateTime? ResolvedAt, int CupsMade,
        string StarterId, string? StarterDisplayName, string StarterEmail,
        string BrewerId, string? BrewerDisplayName, string BrewerEmail,
        bool HasProxyRoll, bool Backfilled);
    public sealed record RoomAdjustmentEntry(
        Guid AdjustmentId, DateTime? CreatedAt, int Delta, string Reason,
        string ActorId, string? ActorDisplayName, string ActorEmail,
        string TargetId, string? TargetDisplayName, string TargetEmail);
    public sealed record BrewRatingAverageResponse(decimal? AverageScore);

    public static IEndpointRouteBuilder MapStats(this IEndpointRouteBuilder app)
    {
        app.MapGet("/stats/cups-made", async ([FromQuery] string? window, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var allTime = AllTime(window);
            return Results.Ok(await store.Read(http.GetCaller(), s => (allTime
                    ? s.Db.StatsCupsMadeAllTimes.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.CupsMade })
                    : s.Db.StatsCupsMadeLast30Days.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.CupsMade }))
                .OrderByDescending(r => r.CupsMade).ThenBy(r => r.PlayerId)
                .Select(r => new CupsMadeEntry(r.PlayerId!, r.DisplayName, r.Email!, r.CupsMade ?? 0))
                .ToListAsync(ct), ct));
        }).Produces<List<CupsMadeEntry>>().WithName("getCupsMadeLeaderboard");

        app.MapGet("/stats/rounds-lost", async ([FromQuery] string? window, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var allTime = AllTime(window);
            return Results.Ok(await store.Read(http.GetCaller(), s => (allTime
                    ? s.Db.StatsRoundsLostAllTimes.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.RoundsLost })
                    : s.Db.StatsRoundsLostLast30Days.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.RoundsLost }))
                .OrderBy(r => r.RoundsLost).ThenBy(r => r.PlayerId)
                .Select(r => new RoundsLostEntry(r.PlayerId!, r.DisplayName, r.Email!, r.RoundsLost ?? 0))
                .ToListAsync(ct), ct));
        }).Produces<List<RoundsLostEntry>>().WithName("getRoundsLostLeaderboard");

        app.MapGet("/stats/loss-percentage", async ([FromQuery] string? window, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var allTime = AllTime(window);
            return Results.Ok(await store.Read(http.GetCaller(), s => (allTime
                    ? s.Db.StatsLossPercentageAllTimes.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.RoundsPlayed, r.RoundsLost, r.LossPercentage })
                    : s.Db.StatsLossPercentageLast30Days.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.RoundsPlayed, r.RoundsLost, r.LossPercentage }))
                .OrderBy(r => r.LossPercentage).ThenBy(r => r.PlayerId)
                .Select(r => new LossPercentageEntry(r.PlayerId!, r.DisplayName, r.Email!, r.RoundsPlayed ?? 0, r.RoundsLost ?? 0, r.LossPercentage ?? 0))
                .ToListAsync(ct), ct));
        }).Produces<List<LossPercentageEntry>>().WithName("getLossPercentageLeaderboard");

        app.MapGet("/stats/modifier-peak", async ([FromQuery] string? window, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var allTime = AllTime(window);
            return Results.Ok(await store.Read(http.GetCaller(), s => (allTime
                    ? s.Db.StatsModifierPeakAllTimes.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.PeakModifier })
                    : s.Db.StatsModifierPeakLast30Days.AsNoTracking().Select(r => new { r.PlayerId, r.DisplayName, r.Email, r.PeakModifier }))
                .OrderByDescending(r => r.PeakModifier).ThenBy(r => r.PlayerId)
                .Select(r => new ModifierPeakEntry(r.PlayerId!, r.DisplayName, r.Email!, r.PeakModifier ?? 0))
                .ToListAsync(ct), ct));
        }).Produces<List<ModifierPeakEntry>>().WithName("getModifierPeakLeaderboard");

        app.MapGet("/stats/rooms", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => s.Db.StatsRoomHistories.AsNoTracking()
                .OrderByDescending(r => r.Date)
                .Select(r => new RoomHistoryEntry(r.RoomId!.Value, r.Date, r.ResolvedRoundCount ?? 0))
                .ToListAsync(ct), ct)))
            .Produces<List<RoomHistoryEntry>>().WithName("getRoomHistory");

        app.MapGet("/stats/rooms/{roomId:guid}/rounds", async (Guid roomId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => s.Db.StatsRoomRounds.AsNoTracking()
                .Where(r => r.RoomId == roomId)
                .OrderByDescending(r => r.ResolvedAt)
                .Select(r => new RoomRoundEntry(r.RoundId!.Value, r.ResolvedAt, r.CupsMade ?? 0,
                    r.StarterId!, r.StarterDisplayName, r.StarterEmail!, r.BrewerId!, r.BrewerDisplayName, r.BrewerEmail!,
                    r.HasProxyRoll ?? false, r.Backfilled ?? false))
                .ToListAsync(ct), ct)))
            .Produces<List<RoomRoundEntry>>().WithName("getRoomRounds");

        app.MapGet("/stats/rooms/{roomId:guid}/adjustments", async (Guid roomId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => s.Db.StatsRoomAdjustments.AsNoTracking()
                .Where(r => r.RoomId == roomId)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new RoomAdjustmentEntry(r.AdjustmentId!.Value, r.CreatedAt, r.Delta ?? 0, r.Reason!,
                    r.ActorId!, r.ActorDisplayName, r.ActorEmail!, r.TargetId!, r.TargetDisplayName, r.TargetEmail!))
                .ToListAsync(ct), ct)))
            .Produces<List<RoomAdjustmentEntry>>().WithName("getRoomAdjustments");

        app.MapGet("/stats/brew-rating/{playerId}", async (string playerId, [FromQuery] string? window, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var allTime = AllTime(window);
            return Results.Ok(new BrewRatingAverageResponse(await store.Read(http.GetCaller(), s => (allTime
                    ? s.Db.StatsBrewRatingAllTimes.AsNoTracking().Where(r => r.PlayerId == playerId).Select(r => r.AverageScore)
                    : s.Db.StatsBrewRatingLast30Days.AsNoTracking().Where(r => r.PlayerId == playerId).Select(r => r.AverageScore))
                .SingleOrDefaultAsync(ct), ct)));
        }).Produces<BrewRatingAverageResponse>().WithName("getBrewRatingAverage");

        return app;
    }

    private static bool AllTime(string? window) => window switch
    {
        null or "all_time" => true,
        "last_30_days" => false,
        _ => throw new ProblemException("stats_window_invalid", ProblemClass.Input, "The window must be all_time or last_30_days."),
    };
}
