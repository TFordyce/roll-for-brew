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
