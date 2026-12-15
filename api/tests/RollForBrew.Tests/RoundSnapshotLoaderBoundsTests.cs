using System.Diagnostics;
using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Tests.Harness;
using Xunit.Abstractions;

namespace RollForBrew.Tests;

public class RoundSnapshotLoaderBoundsTests(ITestOutputHelper output) : IAsyncLifetime
{
    private TestDatabase _db = null!;
    private NpgsqlDataSource _ds = null!;
    private RoomStore _store = null!;
    private TestUser _alice = null!;
    private TestUser _bob = null!;

    public async Task InitializeAsync()
    {
        _db = await TestPostgres.CreateDatabase();
        _ds = RoomStore.BuildDataSource(_db.ApiConnectionString);
        _store = new RoomStore(_ds);
        _alice = await _db.AddUser("g-alice");
        _bob = await _db.AddUser("g-bob");
    }

    public async Task DisposeAsync()
    {
        await _ds.DisposeAsync();
        await _db.DisposeAsync();
    }

    private Caller Caller => _alice.Caller;

    private async Task<Guid> AnyCardId() =>
        await _db.Scalar<Guid>("select id from public.spell_cards order by id limit 1");

    [Fact]
    public async Task Excludes_expired_carried_effects_and_keeps_live_ones()
    {
        var card = await AnyCardId();
        var oldRoom = Guid.NewGuid();
        var midRoom = Guid.NewGuid();
        var nowRoom = Guid.NewGuid();
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var r3 = Guid.NewGuid();
        var nowRound = Guid.NewGuid();
        var instExpired = Guid.NewGuid();
        var instLive = Guid.NewGuid();
        var castExpired = Guid.NewGuid();
        var castLive = Guid.NewGuid();
        var effExpired = Guid.NewGuid();
        var effLive = Guid.NewGuid();

        await _db.Execute($$"""
            insert into public.rooms (id, date) values
              ('{{oldRoom}}', '2026-01-01'), ('{{midRoom}}', '2026-01-02'), ('{{nowRoom}}', '2026-01-03');
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at) values
              ('{{r1}}', '{{oldRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-01 09:00+00', '2026-01-01 09:05+00'),
              ('{{r2}}', '{{oldRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-01 10:00+00', '2026-01-01 10:05+00'),
              ('{{r3}}', '{{midRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-02 09:00+00', '2026-01-02 09:05+00'),
              ('{{nowRound}}', '{{nowRoom}}', '{{_alice.PlayerId}}', 'open', '2026-01-03 09:00+00', null);
            insert into public.round_participants (round_id, player_id) values
              ('{{r1}}', '{{_alice.PlayerId}}'), ('{{r2}}', '{{_alice.PlayerId}}'),
              ('{{r3}}', '{{_alice.PlayerId}}'), ('{{nowRound}}', '{{_alice.PlayerId}}');
            insert into public.spell_deck_instances (id, card_id, location) values
              ('{{instExpired}}', '{{card}}', 'in_deck'), ('{{instLive}}', '{{card}}', 'in_deck');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params) values
              ('{{castExpired}}', '{{r1}}', '{{_bob.PlayerId}}', '{{instExpired}}', '{{_alice.PlayerId}}', 'flat_modifier', '{"delta":2}'),
              ('{{castLive}}',    '{{r3}}', '{{_bob.PlayerId}}', '{{instLive}}',    '{{_alice.PlayerId}}', 'flat_modifier', '{"delta":2}');
            -- Expired: duration 2, Alice played r1, r2, r3 (3 elapsed >= 2).
            -- Live: duration 2, cast in r3, Alice played r3 (1 elapsed < 2 -> 1 remaining).
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, rounds_remaining) values
              ('{{effExpired}}', '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castExpired}}', '{{card}}', 'flat_modifier', 2),
              ('{{effLive}}',    '{{midRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castLive}}',    '{{card}}', 'flat_modifier', 2);
            """);

        var snap = await _store.Read(Caller, s => s.Load(nowRoom));

        Assert.DoesNotContain(snap.ActiveEffects, e => e.Id == effExpired);
        Assert.Contains(snap.ActiveEffects, e => e.Id == effLive);
        Assert.DoesNotContain(snap.SpellCasts, c => c.Id == castExpired);
        Assert.DoesNotContain(snap.Rounds, r => r.Id == r1 || r.Id == r2);
        Assert.DoesNotContain(snap.Rooms, rm => rm.Id == oldRoom);

        var live = ActiveEffects.AsOf(snap, nowRoom, nowRound);
        var only = Assert.Single(live);
        Assert.Equal(effLive, only.Id);
        Assert.Equal(1, only.RoundsRemaining);
    }

    [Fact]
    public async Task Handles_participated_rounds_after_cast_across_same_is_test_rooms()
    {
        var card = await AnyCardId();
        var castRoom = Guid.NewGuid();
        var otherPlayerRoom = Guid.NewGuid();
        var targetPlayedRoom = Guid.NewGuid();
        var nowRoom = Guid.NewGuid();
        var rCast = Guid.NewGuid();
        var rOther = Guid.NewGuid();
        var rTarget1 = Guid.NewGuid();
        var rNow = Guid.NewGuid();
        var instLive = Guid.NewGuid();
        var instExpired = Guid.NewGuid();
        var castLive = Guid.NewGuid();
        var castExpired = Guid.NewGuid();
        var effLive = Guid.NewGuid();
        var effExpired = Guid.NewGuid();

        await _db.Execute($$"""
            insert into public.rooms (id, date) values
              ('{{castRoom}}', '2026-01-01'), ('{{otherPlayerRoom}}', '2026-01-02'),
              ('{{targetPlayedRoom}}', '2026-01-03'), ('{{nowRoom}}', '2026-01-04');
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at) values
              ('{{rCast}}',    '{{castRoom}}',         '{{_alice.PlayerId}}', 'resolved', '2026-01-01 09:00+00', '2026-01-01 09:05+00'),
              ('{{rOther}}',   '{{otherPlayerRoom}}',  '{{_bob.PlayerId}}',   'resolved', '2026-01-02 09:00+00', '2026-01-02 09:05+00'),
              ('{{rTarget1}}', '{{targetPlayedRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-03 09:00+00', '2026-01-03 09:05+00'),
              ('{{rNow}}',     '{{nowRoom}}',          '{{_alice.PlayerId}}', 'open',     '2026-01-04 09:00+00', null);
            insert into public.round_participants (round_id, player_id) values
              ('{{rCast}}',    '{{_alice.PlayerId}}'),
              ('{{rOther}}',   '{{_bob.PlayerId}}'),
              ('{{rTarget1}}', '{{_alice.PlayerId}}'),
              ('{{rNow}}',     '{{_alice.PlayerId}}');
            insert into public.spell_deck_instances (id, card_id, location) values
              ('{{instLive}}', '{{card}}', 'in_deck'), ('{{instExpired}}', '{{card}}', 'in_deck');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params) values
              ('{{castLive}}',    '{{rCast}}', '{{_bob.PlayerId}}', '{{instLive}}',    '{{_alice.PlayerId}}', 'draw_redirect', '{"trigger":"next_crit","participated_rounds_after_cast":2}'),
              ('{{castExpired}}', '{{rCast}}', '{{_bob.PlayerId}}', '{{instExpired}}', '{{_alice.PlayerId}}', 'draw_redirect', '{"trigger":"next_crit","participated_rounds_after_cast":1}');
            -- Alice participated in rCast (does not count for after_cast) and rTarget1 (1 round after cast).
            -- Bob's rOther sits between rCast and rTarget1; firstAfter must still yield 1 elapsed.
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params) values
              ('{{effLive}}',    '{{castRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castLive}}',    '{{card}}', 'draw_redirect', '{"trigger":"next_crit","participated_rounds_after_cast":2}'),
              ('{{effExpired}}', '{{castRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castExpired}}', '{{card}}', 'draw_redirect', '{"trigger":"next_crit","participated_rounds_after_cast":1}');
            """);

        var snap = await _store.Read(Caller, s => s.Load(nowRoom));

        Assert.DoesNotContain(snap.ActiveEffects, e => e.Id == effExpired);
        Assert.Contains(snap.ActiveEffects, e => e.Id == effLive);
        Assert.DoesNotContain(snap.Rounds, r => r.Id == rOther);

        var live = ActiveEffects.AsOf(snap, nowRoom, rNow);
        var only = Assert.Single(live);
        Assert.Equal(effLive, only.Id);
        Assert.Equal(1, only.RoundsRemaining);
    }

    [Fact]
    public async Task Excludes_dispelled_ended_negated_consumed_and_spent_courage_token_effects_while_keeping_marks_consumed_this_room()
    {
        var card = await AnyCardId();
        var oldRoom = Guid.NewGuid();
        var nowRoom = Guid.NewGuid();
        var rOld = Guid.NewGuid();
        var rNow = Guid.NewGuid();

        var instDispelled = Guid.NewGuid();
        var instDispel = Guid.NewGuid();
        var instEnded = Guid.NewGuid();
        var instNegated = Guid.NewGuid();
        var instConsumedDraw = Guid.NewGuid();
        var instConsumedOldRound = Guid.NewGuid();
        var instConsumedNowRound = Guid.NewGuid();
        var instCourage = Guid.NewGuid();
        var instCourageSpend = Guid.NewGuid();

        var castDispelled = Guid.NewGuid();
        var castDispel = Guid.NewGuid();
        var castEnded = Guid.NewGuid();
        var castNegated = Guid.NewGuid();
        var castConsumedDraw = Guid.NewGuid();
        var castConsumedOldRound = Guid.NewGuid();
        var castConsumedNowRound = Guid.NewGuid();
        var castCourage = Guid.NewGuid();
        var castCourageSpend = Guid.NewGuid();

        var effDispelled = Guid.NewGuid();
        var effEnded = Guid.NewGuid();
        var effNegated = Guid.NewGuid();
        var effConsumedDraw = Guid.NewGuid();
        var effConsumedOldRound = Guid.NewGuid();
        var effConsumedNowRound = Guid.NewGuid();
        var effCourage = Guid.NewGuid();

        await _db.Execute($$"""
            insert into public.rooms (id, date) values ('{{oldRoom}}', '2026-01-01'), ('{{nowRoom}}', '2026-01-02');
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at) values
              ('{{rOld}}', '{{oldRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-01 09:00+00', '2026-01-01 09:05+00'),
              ('{{rNow}}', '{{nowRoom}}', '{{_alice.PlayerId}}', 'closed',   '2026-01-02 09:00+00', null);
            insert into public.round_participants (round_id, player_id) values
              ('{{rOld}}', '{{_alice.PlayerId}}'), ('{{rNow}}', '{{_alice.PlayerId}}');
            insert into public.spell_deck_instances (id, card_id, location) values
              ('{{instDispelled}}', '{{card}}', 'in_deck'), ('{{instDispel}}', '{{card}}', 'in_deck'),
              ('{{instEnded}}', '{{card}}', 'in_deck'),
              ('{{instNegated}}', '{{card}}', 'in_deck'), ('{{instConsumedDraw}}', '{{card}}', 'in_deck'),
              ('{{instConsumedOldRound}}', '{{card}}', 'in_deck'), ('{{instConsumedNowRound}}', '{{card}}', 'in_deck'),
              ('{{instCourage}}', '{{card}}', 'in_deck'), ('{{instCourageSpend}}', '{{card}}', 'in_deck');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, negated, cast_inputs) values
              ('{{castDispelled}}',        '{{rOld}}', '{{_bob.PlayerId}}',   '{{instDispelled}}',        '{{_alice.PlayerId}}', 'flat_modifier', '{}', false, null),
              ('{{castDispel}}',           '{{rOld}}', '{{_alice.PlayerId}}', '{{instDispel}}',           '{{_alice.PlayerId}}', 'dispel',        '{"ended_effect_id":"{{effDispelled}}"}', false, null),
              ('{{castEnded}}',            '{{rOld}}', '{{_bob.PlayerId}}',   '{{instEnded}}',            '{{_alice.PlayerId}}', 'flat_modifier', '{}', false, null),
              ('{{castNegated}}',          '{{rOld}}', '{{_bob.PlayerId}}',   '{{instNegated}}',          '{{_alice.PlayerId}}', 'flat_modifier', '{}', true,  null),
              ('{{castConsumedDraw}}',     '{{rOld}}', '{{_bob.PlayerId}}',   '{{instConsumedDraw}}',     '{{_alice.PlayerId}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', false, '{"consumed_by_draw":"00000000-0000-4000-8000-000000000099"}'),
              ('{{castConsumedOldRound}}', '{{rOld}}', '{{_bob.PlayerId}}',   '{{instConsumedOldRound}}', '{{_alice.PlayerId}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', false, '{"consumed_by_round":"{{rOld}}"}'),
              ('{{castConsumedNowRound}}', '{{rOld}}', '{{_bob.PlayerId}}',   '{{instConsumedNowRound}}', '{{_alice.PlayerId}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', false, '{"consumed_by_round":"{{rNow}}","draw_redirect_outcome":"redirected"}'),
              ('{{castCourage}}',          '{{rOld}}', '{{_bob.PlayerId}}',   '{{instCourage}}',          '{{_alice.PlayerId}}', 'courage_token', '{"participated_rounds_from_cast":3}', false, null),
              ('{{castCourageSpend}}',     '{{rOld}}', '{{_alice.PlayerId}}', '{{instCourageSpend}}',     '{{_alice.PlayerId}}', 'dice_modifier', '{"dice":"1d6"}', false, '{"courage_token_cast_id":"{{castCourage}}"}');
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining, ended_in_round_id) values
              ('{{effDispelled}}',        '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castDispelled}}',        '{{card}}', 'flat_modifier', '{}', 5, null),
              ('{{effEnded}}',            '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castEnded}}',            '{{card}}', 'flat_modifier', '{}', 5, '{{rOld}}'),
              ('{{effNegated}}',          '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castNegated}}',          '{{card}}', 'flat_modifier', '{}', 5, null),
              ('{{effConsumedDraw}}',     '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castConsumedDraw}}',     '{{card}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', null, null),
              ('{{effConsumedOldRound}}', '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castConsumedOldRound}}', '{{card}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', null, null),
              ('{{effConsumedNowRound}}', '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castConsumedNowRound}}', '{{card}}', 'draw_redirect', '{"participated_rounds_after_cast":5}', null, null),
              ('{{effCourage}}',          '{{oldRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castCourage}}',          '{{card}}', 'courage_token', '{"participated_rounds_from_cast":3}', null, null);
            """);

        var snap = await _store.Read(Caller, s => s.Load(nowRoom));

        Assert.Empty(snap.ActiveEffects);
        Assert.DoesNotContain(snap.SpellCasts, c => c.Id == castDispelled || c.Id == castDispel || c.Id == castEnded
            || c.Id == castNegated || c.Id == castConsumedDraw || c.Id == castConsumedOldRound
            || c.Id == castCourage || c.Id == castCourageSpend);
        // A draw_redirect mark consumed in the current room must still be in SpellCasts for Phase6HeistsAndMarks.
        Assert.Contains(snap.SpellCasts, c => c.Id == castConsumedNowRound);
        Assert.Contains(snap.DeckInstances, d => d.Id == instConsumedNowRound);
    }

    [Fact]
    public async Task Includes_unpaid_brew_debt_and_excludes_paid_brew_debt()
    {
        var card = await AnyCardId();
        var paidRoom = Guid.NewGuid();
        var unpaidRoom = Guid.NewGuid();
        var nowRoom = Guid.NewGuid();
        var iouPaid = Guid.NewGuid();
        var debtPaid = Guid.NewGuid();
        var iouUnpaid = Guid.NewGuid();
        var rNow = Guid.NewGuid();
        var instPaid = Guid.NewGuid();
        var instUnpaid = Guid.NewGuid();
        var castPaid = Guid.NewGuid();
        var castUnpaid = Guid.NewGuid();

        await _db.Execute($$"""
            insert into public.rooms (id, date) values
              ('{{paidRoom}}', '2026-01-01'), ('{{unpaidRoom}}', '2026-01-02'), ('{{nowRoom}}', '2026-01-03');
            insert into public.spell_deck_instances (id, card_id, location) values
              ('{{instPaid}}', '{{card}}', 'in_deck'), ('{{instUnpaid}}', '{{card}}', 'in_deck');
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at, brewer_id) values
              ('{{iouPaid}}',   '{{paidRoom}}',   '{{_alice.PlayerId}}', 'resolved', '2026-01-01 09:00+00', '2026-01-01 09:05+00', '{{_bob.PlayerId}}'),
              ('{{debtPaid}}',  '{{paidRoom}}',   '{{_alice.PlayerId}}', 'resolved', '2026-01-01 10:00+00', '2026-01-01 10:05+00', '{{_alice.PlayerId}}'),
              ('{{iouUnpaid}}', '{{unpaidRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-02 09:00+00', '2026-01-02 09:05+00', '{{_bob.PlayerId}}'),
              ('{{rNow}}',      '{{nowRoom}}',     '{{_alice.PlayerId}}', 'closed',   '2026-01-03 09:00+00', null, null);
            insert into public.round_participants (round_id, player_id) values
              ('{{iouPaid}}', '{{_alice.PlayerId}}'), ('{{iouPaid}}', '{{_bob.PlayerId}}'),
              ('{{debtPaid}}', '{{_alice.PlayerId}}'), ('{{debtPaid}}', '{{_bob.PlayerId}}'),
              ('{{iouUnpaid}}', '{{_alice.PlayerId}}'), ('{{iouUnpaid}}', '{{_bob.PlayerId}}'),
              ('{{rNow}}', '{{_alice.PlayerId}}'), ('{{rNow}}', '{{_bob.PlayerId}}');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params) values
              ('{{castPaid}}',   '{{iouPaid}}',   '{{_alice.PlayerId}}', '{{instPaid}}',   '{{_bob.PlayerId}}', 'tea_maker_override', '{"mode":"chosen","creates_brew_debt":true}'),
              ('{{castUnpaid}}', '{{iouUnpaid}}', '{{_alice.PlayerId}}', '{{instUnpaid}}', '{{_bob.PlayerId}}', 'tea_maker_override', '{"mode":"chosen","creates_brew_debt":true}');
            update public.rounds set brewer_source = 'brew_iou',  brewer_source_cast_id = '{{castPaid}}'   where id = '{{iouPaid}}';
            update public.rounds set brewer_source = 'brew_debt', brewer_source_cast_id = '{{castPaid}}'   where id = '{{debtPaid}}';
            update public.rounds set brewer_source = 'brew_iou',  brewer_source_cast_id = '{{castUnpaid}}' where id = '{{iouUnpaid}}';
            """);

        var snap = await _store.Read(Caller, s => s.Load(nowRoom));

        Assert.DoesNotContain(snap.Rounds, r => r.Id == iouPaid || r.Id == debtPaid);
        Assert.DoesNotContain(snap.SpellCasts, c => c.Id == castPaid);
        Assert.DoesNotContain(snap.Rooms, rm => rm.Id == paidRoom);

        Assert.Contains(snap.Rounds, r => r.Id == iouUnpaid);
        Assert.Contains(snap.SpellCasts, c => c.Id == castUnpaid);

        var res = Evaluator.Evaluate(snap, rNow, new NoDiceRoller());
        Assert.Equal("brewer", res.Outcome);
        Assert.Equal(_alice.PlayerId, res.BrewerId);
        Assert.Equal("brew_debt", res.BrewerSource);
    }

    [Fact]
    public async Task Isolates_test_room_and_real_rooms_for_carried_effects_and_brew_debts()
    {
        var card = await AnyCardId();
        var testRoom = Guid.NewGuid();
        var realRoom = Guid.NewGuid();
        var rTest = Guid.NewGuid();
        var rReal = Guid.NewGuid();
        var instEff = Guid.NewGuid();
        var instIou = Guid.NewGuid();
        var castEff = Guid.NewGuid();
        var castIou = Guid.NewGuid();
        var effTest = Guid.NewGuid();

        await _db.Execute($$"""
            insert into public.rooms (id, date, is_test) values
              ('{{testRoom}}', null, true), ('{{realRoom}}', '2026-01-02', false);
            insert into public.spell_deck_instances (id, card_id, location) values
              ('{{instEff}}', '{{card}}', 'in_deck'), ('{{instIou}}', '{{card}}', 'in_deck');
            insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at, brewer_id) values
              ('{{rTest}}', '{{testRoom}}', '{{_alice.PlayerId}}', 'resolved', '2026-01-01 09:00+00', '2026-01-01 09:05+00', '{{_bob.PlayerId}}'),
              ('{{rReal}}', '{{realRoom}}', '{{_alice.PlayerId}}', 'open',     '2026-01-02 09:00+00', null, null);
            insert into public.round_participants (round_id, player_id) values
              ('{{rTest}}', '{{_alice.PlayerId}}'), ('{{rTest}}', '{{_bob.PlayerId}}'),
              ('{{rReal}}', '{{_alice.PlayerId}}'), ('{{rReal}}', '{{_bob.PlayerId}}');
            insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params) values
              ('{{castEff}}', '{{rTest}}', '{{_bob.PlayerId}}',   '{{instEff}}', '{{_alice.PlayerId}}', 'flat_modifier', '{}'),
              ('{{castIou}}', '{{rTest}}', '{{_alice.PlayerId}}', '{{instIou}}', '{{_bob.PlayerId}}',   'tea_maker_override', '{"mode":"chosen","creates_brew_debt":true}');
            update public.rounds set brewer_source = 'brew_iou', brewer_source_cast_id = '{{castIou}}' where id = '{{rTest}}';
            insert into public.spell_active_effects (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, rounds_remaining) values
              ('{{effTest}}', '{{testRoom}}', '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', '{{castEff}}', '{{card}}', 'flat_modifier', 5);
            """);

        var snap = await _store.Read(Caller, s => s.Load(realRoom));

        Assert.Empty(snap.ActiveEffects);
        Assert.Empty(snap.SpellCasts);
        Assert.Single(snap.Rounds);
        Assert.Single(snap.Rooms);

        // Reverse direction: real-room rounds do not leak into the Test Room snapshot.
        var testSnap = await _store.Read(Caller, s => s.Load(testRoom));
        Assert.DoesNotContain(testSnap.Rounds, r => r.Id == rReal);
        Assert.DoesNotContain(testSnap.Rooms, rm => rm.Id == realRoom);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(1000)]
    public async Task Snapshot_size_and_row_counts_are_bounded_with_large_history(int historyRounds)
    {
        var card = await AnyCardId();
        var nowRoom = Guid.NewGuid();
        var nowRound = Guid.NewGuid();

        // Seed historyRounds past rooms/rounds where Alice & Bob participated, including expired carried effects
        // and paid Brew Debts, plus 1 live carried effect and 1 unpaid Brew Debt.
        await _db.Execute($$"""
            with gen as (
              select g,
                     gen_random_uuid() as room_id,
                     gen_random_uuid() as round_id,
                     date '2020-01-01' + g as room_date,
                     timestamptz '2020-01-01 09:00+00' + (g * interval '1 day') as ts
                from generate_series(1, {{historyRounds}}) g
            ),
            ins_rooms as (
              insert into public.rooms (id, date) select room_id, room_date from gen
            ),
            ins_rounds as (
              insert into public.rounds (id, room_id, started_by, status, started_at, resolved_at, brewer_id)
              select round_id, room_id, '{{_alice.PlayerId}}', 'resolved', ts, ts + interval '5 minutes', '{{_bob.PlayerId}}'
                from gen
            ),
            ins_parts as (
              insert into public.round_participants (round_id, player_id)
              select round_id, p from gen cross join (values ('{{_alice.PlayerId}}'), ('{{_bob.PlayerId}}')) as t(p)
            ),
            -- Every 10th historical round (except the last 10) has an expired carried effect (duration 3)
            eff_src as (
              select g, room_id, round_id, gen_random_uuid() as inst_id, gen_random_uuid() as cast_id
                from gen
               where g % 10 = 0 and g <= {{historyRounds - 10}}
            ),
            ins_eff_inst as (
              insert into public.spell_deck_instances (id, card_id, location)
              select inst_id, '{{card}}', 'in_deck' from eff_src
            ),
            ins_eff_casts as (
              insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              select cast_id, round_id, '{{_bob.PlayerId}}', inst_id, '{{_alice.PlayerId}}', 'flat_modifier', '{}'::jsonb from eff_src
            ),
            ins_effs as (
              insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, rounds_remaining)
              select room_id, '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', cast_id, '{{card}}', 'flat_modifier', 3 from eff_src
            ),
            -- Every 20th historical round (g and g+1) is a paid Brew IOU + Brew Debt pair
            iou_src as (
              select g1.round_id as iou_round_id, g2.round_id as pay_round_id,
                     gen_random_uuid() as inst_id, gen_random_uuid() as cast_id
                from gen g1
                join gen g2 on g2.g = g1.g + 1
               where g1.g % 20 = 5 and g1.g <= {{historyRounds - 10}}
            ),
            ins_iou_inst as (
              insert into public.spell_deck_instances (id, card_id, location)
              select inst_id, '{{card}}', 'in_deck' from iou_src
            ),
            ins_iou_casts as (
              insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              select cast_id, iou_round_id, '{{_alice.PlayerId}}', inst_id, '{{_bob.PlayerId}}', 'tea_maker_override', '{"mode":"chosen","creates_brew_debt":true}'::jsonb from iou_src
            ),
            upd_iou as (
              update public.rounds r set brewer_source = 'brew_iou', brewer_source_cast_id = s.cast_id
                from iou_src s where r.id = s.iou_round_id
            ),
            upd_pay as (
              update public.rounds r set brewer_source = 'brew_debt', brewer_source_cast_id = s.cast_id
                from iou_src s where r.id = s.pay_round_id
            )
            select 1;

            -- Add 1 live carried effect on the second-to-last historical round (duration 3 -> 1 remaining)
            with target_r as (
              select id, room_id from public.rounds order by started_at desc offset 1 limit 1
            ),
            inst as (
              insert into public.spell_deck_instances (id, card_id, location) values (gen_random_uuid(), '{{card}}', 'in_deck') returning id
            ),
            cst as (
              insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              select gen_random_uuid(), target_r.id, '{{_bob.PlayerId}}', inst.id, '{{_alice.PlayerId}}', 'flat_modifier', '{}'::jsonb from target_r, inst returning id
            )
            insert into public.spell_active_effects (room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, rounds_remaining)
            select target_r.room_id, '{{_alice.PlayerId}}', '{{_bob.PlayerId}}', cst.id, '{{card}}', 'flat_modifier', 3 from target_r, cst;

            -- Add 1 unpaid Brew Debt (brew_iou round) on the 3rd-to-last historical round
            with target_r as (
              select id from public.rounds order by started_at desc offset 2 limit 1
            ),
            inst as (
              insert into public.spell_deck_instances (id, card_id, location) values (gen_random_uuid(), '{{card}}', 'in_deck') returning id
            ),
            cst as (
              insert into public.spell_casts (id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params)
              select gen_random_uuid(), target_r.id, '{{_alice.PlayerId}}', inst.id, '{{_bob.PlayerId}}', 'tea_maker_override', '{"mode":"chosen","creates_brew_debt":true}'::jsonb from target_r, inst returning id
            )
            update public.rounds set brewer_source = 'brew_iou', brewer_source_cast_id = (select id from cst)
             where id = (select id from target_r);

            -- Today's room and open round
            insert into public.rooms (id, date) values ('{{nowRoom}}', '2026-12-01');
            insert into public.room_players (room_id, player_id, modifier) values
              ('{{nowRoom}}', '{{_alice.PlayerId}}', 0), ('{{nowRoom}}', '{{_bob.PlayerId}}', 0);
            insert into public.rounds (id, room_id, started_by, status, started_at) values
              ('{{nowRound}}', '{{nowRoom}}', '{{_alice.PlayerId}}', 'open', '2026-12-01 09:00+00');
            insert into public.round_participants (round_id, player_id) values
              ('{{nowRound}}', '{{_alice.PlayerId}}'), ('{{nowRound}}', '{{_bob.PlayerId}}');
            """);

        // Warmup
        _ = await _store.Read(Caller, s => s.LoadForViewer(nowRoom, _alice.PlayerId));

        string json = "";
        var sw = Stopwatch.StartNew();
        const int runs = 5;
        for (var i = 0; i < runs; i++)
            json = await _store.Read(Caller, s => s.LoadJson(nowRoom, viewer: _alice.PlayerId));
        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / runs;

        var snap = await _store.Read(Caller, s => s.LoadForViewer(nowRoom, _alice.PlayerId));
        output.WriteLine($"history={historyRounds}: avgMs={avgMs:F2}ms, jsonBytes={json.Length}, " +
                         $"rounds={snap.Rounds.Count}, rooms={snap.Rooms.Count}, participants={snap.RoundParticipants.Count}, " +
                         $"effects={snap.ActiveEffects.Count}, casts={snap.SpellCasts.Count}, deckInstances={snap.DeckInstances.Count}");

        // Bounded: current round + 2 clock rounds for live effect + 1 unpaid Brew Debt round = 4 rounds, 4 rooms, 1 effect, 2 casts.
        Assert.Equal(4, snap.Rounds.Count);
        Assert.Equal(4, snap.Rooms.Count);
        Assert.Single(snap.ActiveEffects);
        Assert.Equal(2, snap.SpellCasts.Count);
        Assert.True(json.Length < 64_000, $"Expected bounded JSON payload (<64 KB), got {json.Length} bytes");

        var live = ActiveEffects.AsOf(snap, nowRoom, nowRound);
        Assert.Equal(1, Assert.Single(live).RoundsRemaining);
    }
}
