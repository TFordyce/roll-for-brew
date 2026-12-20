using Microsoft.OpenApi;
using RollForBrew.Api;
using Npgsql;
using RollForBrew.Api.ActingAs;
using RollForBrew.Api.Admin;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Casting;
using RollForBrew.Api.Data;
using RollForBrew.Api.Draws;
using RollForBrew.Api.Health;
using RollForBrew.Api.Orders;
using RollForBrew.Api.Problems;
using RollForBrew.Api.ModifierAdjustments;
using RollForBrew.Api.Ratings;
using RollForBrew.Api.Reactions;
using RollForBrew.Api.RoomEntry;
using RollForBrew.Api.Rolls;
using RollForBrew.Api.RoundAdvance;
using RollForBrew.Api.RoundBackfill;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Api.RoundRecap;
using RollForBrew.Api.RoomView;
using RollForBrew.Api.Players;
using RollForBrew.Api.RoomReads;
using RollForBrew.Api.SpellCards;
using RollForBrew.Api.Stats;

var builder = WebApplication.CreateBuilder(args);

var baked = Path.Combine(AppContext.BaseDirectory, "schema-version.txt");
if (File.Exists(baked) && string.IsNullOrWhiteSpace(builder.Configuration["SCHEMA_VERSION"]))
    builder.Configuration["SCHEMA_VERSION"] = File.ReadAllText(baked).Trim();

var pg = builder.Configuration["POSTGRES_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(pg)) builder.Configuration["ConnectionStrings:Postgres"] = pg;

var corsOrigins = (builder.Configuration["CORS_ORIGINS"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.SetIsOriginAllowed(origin => CorsOrigins.IsAllowed(origin, corsOrigins)).AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddOpenApi(options =>
{
    // System.Text.Json's Web defaults enable AllowReadingFromString, which makes ASP.NET Core OpenAPI
    // emit ["integer", "string"] / ["number", "string"]. Strip the string union so generated TS types
    // emit pure `number` for int/long/decimal properties.
    options.AddSchemaTransformer((schema, _, _) =>
    {
        if (schema.Type is { } t
            && t.HasFlag(JsonSchemaType.String)
            && (t.HasFlag(JsonSchemaType.Integer) || t.HasFlag(JsonSchemaType.Number)))
        {
            schema.Type = t & ~JsonSchemaType.String;
            schema.Pattern = null;
        }
        return Task.CompletedTask;
    });
});
builder.Services.AddSupabaseJwt(builder.Configuration);
builder.Services.AddSingleton<NpgsqlDataSource>(sp =>
    RoomStore.BuildDataSource(sp.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings:Postgres not set")));
builder.Services.AddSingleton<RoomStore>();

var app = builder.Build();
app.UseProblemHandling();
app.UseStatusCodeProblems();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealth();
app.MapActingAs();
app.MapRatings();
app.MapOrders();
app.MapModifierAdjustments();
app.MapRoomEntry();
app.MapRoomView();
app.MapRoundAdvance();
app.MapRoundRecap();
app.MapRoundBackfill();
app.MapRoundCommands();
app.MapRolls();
app.MapDraws();
app.MapCasting();
app.MapSpellDice();
app.MapReactionWindows();
app.MapReactionCasts();
app.MapAdmin();
app.MapWhitelist();
app.MapPlayers();
app.MapRoomReads();
app.MapSpellCards();
app.MapStats();
app.Run();

public partial class Program;
