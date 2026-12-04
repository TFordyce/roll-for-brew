using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Data.Schema;
using RollForBrew.Api.Problems;

namespace RollForBrew.Api.Players;

/// <summary>Player reads and the two own-row settings writes (#663). RLS let every signed-in
/// player read <c>players</c> and <c>usual_drinks</c>, and only their own
/// <c>player_settings</c>. A write is always the caller's own row: the RLS check was
/// <c>current_player_id()</c> with no round or room, which is the real caller.</summary>
public static class PlayerEndpoints
{
    public sealed record PlayerResponse(string Id, string? DisplayName, string Email, string? AvatarUrl, bool IsAdmin, bool IsTest);
    public sealed record UsualDrinkResponse(string DrinkType, string Milk, string Sugar, bool Decaf);
    public sealed record SetUsualDrinkRequest(string? Milk, string? Sugar, bool? Decaf);
    public sealed record SettingsResponse(string? RollInputMode);
    public sealed record SetSettingsRequest(string? RollInputMode);

    public static readonly string[] DrinkTypes = ["tea", "coffee"];
    public static readonly string[] MilkOptions = ["Dairy", "Oat", "Soy", "None"];
    public static readonly string[] SugarOptions = ["None", "Sprinkle", "Half Tsp", "1 Tsp", "1.5 Tsp", "2 Tsp", "3 Tsp"];
    public static readonly string[] RollInputModes = ["in_app_only", "manual_only", "both"];

    public static IEndpointRouteBuilder MapPlayers(this IEndpointRouteBuilder app)
    {
        app.MapGet("/players/{playerId}", async (string playerId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var player = await store.Read(http.GetCaller(), s => Players(s.Db).Where(p => p.Id == playerId).SingleOrDefaultAsync(ct), ct)
                ?? throw new ProblemException("player_not_found", ProblemClass.Missing, "Player not found.");
            return Results.Ok(player);
        }).Produces<PlayerResponse>().WithName("getPlayer");

        app.MapGet("/players", async ([FromQuery] bool? isTest, [FromQuery] string[]? ids, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var rows = await store.Read(http.GetCaller(), s =>
            {
                var q = s.Db.Players.AsNoTracking();
                if (isTest is { } t) q = q.Where(p => p.IsTest == t);
                if (ids is { Length: > 0 }) q = q.Where(p => ids.Contains(p.Id));
                return Players(q.OrderBy(p => p.DisplayName).ThenBy(p => p.Email)).ToListAsync(ct);
            }, ct);
            return Results.Ok(rows);
        }).Produces<List<PlayerResponse>>().WithName("listPlayers");

        app.MapGet("/players/{playerId}/usual-drinks", async (string playerId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => s.Db.UsualDrinks.AsNoTracking()
                .Where(u => u.PlayerId == playerId)
                .OrderBy(u => u.DrinkType)
                .Select(u => new UsualDrinkResponse(u.DrinkType, u.Milk, u.Sugar, u.Decaf))
                .ToListAsync(ct), ct)))
            .Produces<List<UsualDrinkResponse>>().WithName("getUsualDrinks");

        app.MapPut("/me/usual-drinks/{drinkType}", async (string drinkType, SetUsualDrinkRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            if (!DrinkTypes.Contains(drinkType)) throw Invalid("usual_drink_type_invalid", "The drink type must be tea or coffee.");
            if (body.Milk is null || !MilkOptions.Contains(body.Milk)) throw Invalid("usual_drink_milk_invalid", "The milk is not one of the options.");
            if (body.Sugar is null || !SugarOptions.Contains(body.Sugar)) throw Invalid("usual_drink_sugar_invalid", "The sugar is not one of the options.");
            await store.Filler(http.GetCaller(), async s =>
            {
                var me = await s.CurrentPlayerId(ct: ct);
                return await s.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    insert into public.usual_drinks (player_id, drink_type, milk, sugar, decaf, updated_at)
                    values ({me}, {drinkType}, {body.Milk}, {body.Sugar}, {body.Decaf ?? false}, now())
                    on conflict (player_id, drink_type) do update
                      set milk = excluded.milk, sugar = excluded.sugar, decaf = excluded.decaf, updated_at = excluded.updated_at
                    """, ct);
            }, ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithName("setMyUsualDrink");

        app.MapGet("/me/settings", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new SettingsResponse(await store.Read(http.GetCaller(), async s =>
            {
                var me = await s.CurrentPlayerId(ct: ct);
                return await s.Db.PlayerSettings.AsNoTracking().Where(p => p.PlayerId == me)
                    .Select(p => p.RollInputMode).SingleOrDefaultAsync(ct);
            }, ct))))
            .Produces<SettingsResponse>().WithName("getMySettings");

        app.MapPut("/me/settings", async (SetSettingsRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            if (body.RollInputMode is null || !RollInputModes.Contains(body.RollInputMode))
                throw Invalid("roll_input_mode_invalid", "The roll input mode is not one of the options.");
            await store.Filler(http.GetCaller(), async s =>
            {
                var me = await s.CurrentPlayerId(ct: ct);
                return await s.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    insert into public.player_settings (player_id, roll_input_mode, updated_at) values ({me}, {body.RollInputMode}, now())
                    on conflict (player_id) do update set roll_input_mode = excluded.roll_input_mode, updated_at = excluded.updated_at
                    """, ct);
            }, ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithName("setMySettings");

        return app;
    }

    private static IQueryable<PlayerResponse> Players(IQueryable<Player> q) =>
        q.Select(p => new PlayerResponse(p.Id, p.DisplayName, p.Email, p.AvatarUrl, p.IsAdmin, p.IsTest));

    private static IQueryable<PlayerResponse> Players(RfbDbContext db) => Players(db.Players.AsNoTracking());

    private static ProblemException Invalid(string code, string title) => new(code, ProblemClass.Input, title);
}
