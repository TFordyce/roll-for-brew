using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Api.Draws;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#672: the Draw Redirect rules, ported from SQL, under concurrent draws. A Stale Biscuit draw
/// locks the mark's cast row <c>for update</c> and looks again when a concurrent draw spent it while it
/// waited; a Marked for Brew crit locks both draw slots and re-reads the mark.</summary>
public class DrawRedirectsDbTests
{
    [Fact]
    public async Task A_draw_waiting_on_a_mark_another_draw_spends_takes_the_next_live_mark()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c);
        await w.Round(room, b, "closed", minutesAgo: 10, a, b, c);
        var older = await w.Mark(room, prev, b, a, "next_draw");
        var newer = await w.Mark(room, prev, c, a, "next_draw");
        var first = await w.Instance("Lucky Sip");
        var store = new RoomStore(RoomStore.BuildDataSource(w.Db.ApiConnectionString));

        var landed = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var t1 = store.Filler(a.Caller, async s =>
        {
            var swap = await DrawRedirects.LandDrawnInstance(s, a.PlayerId, first, "nat20", default);
            landed.SetResult();
            await release.Task;
            return swap;
        });
        await landed.Task;

        // T1 has spent the older mark but not committed: T2 reads it as live and waits on its row lock.
        var t2 = store.Filler(a.Caller, s => DrawRedirects.LockNextDrawMark(s, a.PlayerId, default));
        await WaitForLockWait(w.Db);
        Assert.False(t2.IsCompleted);

        release.SetResult();
        Assert.False(await t1);
        var mark = await t2;
        Assert.Equal(newer, mark?.SourceCastId);
        Assert.Equal(c.PlayerId, mark?.BeneficiaryId);
        Assert.Equal("redirected", await w.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{older}'"));
        Assert.Equal(b.PlayerId, await w.Db.Scalar<string>($"select held_by_player from public.spell_deck_instances where id = '{first}'"));
    }

    [Fact]
    public async Task Two_crits_racing_for_one_Marked_for_Brew_mark_spend_it_once()
    {
        var w = await World.Create();
        var (a, b, c) = (await w.User("pa"), await w.User("pb"), await w.User("pc"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c);
        var round = await w.Round(room, b, "closed", minutesAgo: 10, a, b, c);
        var mark = await w.Mark(room, prev, b, a, "next_crit");
        var store = new RoomStore(RoomStore.BuildDataSource(w.Db.ApiConnectionString));

        // B's own draw slot is held by an open transaction: A's crit, which would land on B, waits for it.
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var t1 = store.Filler(b.Caller, async s =>
        {
            await DrawRedirects.RecordCritDraw(s, round, b.PlayerId, "nat20", default);
            holding.SetResult();
            await release.Task;
            return true;
        });
        await holding.Task;

        var t2 = store.Filler(a.Caller, async s => await DrawRedirects.ApplyCritRedirect(s, round, a.PlayerId, default));
        await WaitForLockWait(w.Db);
        Assert.False(t2.IsCompleted);

        release.SetResult();
        await t1;
        // Re-read under the locks: B now has a draw this round, so the mark fizzles and A keeps the crit.
        Assert.Equal(a.PlayerId, await t2);
        Assert.Equal("fizzled", await w.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{mark}'"));

        // A retry of the same crit answers the same and spends nothing more.
        Assert.Equal(a.PlayerId, await store.Filler(a.Caller, s => DrawRedirects.ApplyCritRedirect(s, round, a.PlayerId, default)));
    }

    [Fact]
    public async Task A_crit_goes_to_the_marks_caster_once_fizzles_when_the_caster_has_a_draw_and_ignores_an_unresolved_mark()
    {
        var w = await World.Create();
        var (a, b, c, d, e) = (await w.User("pa"), await w.User("pb"), await w.User("pc"), await w.User("pd"), await w.User("pe"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c, d, e);
        var round = await w.Round(room, b, "closed", minutesAgo: 10, a, b, c, d, e);
        var onA = await w.Mark(room, prev, b, a, "next_crit");
        var onC = await w.Mark(room, prev, d, c, "next_crit");
        var unresolved = await w.Mark(room, round, b, e, "next_crit"); // cast this round: never fires in it
        await w.Db.Execute($"insert into public.pending_spell_draws (round_id, player_id, trigger) values ('{round}', '{d.PlayerId}', 'nat20')");
        var store = new RoomStore(RoomStore.BuildDataSource(w.Db.ApiConnectionString));

        foreach (var p in new[] { a, a, c, e })
            await store.Filler(p.Caller, async s =>
            {
                await DrawRedirects.RecordCritDraw(s, round, p.PlayerId, "nat1", default);
                return true;
            });

        // A's crit is B's draw and spends the mark; A's second crit this round is a retry and answers B again,
        // so A gets no draw. D already had a draw, so C's mark fizzles and C keeps the crit. E's mark is from
        // this round, so E keeps theirs.
        Assert.Equal(
            string.Join(",", new[] { b, c, d, e }.Select(p => p.PlayerId).Order(StringComparer.Ordinal)),
            await w.Db.Scalar<string>($"select string_agg(player_id, ',' order by player_id collate \"C\") from public.pending_spell_draws where round_id = '{round}'"));
        Assert.Equal("redirected", await Outcome(w, onA));
        Assert.Equal("fizzled", await Outcome(w, onC));
        Assert.Null(await Outcome(w, unresolved));
    }

    [Fact]
    public async Task A_landed_card_follows_a_stale_biscuit_mark_fizzles_on_a_full_hand_and_otherwise_lands_with_the_drawer()
    {
        var w = await World.Create();
        var (a, b, c, d, e, f) = (await w.User("pa"), await w.User("pb"), await w.User("pc"), await w.User("pd"), await w.User("pe"), await w.User("pf"));
        var room = await w.Room();
        var prev = await w.Round(room, b, "resolved", minutesAgo: 60, a, b, c, d, e, f);
        var round = await w.Round(room, b, "closed", minutesAgo: 10, a, b, c, d, e, f);
        var onA = await w.Mark(room, prev, b, a, "next_draw");          // B's hand is empty: redirected
        var onC = await w.Mark(room, prev, d, c, "next_draw");          // D's hand is full: fizzled, C keeps the card
        var unresolved = await w.Mark(room, round, b, e, "next_draw");  // cast this round: not live yet
        await w.Instance("Lucky Sip", "held", d);
        await w.Instance("Sugar Rush", "pending_swap", d);
        var steady = await w.Instance("Steady Hand", "held", e);        // nat 1 with a card held: swapped out
        await w.Instance("Double Shot", "held", f);                     // nat 20 with a card held: keep-or-swap
        var store = new RoomStore(RoomStore.BuildDataSource(w.Db.ApiConnectionString));

        var draws = new (TestUser P, Guid I, string T)[]
        {
            (a, await w.Instance("Caffeinated Focus"), "nat20"),
            (c, await w.Instance("Sugar Rush"), "nat20"),
            (e, await w.Instance("Fortune's Flavour"), "nat1"),
            (f, await w.Instance("Milky Brew"), "nat20"),
            (a, await w.Instance("Boil Over"), "nat20"),   // the mark is spent: A keeps this one
        };
        var swaps = new List<bool>();
        foreach (var x in draws)
            swaps.Add(await store.Filler(x.P.Caller, s => DrawRedirects.LandDrawnInstance(s, x.P.PlayerId, x.I, x.T, default)));

        Assert.Equal([false, false, false, true, false], swaps);
        Assert.Equal([(b.PlayerId, "held"), (c.PlayerId, "held"), (e.PlayerId, "held"), (f.PlayerId, "pending_swap"), (a.PlayerId, "held")],
            await Task.WhenAll(draws.Select(x => Placement(w, x.I))));
        Assert.Equal((null, "in_deck"), await Placement(w, steady));
        Assert.Equal("redirected", await Outcome(w, onA));
        Assert.Equal("fizzled", await Outcome(w, onC));
        Assert.Null(await Outcome(w, unresolved));
        // Every draw is logged against whoever got the card, or the drawer when the mark fizzled.
        Assert.Equal(5L, await w.Db.Scalar<long>($"select count(*) from public.spell_draws where card_instance_id in ({string.Join(",", draws.Select(x => $"'{x.I}'"))})"));
        Assert.Equal(b.PlayerId, await w.Db.Scalar<string>($"select player_id from public.spell_draws where card_instance_id = '{draws[0].I}'"));
    }

    private static Task<string?> Outcome(World w, Guid mark) =>
        w.Db.Scalar<string>($"select cast_inputs ->> 'draw_redirect_outcome' from public.spell_casts where id = '{mark}'");

    private static async Task<(string?, string?)> Placement(World w, Guid instance) =>
        (await w.Db.Scalar<string>($"select held_by_player from public.spell_deck_instances where id = '{instance}'"),
         await w.Db.Scalar<string>($"select location from public.spell_deck_instances where id = '{instance}'"));

    private static async Task WaitForLockWait(TestDatabase db)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await db.Scalar<long>($"select count(*) from pg_stat_activity where datname = '{db.Name}' and wait_event_type = 'Lock'") > 0)
                return;
            await Task.Delay(50);
        }
        Assert.Fail("the second transaction never waited on a lock");
    }
}
