using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Data;
using RollForBrew.Api.Data.Schema;
using RollForBrew.Domain;

namespace RollForBrew.Api.Ratings;

public static class RatingRules
{
    private static void CheckScore(int? score, Refusal refusal)
    {
        if (score is null or < 1 or > 5) throw refusal.Exception();
    }

    private static Task<bool> WindowClosed(RfbDbContext db, RoundHeader round, CancellationToken ct) =>
        db.Rounds.AnyAsync(r => r.RoomId == round.RoomId && r.Status == "resolved" && r.ResolvedAt > round.ResolvedAt, ct);

    private static async Task<Guid> Upsert(StoreSession s, string sql, Guid key, string? brewer, string rater, int score, CancellationToken ct)
    {
        await using var cmd = new Npgsql.NpgsqlCommand(sql, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("a", key);
        if (brewer is not null) cmd.Parameters.AddWithValue("b", brewer);
        cmd.Parameters.AddWithValue("c", rater);
        cmd.Parameters.AddWithValue("d", score);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public static async Task<Guid> SubmitBrewRating(StoreSession s, Guid roundId, int? score, CancellationToken ct)
    {
        var rater = await s.CurrentPlayerId(ct: ct);
        CheckScore(score, Refusals.BrewRatingScoreOutOfRange);
        var db = s.Db;

        var round = await RoundHeader.Find(db, roundId, ct);
        if (round is null || round.Status != "resolved") throw Refusals.BrewRatingRoundNotRateable.Exception();
        if (!await db.RoundParticipants.AnyAsync(p => p.RoundId == roundId && p.PlayerId == rater, ct))
            throw Refusals.BrewRatingNotParticipant.Exception();
        if (round.BrewerId == rater) throw Refusals.BrewRatingSelf.Exception();

        var newerOwn = await (from r in db.Rounds
                              join p in db.RoundParticipants on r.Id equals p.RoundId
                              where p.PlayerId == rater && r.Status == "resolved"
                                    && (r.BrewerId == null || r.BrewerId != rater)
                                    && r.ResolvedAt > round.ResolvedAt
                              select r.Id).AnyAsync(ct);
        if (newerOwn) throw Refusals.BrewRatingNotMostRecent.Exception();
        if (await WindowClosed(db, round, ct)) throw Refusals.BrewRatingWindowClosed.Exception();

        return await Upsert(s, "insert into public.brew_ratings (round_id, brewer_id, rater_player_id, score) values (@a, @b, @c, @d) on conflict (round_id, rater_player_id) do update set score = excluded.score, updated_at = now() returning id", roundId, round.BrewerId, rater, score!.Value, ct);
    }

    public static async Task WithdrawBrewRating(StoreSession s, Guid roundId, CancellationToken ct)
    {
        var rater = await s.CurrentPlayerId(ct: ct);
        var db = s.Db;
        var round = await RoundHeader.Find(db, roundId, ct)
                    ?? throw Refusals.BrewRatingRoundNotRateable.Exception();
        if (await WindowClosed(db, round, ct)) throw Refusals.BrewRatingWindowClosed.Exception();
        await db.BrewRatings.Where(r => r.RoundId == roundId && r.RaterPlayerId == rater).ExecuteDeleteAsync(ct);
    }

    public static async Task<int?> MyBrewRating(StoreSession s, Guid roundId, CancellationToken ct)
    {
        var me = await s.CurrentPlayerId(ct: ct);
        return await s.Db.BrewRatings.AsNoTracking()
            .Where(r => r.RoundId == roundId && r.RaterPlayerId == me)
            .Select(r => (int?)r.Score).SingleOrDefaultAsync(ct);
    }

    public static async Task<Guid> RateSpellCard(StoreSession s, Guid cardId, int? score, CancellationToken ct)
    {
        var rater = await s.CurrentPlayerId(ct: ct);
        CheckScore(score, Refusals.CardRatingScoreOutOfRange);
        var db = s.Db;
        if (!await db.SpellCards.AnyAsync(c => c.Id == cardId, ct)) throw Refusals.CardNotFound.Exception();

        var eligible = await (from c in db.SpellCasts
                              join i in db.SpellDeckInstances on c.CardInstanceId equals i.Id
                              join r in db.Rounds on c.RoundId equals r.Id
                              join room in db.Rooms on r.RoomId equals room.Id
                              where c.CasterId == rater && !c.Negated && i.CardId == cardId
                                    && r.Status == "resolved" && !room.IsTest
                              select c.Id).AnyAsync(ct);
        if (!eligible) throw Refusals.CardRatingNoEligibleCast.Exception();

        return await Upsert(s, "insert into public.spell_card_ratings (card_id, rater_player_id, score) values (@a, @c, @d) on conflict (card_id, rater_player_id) do update set score = excluded.score, updated_at = now() returning id", cardId, null, rater, score!.Value, ct);
    }

    public static async Task WithdrawSpellCardRating(StoreSession s, Guid cardId, CancellationToken ct)
    {
        var rater = await s.CurrentPlayerId(ct: ct);
        await s.Db.SpellCardRatings.Where(r => r.CardId == cardId && r.RaterPlayerId == rater).ExecuteDeleteAsync(ct);
    }

    public static async Task<int?> MySpellCardRating(StoreSession s, Guid cardId, CancellationToken ct)
    {
        var me = await s.CurrentPlayerId(ct: ct);
        return await s.Db.SpellCardRatings.AsNoTracking()
            .Where(r => r.CardId == cardId && r.RaterPlayerId == me)
            .Select(r => (int?)r.Score).SingleOrDefaultAsync(ct);
    }
}
