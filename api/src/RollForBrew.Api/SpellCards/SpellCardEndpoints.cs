using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.Problems;

namespace RollForBrew.Api.SpellCards;

/// <summary>Spell card reads (#663): the catalog (readable by every signed-in player), the Test
/// Room's in-deck cards (get_in_deck_spell_cards: admin, Test Room only) and a player's Spell
/// Collection (get_player_spell_collection). Each list is ordered by tier, then name.</summary>
public static class SpellCardEndpoints
{
    public sealed record CatalogCardResponse(Guid CardId, string Name, string Tier, string Edition);
    public sealed record InDeckCardResponse(Guid CardId, string Name, string Tier, string Target, string CastingTime, string Edition);
    public sealed record CollectionCardResponse(
        Guid CardId, string Name, string? CastingTime, string? Target, string Tier, string? EffectText,
        int DrawCount, int? MyRating, bool IsCastEligible);

    public static IEndpointRouteBuilder MapSpellCards(this IEndpointRouteBuilder app)
    {
        app.MapGet("/spell-cards", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => s.Db.SpellCards.AsNoTracking()
                .OrderBy(c => c.Tier).ThenBy(c => c.Name)
                .Select(c => new CatalogCardResponse(c.Id, c.Name, c.Tier, c.Edition))
                .ToListAsync(ct), ct)))
            .Produces<List<CatalogCardResponse>>().WithName("getSpellCardCatalog");

        app.MapGet("/rooms/{roomId:guid}/in-deck-spell-cards", async (Guid roomId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), async s =>
            {
                // No room argument: the real caller, never an Acting As target.
                var me = await s.CurrentPlayerId(ct: ct);
                if (!await s.Db.Players.AnyAsync(p => p.Id == me && p.IsAdmin, ct))
                    throw new ProblemException("admin_required_in_deck_cards", ProblemClass.Auth, "Only an admin can list the in-deck cards.");
                if (!await s.Db.Rooms.AnyAsync(r => r.Id == roomId && r.IsTest, ct))
                    throw new ProblemException("in_deck_cards_test_room_only", ProblemClass.State, "The in-deck cards are listed only for the Test Room.");
                return await (from i in s.Db.SpellDeckInstances.AsNoTracking()
                              join c in s.Db.SpellCards on i.CardId equals c.Id
                              where i.Location == "in_deck"
                              orderby c.Tier, c.Name
                              select new InDeckCardResponse(c.Id, c.Name, c.Tier, c.Target, c.CastingTime, c.Edition)).ToListAsync(ct);
            }, ct)))
            .Produces<List<InDeckCardResponse>>().WithName("getInDeckSpellCards");

        app.MapGet("/players/{playerId}/spell-collection", async (string playerId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), s => Collection(s, playerId, ct), ct)))
            .Produces<List<CollectionCardResponse>>().WithName("getPlayerSpellCollection");

        return app;
    }

    /// <summary>get_player_spell_collection. A card's details show only once the player has drawn
    /// it; Test Players' draws never count. <c>MyRating</c> is the viewer's own rating, and
    /// <c>IsCastEligible</c> is true only on the viewer's own collection, for a card they cast
    /// un-negated in a resolved round of a real room (the rate-a-card rule).</summary>
    private static async Task<List<CollectionCardResponse>> Collection(StoreSession s, string playerId, CancellationToken ct)
    {
        var db = s.Db;
        var me = await s.CurrentPlayerId(ct: ct);

        var draws = await (from d in db.SpellDraws.AsNoTracking()
                           join i in db.SpellDeckInstances on d.CardInstanceId equals i.Id
                           join p in db.Players on d.PlayerId equals p.Id
                           where d.PlayerId == playerId && !p.IsTest
                           group i by i.CardId into g
                           select new { CardId = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.CardId, g => g.Count, ct);

        var ratings = await db.SpellCardRatings.AsNoTracking().Where(r => r.RaterPlayerId == me)
            .ToDictionaryAsync(r => r.CardId, r => r.Score, ct);

        var eligible = playerId == me
            ? (await (from c in db.SpellCasts.AsNoTracking()
                      join i in db.SpellDeckInstances on c.CardInstanceId equals i.Id
                      join r in db.Rounds on c.RoundId equals r.Id
                      join room in db.Rooms on r.RoomId equals room.Id
                      where c.CasterId == me && !c.Negated && r.Status == "resolved" && !room.IsTest
                      select i.CardId).Distinct().ToListAsync(ct)).ToHashSet()
            : [];

        var cards = await db.SpellCards.AsNoTracking().OrderBy(c => c.Tier).ThenBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.CastingTime, c.Target, c.Tier, c.EffectText }).ToListAsync(ct);

        return [.. cards.Select(c =>
        {
            var drawn = draws.GetValueOrDefault(c.Id);
            return new CollectionCardResponse(c.Id, c.Name,
                drawn > 0 ? c.CastingTime : null, drawn > 0 ? c.Target : null, c.Tier, drawn > 0 ? c.EffectText : null,
                drawn, ratings.TryGetValue(c.Id, out var score) ? score : null, eligible.Contains(c.Id));
        })];
    }
}
