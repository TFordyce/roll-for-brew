using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using RollForBrew.Api.Data.Schema;

namespace RollForBrew.Api.Data;

public partial class RfbDbContext : DbContext
{
    public RfbDbContext(DbContextOptions<RfbDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<AdminActingA> AdminActingAs { get; set; }

    public virtual DbSet<AdminModifierAdjustmentDeletion> AdminModifierAdjustmentDeletions { get; set; }

    public virtual DbSet<AdminRoundDeletion> AdminRoundDeletions { get; set; }

    public virtual DbSet<BrewRating> BrewRatings { get; set; }

    public virtual DbSet<ModifierAdjustment> ModifierAdjustments { get; set; }

    public virtual DbSet<Order> Orders { get; set; }

    public virtual DbSet<PendingRoundReplay> PendingRoundReplays { get; set; }

    public virtual DbSet<PendingSpellDraw> PendingSpellDraws { get; set; }

    public virtual DbSet<Player> Players { get; set; }

    public virtual DbSet<PlayerSetting> PlayerSettings { get; set; }

    public virtual DbSet<PortFlag> PortFlags { get; set; }

    public virtual DbSet<Roll> Rolls { get; set; }

    public virtual DbSet<Room> Rooms { get; set; }

    public virtual DbSet<RoomPlayer> RoomPlayers { get; set; }

    public virtual DbSet<Round> Rounds { get; set; }

    public virtual DbSet<RoundLayerParticipant> RoundLayerParticipants { get; set; }

    public virtual DbSet<RoundMenu> RoundMenus { get; set; }

    public virtual DbSet<RoundParticipant> RoundParticipants { get; set; }

    public virtual DbSet<SpellActiveEffect> SpellActiveEffects { get; set; }

    public virtual DbSet<SpellCard> SpellCards { get; set; }

    public virtual DbSet<SpellCardEffect> SpellCardEffects { get; set; }

    public virtual DbSet<SpellCardRating> SpellCardRatings { get; set; }

    public virtual DbSet<SpellCast> SpellCasts { get; set; }

    public virtual DbSet<SpellDeckInstance> SpellDeckInstances { get; set; }

    public virtual DbSet<SpellDraw> SpellDraws { get; set; }

    public virtual DbSet<SpellReactionPass> SpellReactionPasses { get; set; }

    public virtual DbSet<SpellReactionSkipVote> SpellReactionSkipVotes { get; set; }

    public virtual DbSet<SpellReactionWindow> SpellReactionWindows { get; set; }

    public virtual DbSet<StatsBrewRatingAllTime> StatsBrewRatingAllTimes { get; set; }

    public virtual DbSet<StatsBrewRatingLast30Day> StatsBrewRatingLast30Days { get; set; }

    public virtual DbSet<StatsCupsMadeAllTime> StatsCupsMadeAllTimes { get; set; }

    public virtual DbSet<StatsCupsMadeLast30Day> StatsCupsMadeLast30Days { get; set; }

    public virtual DbSet<StatsLossPercentageAllTime> StatsLossPercentageAllTimes { get; set; }

    public virtual DbSet<StatsLossPercentageLast30Day> StatsLossPercentageLast30Days { get; set; }

    public virtual DbSet<StatsModifierPeakAllTime> StatsModifierPeakAllTimes { get; set; }

    public virtual DbSet<StatsModifierPeakLast30Day> StatsModifierPeakLast30Days { get; set; }

    public virtual DbSet<StatsRoomAdjustment> StatsRoomAdjustments { get; set; }

    public virtual DbSet<StatsRoomHistory> StatsRoomHistories { get; set; }

    public virtual DbSet<StatsRoomRound> StatsRoomRounds { get; set; }

    public virtual DbSet<StatsRoundsLostAllTime> StatsRoundsLostAllTimes { get; set; }

    public virtual DbSet<StatsRoundsLostLast30Day> StatsRoundsLostLast30Days { get; set; }

    public virtual DbSet<UsualDrink> UsualDrinks { get; set; }

    public virtual DbSet<Whitelist> Whitelists { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdminActingA>(entity =>
        {
            entity.HasKey(e => e.AdminPlayerId).HasName("admin_acting_as_pkey");

            entity.ToTable("admin_acting_as");

            entity.Property(e => e.AdminPlayerId).HasColumnName("admin_player_id");
            entity.Property(e => e.ActingAsPlayerId).HasColumnName("acting_as_player_id");

            entity.HasOne(d => d.ActingAsPlayer).WithMany(p => p.AdminActingAActingAsPlayers)
                .HasForeignKey(d => d.ActingAsPlayerId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("admin_acting_as_acting_as_player_id_fkey");

            entity.HasOne(d => d.AdminPlayer).WithOne(p => p.AdminActingAAdminPlayer)
                .HasForeignKey<AdminActingA>(d => d.AdminPlayerId)
                .HasConstraintName("admin_acting_as_admin_player_id_fkey");
        });

        modelBuilder.Entity<AdminModifierAdjustmentDeletion>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("admin_modifier_adjustment_deletions_pkey");

            entity.ToTable("admin_modifier_adjustment_deletions");

            entity.HasIndex(e => e.RoomId, "admin_modifier_adjustment_deletions_room_id_idx");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.ActorPlayerId).HasColumnName("actor_player_id");
            entity.Property(e => e.AdjustmentId).HasColumnName("adjustment_id");
            entity.Property(e => e.DeletedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("deleted_at");
            entity.Property(e => e.Delta).HasColumnName("delta");
            entity.Property(e => e.OriginalActorPlayerId).HasColumnName("original_actor_player_id");
            entity.Property(e => e.OriginalReason).HasColumnName("original_reason");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.TargetPlayerId).HasColumnName("target_player_id");

            entity.HasOne(d => d.ActorPlayer).WithMany(p => p.AdminModifierAdjustmentDeletionActorPlayers)
                .HasForeignKey(d => d.ActorPlayerId)
                .HasConstraintName("admin_modifier_adjustment_deletions_actor_player_id_fkey");

            entity.HasOne(d => d.OriginalActorPlayer).WithMany(p => p.AdminModifierAdjustmentDeletionOriginalActorPlayers)
                .HasForeignKey(d => d.OriginalActorPlayerId)
                .HasConstraintName("admin_modifier_adjustment_deletio_original_actor_player_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.AdminModifierAdjustmentDeletions)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("admin_modifier_adjustment_deletions_room_id_fkey");

            entity.HasOne(d => d.TargetPlayer).WithMany(p => p.AdminModifierAdjustmentDeletionTargetPlayers)
                .HasForeignKey(d => d.TargetPlayerId)
                .HasConstraintName("admin_modifier_adjustment_deletions_target_player_id_fkey");
        });

        modelBuilder.Entity<AdminRoundDeletion>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("admin_round_deletions_pkey");

            entity.ToTable("admin_round_deletions");

            entity.HasIndex(e => e.RoomId, "admin_round_deletions_room_id_idx");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.ActorPlayerId).HasColumnName("actor_player_id");
            entity.Property(e => e.BrewerId).HasColumnName("brewer_id");
            entity.Property(e => e.BrewerModifierGainReverted).HasColumnName("brewer_modifier_gain_reverted");
            entity.Property(e => e.DeletedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("deleted_at");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.RoundStartedAt).HasColumnName("round_started_at");
            entity.Property(e => e.RoundStartedBy).HasColumnName("round_started_by");
            entity.Property(e => e.RoundStatus).HasColumnName("round_status");

            entity.HasOne(d => d.ActorPlayer).WithMany(p => p.AdminRoundDeletions)
                .HasForeignKey(d => d.ActorPlayerId)
                .HasConstraintName("admin_round_deletions_actor_player_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.AdminRoundDeletions)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("admin_round_deletions_room_id_fkey");
        });

        modelBuilder.Entity<BrewRating>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("brew_ratings_pkey");

            entity.ToTable("brew_ratings");

            entity.HasIndex(e => e.BrewerId, "brew_ratings_brewer_id_idx");

            entity.HasIndex(e => new { e.RaterPlayerId, e.RoundId }, "brew_ratings_rater_player_id_idx");

            entity.HasIndex(e => new { e.RoundId, e.RaterPlayerId }, "brew_ratings_round_rater_unique").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.BrewerId).HasColumnName("brewer_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.RaterPlayerId).HasColumnName("rater_player_id");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.Score).HasColumnName("score");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Brewer).WithMany(p => p.BrewRatingBrewers)
                .HasForeignKey(d => d.BrewerId)
                .HasConstraintName("brew_ratings_brewer_id_fkey");

            entity.HasOne(d => d.RaterPlayer).WithMany(p => p.BrewRatingRaterPlayers)
                .HasForeignKey(d => d.RaterPlayerId)
                .HasConstraintName("brew_ratings_rater_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.BrewRatings)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("brew_ratings_round_id_fkey");
        });

        modelBuilder.Entity<ModifierAdjustment>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("modifier_adjustments_pkey");

            entity.ToTable("modifier_adjustments");

            entity.HasIndex(e => new { e.ActorPlayerId, e.CreatedAt }, "modifier_adjustments_actor_created_at_idx").IsDescending(false, true);

            entity.HasIndex(e => e.RoomId, "modifier_adjustments_room_id_idx");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.ActorPlayerId).HasColumnName("actor_player_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Delta).HasColumnName("delta");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.TargetPlayerId).HasColumnName("target_player_id");

            entity.HasOne(d => d.ActorPlayer).WithMany(p => p.ModifierAdjustmentActorPlayers)
                .HasForeignKey(d => d.ActorPlayerId)
                .HasConstraintName("modifier_adjustments_actor_player_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.ModifierAdjustments)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("modifier_adjustments_room_id_fkey");

            entity.HasOne(d => d.TargetPlayer).WithMany(p => p.ModifierAdjustmentTargetPlayers)
                .HasForeignKey(d => d.TargetPlayerId)
                .HasConstraintName("modifier_adjustments_target_player_id_fkey");
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(e => new { e.RoundId, e.PlayerId }).HasName("orders_pkey");

            entity.ToTable("orders");

            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DrinkType).HasColumnName("drink_type");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Player).WithMany(p => p.Orders)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("orders_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.Orders)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("orders_round_id_fkey");
        });

        modelBuilder.Entity<PendingRoundReplay>(entity =>
        {
            entity.HasKey(e => e.RoundId).HasName("pending_round_replay_pkey");

            entity.ToTable("pending_round_replay");

            entity.Property(e => e.RoundId)
                .ValueGeneratedNever()
                .HasColumnName("round_id");
            entity.Property(e => e.CasterId).HasColumnName("caster_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.RoomId).HasColumnName("room_id");

            entity.HasOne(d => d.Caster).WithMany(p => p.PendingRoundReplays)
                .HasForeignKey(d => d.CasterId)
                .HasConstraintName("pending_round_replay_caster_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.PendingRoundReplays)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("pending_round_replay_room_id_fkey");

            entity.HasOne(d => d.Round).WithOne(p => p.PendingRoundReplay)
                .HasForeignKey<PendingRoundReplay>(d => d.RoundId)
                .HasConstraintName("pending_round_replay_round_id_fkey");
        });

        modelBuilder.Entity<PendingSpellDraw>(entity =>
        {
            entity.HasKey(e => new { e.RoundId, e.PlayerId }).HasName("pending_spell_draws_pkey");

            entity.ToTable("pending_spell_draws");

            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Trigger).HasColumnName("trigger");

            entity.HasOne(d => d.Player).WithMany(p => p.PendingSpellDraws)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("pending_spell_draws_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.PendingSpellDraws)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("pending_spell_draws_round_id_fkey");
        });

        modelBuilder.Entity<Player>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("players_pkey");

            entity.ToTable("players");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.AvatarUrl).HasColumnName("avatar_url");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.IsAdmin).HasColumnName("is_admin");
            entity.Property(e => e.IsTest).HasColumnName("is_test");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
        });

        modelBuilder.Entity<PlayerSetting>(entity =>
        {
            entity.HasKey(e => e.PlayerId).HasName("player_settings_pkey");

            entity.ToTable("player_settings");

            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RollInputMode)
                .HasDefaultValueSql("'in_app_only'::text")
                .HasColumnName("roll_input_mode");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Player).WithOne(p => p.PlayerSetting)
                .HasForeignKey<PlayerSetting>(d => d.PlayerId)
                .HasConstraintName("player_settings_player_id_fkey");
        });

        modelBuilder.Entity<PortFlag>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("port_flags_pkey");

            entity.ToTable("port_flags");

            entity.HasIndex(e => new { e.Slice, e.RoomId }, "port_flags_slice_room_id_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Enabled)
                .HasDefaultValue(true)
                .HasColumnName("enabled");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.Slice).HasColumnName("slice");

            entity.HasOne(d => d.Room).WithMany(p => p.PortFlags)
                .HasForeignKey(d => d.RoomId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("port_flags_room_id_fkey");
        });

        modelBuilder.Entity<Roll>(entity =>
        {
            entity.HasKey(e => new { e.RoundId, e.PlayerId, e.Layer }).HasName("rolls_pkey");

            entity.ToTable("rolls");

            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.Layer).HasColumnName("layer");
            entity.Property(e => e.DiscardedValue).HasColumnName("discarded_value");
            entity.Property(e => e.EnteredByAdmin).HasColumnName("entered_by_admin");
            entity.Property(e => e.Generation).HasColumnName("generation");
            entity.Property(e => e.InputMode).HasColumnName("input_mode");
            entity.Property(e => e.ModifierSnapshot).HasColumnName("modifier_snapshot");
            entity.Property(e => e.RolledAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("rolled_at");
            entity.Property(e => e.Value).HasColumnName("value");

            entity.HasOne(d => d.Player).WithMany(p => p.Rolls)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("rolls_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.Rolls)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("rolls_round_id_fkey");
        });

        modelBuilder.Entity<Room>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("rooms_pkey");

            entity.ToTable("rooms");

            entity.HasIndex(e => e.Date, "rooms_date_key")
                .IsUnique()
                .HasFilter("(NOT is_test)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Date).HasColumnName("date");
            entity.Property(e => e.IsTest).HasColumnName("is_test");
            entity.Property(e => e.Version).HasColumnName("version");
        });

        modelBuilder.Entity<RoomPlayer>(entity =>
        {
            entity.HasKey(e => new { e.RoomId, e.PlayerId }).HasName("room_players_pkey");

            entity.ToTable("room_players");

            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Modifier).HasColumnName("modifier");

            entity.HasOne(d => d.Player).WithMany(p => p.RoomPlayers)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("room_players_player_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.RoomPlayers)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("room_players_room_id_fkey");
        });

        modelBuilder.Entity<Round>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("rounds_pkey");

            entity.ToTable("rounds");

            entity.HasIndex(e => e.BrewerSourceCastId, "rounds_brewer_source_cast_id_idx").HasFilter("(brewer_source IS NOT NULL)");

            entity.HasIndex(e => e.RoomId, "rounds_one_active_per_room")
                .IsUnique()
                .HasFilter("(status = ANY (ARRAY['open'::text, 'closed'::text]))");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.BackfilledAt).HasColumnName("backfilled_at");
            entity.Property(e => e.BackfilledBy).HasColumnName("backfilled_by");
            entity.Property(e => e.BrewerId).HasColumnName("brewer_id");
            entity.Property(e => e.BrewerModifierGain).HasColumnName("brewer_modifier_gain");
            entity.Property(e => e.BrewerSource)
                .HasComment("Issue #432 (spec #401): what made the Tea Maker brew, when a later round reads it back. 'brew_iou' -- a Brew IOU override picked the Tea Maker, so its caster owes a Brew Debt; 'brew_debt' -- this round paid that debt. Null otherwise. Written by finalize_layer; cleared by _rr_scrap_round.")
                .HasColumnName("brewer_source");
            entity.Property(e => e.BrewerSourceCastId)
                .HasComment("Issue #432: the Brew IOU cast behind brewer_source (the same cast on both the Brew IOU round and the round that pays it). SET NULL when the cast is deleted (a Round replay scrap of the Brew IOU round).")
                .HasColumnName("brewer_source_cast_id");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at");
            entity.Property(e => e.CupsMade).HasColumnName("cups_made");
            entity.Property(e => e.CurrentLayer).HasColumnName("current_layer");
            entity.Property(e => e.ReplayFrozenRollers)
                .HasDefaultValueSql("'{}'::text[]")
                .HasComment("Issue #351: layer-0 rollers whose generation-0 roll _rr_scrap_round carried over on scrap because they hold an active negative-polarity roll-domain ward -- they do not re-roll in the replay generation, and resolve_round emits a `roll_frozen` Trace step for each. Empty unless the round has been scrapped for replay.")
                .HasColumnName("replay_frozen_rollers");
            entity.Property(e => e.ReplayGeneration).HasColumnName("replay_generation");
            entity.Property(e => e.ResolutionSummary)
                .HasComment("Issue #407 / ADR 0007: layer-0 Resolution Summary written by resolve_round beside resolution_trace -- one { player_id, roll, snapshot, composed, total, nat, dice_reduced } entry per layer-0 roller. Null for rounds resolved before it existed (no backfill).")
                .HasColumnType("jsonb")
                .HasColumnName("resolution_summary");
            entity.Property(e => e.ResolutionTrace)
                .HasColumnType("jsonb")
                .HasColumnName("resolution_trace");
            entity.Property(e => e.ResolvedAt).HasColumnName("resolved_at");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.ScrappedGenerations)
                .HasDefaultValueSql("'[]'::jsonb")
                .HasComment("Issue #315: append-only array of scrapped replay generations, each { generation, brewer_id, cups_made, brewer_modifier_gain, resolved_at, resolution_trace, rolls, layer_participants }. Feeds the deferred generation-0 Round Recap disclosure; rounds.replay_generation is the live counter.")
                .HasColumnType("jsonb")
                .HasColumnName("scrapped_generations");
            entity.Property(e => e.StartedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("started_at");
            entity.Property(e => e.StartedBy).HasColumnName("started_by");
            entity.Property(e => e.Status)
                .HasDefaultValueSql("'open'::text")
                .HasColumnName("status");

            entity.HasOne(d => d.BackfilledByNavigation).WithMany(p => p.RoundBackfilledByNavigations)
                .HasForeignKey(d => d.BackfilledBy)
                .HasConstraintName("rounds_backfilled_by_fkey");

            entity.HasOne(d => d.Brewer).WithMany(p => p.RoundBrewers)
                .HasForeignKey(d => d.BrewerId)
                .HasConstraintName("rounds_brewer_id_fkey");

            entity.HasOne(d => d.BrewerSourceCast).WithMany(p => p.Rounds)
                .HasForeignKey(d => d.BrewerSourceCastId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("rounds_brewer_source_cast_id_fkey");

            entity.HasOne(d => d.Room).WithOne(p => p.Round)
                .HasForeignKey<Round>(d => d.RoomId)
                .HasConstraintName("rounds_room_id_fkey");

            entity.HasOne(d => d.StartedByNavigation).WithMany(p => p.RoundStartedByNavigations)
                .HasForeignKey(d => d.StartedBy)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("rounds_started_by_fkey");
        });

        modelBuilder.Entity<RoundLayerParticipant>(entity =>
        {
            entity.HasKey(e => new { e.RoundId, e.Layer, e.PlayerId }).HasName("round_layer_participants_pkey");

            entity.ToTable("round_layer_participants");

            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.Layer).HasColumnName("layer");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.EnteredAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("entered_at");
            entity.Property(e => e.ExcludedAt).HasColumnName("excluded_at");

            entity.HasOne(d => d.Player).WithMany(p => p.RoundLayerParticipants)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("round_layer_participants_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.RoundLayerParticipants)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("round_layer_participants_round_id_fkey");
        });

        modelBuilder.Entity<RoundMenu>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("round_menu")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.Decaf).HasColumnName("decaf");
            entity.Property(e => e.DrinkType).HasColumnName("drink_type");
            entity.Property(e => e.Milk).HasColumnName("milk");
            entity.Property(e => e.NoPreferenceSet).HasColumnName("no_preference_set");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.Sugar).HasColumnName("sugar");
        });

        modelBuilder.Entity<RoundParticipant>(entity =>
        {
            entity.HasKey(e => new { e.RoundId, e.PlayerId }).HasName("round_participants_pkey");

            entity.ToTable("round_participants");

            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.DeclaredAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("declared_at");
            entity.Property(e => e.ExcludedAt).HasColumnName("excluded_at");

            entity.HasOne(d => d.Player).WithMany(p => p.RoundParticipants)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("round_participants_player_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.RoundParticipants)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("round_participants_round_id_fkey");
        });

        modelBuilder.Entity<SpellActiveEffect>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_active_effects_pkey");

            entity.ToTable("spell_active_effects");

            entity.HasIndex(e => e.EndedInRoundId, "spell_active_effects_ended_in_round_id_idx").HasFilter("(ended_in_round_id IS NOT NULL)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardId).HasColumnName("card_id");
            entity.Property(e => e.CasterId).HasColumnName("caster_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.EffectKind).HasColumnName("effect_kind");
            entity.Property(e => e.EffectParams)
                .HasDefaultValueSql("'{}'::jsonb")
                .HasColumnType("jsonb")
                .HasColumnName("effect_params");
            entity.Property(e => e.EndedInRoundId)
                .HasComment("Issue #429 (spec #401): the round this effect was ended in, when ended by something other than a dispel cast -- an Earl of Earl Grey title displaced by a newer Earl (cast, or passed on by a force). Not live as of that round or later (_rr_active_effects_as_of). Written by finalize_layer's commit step (_rr_apply_earl_title); cleared by _rr_scrap_round for the scrapped round.")
                .HasColumnName("ended_in_round_id");
            entity.Property(e => e.IsUndispellable)
                .HasComment("Issue #428 (spec #401 F2): no dispel can end this effect. Every dispel path skips it: get_dispellable_active_effects never offers it, end_active_effect refuses it, a compelled Detox does not count it as a legal target, and _rr_active_effects_as_of ignores any dispel cast naming it. Set from the effect row's `undispellable` marker; The Last Cuppa is the only user.")
                .HasColumnName("is_undispellable");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.RoundsRemaining)
                .HasComment("Issue #310: immutable duration snapshot (spell_cards.duration_rounds at promotion time; NULL = unbounded ward). Never decremented -- how many rounds remain is derived by _rr_active_effects_as_of from the count of resolved rounds since the source cast.")
                .HasColumnName("rounds_remaining");
            entity.Property(e => e.SourceCastId)
                .HasComment("Issue #310: NOT NULL. The Cast Log row this effect was promoted from. ON DELETE CASCADE -- deleting the cast (or its round) re-projects the effect away.")
                .HasColumnName("source_cast_id");
            entity.Property(e => e.TargetPlayerId).HasColumnName("target_player_id");

            entity.HasOne(d => d.Card).WithMany(p => p.SpellActiveEffects)
                .HasForeignKey(d => d.CardId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_active_effects_card_id_fkey");

            entity.HasOne(d => d.Caster).WithMany(p => p.SpellActiveEffectCasters)
                .HasForeignKey(d => d.CasterId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_active_effects_caster_id_fkey");

            entity.HasOne(d => d.EndedInRound).WithMany(p => p.SpellActiveEffects)
                .HasForeignKey(d => d.EndedInRoundId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("spell_active_effects_ended_in_round_id_fkey");

            entity.HasOne(d => d.Room).WithMany(p => p.SpellActiveEffects)
                .HasForeignKey(d => d.RoomId)
                .HasConstraintName("spell_active_effects_room_id_fkey");

            entity.HasOne(d => d.SourceCast).WithMany(p => p.SpellActiveEffects)
                .HasForeignKey(d => d.SourceCastId)
                .HasConstraintName("spell_active_effects_source_cast_id_fkey");

            entity.HasOne(d => d.TargetPlayer).WithMany(p => p.SpellActiveEffectTargetPlayers)
                .HasForeignKey(d => d.TargetPlayerId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_active_effects_target_player_id_fkey");
        });

        modelBuilder.Entity<SpellCard>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_cards_pkey");

            entity.ToTable("spell_cards");

            entity.HasIndex(e => e.Name, "spell_cards_name_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CastingTime).HasColumnName("casting_time");
            entity.Property(e => e.DurationRounds).HasColumnName("duration_rounds");
            entity.Property(e => e.Edition)
                .HasDefaultValueSql("'4th'::text")
                .HasColumnName("edition");
            entity.Property(e => e.EffectText).HasColumnName("effect_text");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Polarity).HasColumnName("polarity");
            entity.Property(e => e.Target).HasColumnName("target");
            entity.Property(e => e.Tier).HasColumnName("tier");
        });

        modelBuilder.Entity<SpellCardEffect>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_card_effects_pkey");

            entity.ToTable("spell_card_effects");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardId).HasColumnName("card_id");
            entity.Property(e => e.EffectKind).HasColumnName("effect_kind");
            entity.Property(e => e.EffectParams)
                .HasDefaultValueSql("'{}'::jsonb")
                .HasColumnType("jsonb")
                .HasColumnName("effect_params");
            entity.Property(e => e.Ordinal).HasColumnName("ordinal");
            entity.Property(e => e.TargetRole).HasColumnName("target_role");

            entity.HasOne(d => d.Card).WithMany(p => p.SpellCardEffects)
                .HasForeignKey(d => d.CardId)
                .HasConstraintName("spell_card_effects_card_id_fkey");
        });

        modelBuilder.Entity<SpellCardRating>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_card_ratings_pkey");

            entity.ToTable("spell_card_ratings");

            entity.HasIndex(e => e.CardId, "spell_card_ratings_card_id_idx");

            entity.HasIndex(e => new { e.CardId, e.RaterPlayerId }, "spell_card_ratings_card_rater_unique").IsUnique();

            entity.HasIndex(e => e.RaterPlayerId, "spell_card_ratings_rater_player_id_idx");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardId).HasColumnName("card_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.RaterPlayerId).HasColumnName("rater_player_id");
            entity.Property(e => e.Score).HasColumnName("score");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Card).WithMany(p => p.SpellCardRatings)
                .HasForeignKey(d => d.CardId)
                .HasConstraintName("spell_card_ratings_card_id_fkey");

            entity.HasOne(d => d.RaterPlayer).WithMany(p => p.SpellCardRatings)
                .HasForeignKey(d => d.RaterPlayerId)
                .HasConstraintName("spell_card_ratings_rater_player_id_fkey");
        });

        modelBuilder.Entity<SpellCast>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_casts_pkey");

            entity.ToTable("spell_casts");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardInstanceId).HasColumnName("card_instance_id");
            entity.Property(e => e.CastAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("cast_at");
            entity.Property(e => e.CastInputs)
                .HasColumnType("jsonb")
                .HasColumnName("cast_inputs");
            entity.Property(e => e.CasterId).HasColumnName("caster_id");
            entity.Property(e => e.CopiedCastId).HasColumnName("copied_cast_id");
            entity.Property(e => e.EffectKind).HasColumnName("effect_kind");
            entity.Property(e => e.EffectParams)
                .HasColumnType("jsonb")
                .HasColumnName("effect_params");
            entity.Property(e => e.Generation).HasColumnName("generation");
            entity.Property(e => e.Negated).HasColumnName("negated");
            entity.Property(e => e.ParentCastId).HasColumnName("parent_cast_id");
            entity.Property(e => e.ReactionWindowId).HasColumnName("reaction_window_id");
            entity.Property(e => e.RedirectedToCastId).HasColumnName("redirected_to_cast_id");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.SeizedByCastId).HasColumnName("seized_by_cast_id");
            entity.Property(e => e.Seq)
                .ValueGeneratedOnAdd()
                .UseIdentityAlwaysColumn()
                .HasColumnName("seq");
            entity.Property(e => e.SourceCastId)
                .HasComment("Provenance link to another spell_casts row. Two uses: (1) sibling link for a two-sided persistent_modifier_transfer (spec §9) -- the target-side row points at the caster-side row in the same round; (2) a synthesised per-round tick (Bitter Leech bitter_leech_tick, Calami-Tea dice_tick) points at its origin cast, possibly in an earlier round. ON DELETE SET NULL (issue #441): deleting the origin round leaves later rounds' tick rows in place, still applied, with this column null. Whole-cast negation keys off card_instance_id, not this column.")
                .HasColumnName("source_cast_id");
            entity.Property(e => e.TargetPending).HasColumnName("target_pending");
            entity.Property(e => e.TargetPlayerId).HasColumnName("target_player_id");
            entity.Property(e => e.TargetRole).HasColumnName("target_role");

            entity.HasOne(d => d.CardInstance).WithMany(p => p.SpellCasts)
                .HasForeignKey(d => d.CardInstanceId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_casts_card_instance_id_fkey");

            entity.HasOne(d => d.Caster).WithMany(p => p.SpellCastCasters)
                .HasForeignKey(d => d.CasterId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_casts_caster_id_fkey");

            entity.HasOne(d => d.CopiedCast).WithMany(p => p.InverseCopiedCast)
                .HasForeignKey(d => d.CopiedCastId)
                .HasConstraintName("spell_casts_copied_cast_id_fkey");

            entity.HasOne(d => d.ParentCast).WithMany(p => p.InverseParentCast)
                .HasForeignKey(d => d.ParentCastId)
                .HasConstraintName("spell_casts_parent_cast_id_fkey");

            entity.HasOne(d => d.ReactionWindow).WithMany(p => p.SpellCasts)
                .HasForeignKey(d => d.ReactionWindowId)
                .HasConstraintName("spell_casts_reaction_window_id_fkey");

            entity.HasOne(d => d.RedirectedToCast).WithMany(p => p.InverseRedirectedToCast)
                .HasForeignKey(d => d.RedirectedToCastId)
                .HasConstraintName("spell_casts_redirected_to_cast_id_fkey");

            entity.HasOne(d => d.Round).WithMany(p => p.SpellCasts)
                .HasForeignKey(d => d.RoundId)
                .HasConstraintName("spell_casts_round_id_fkey");

            entity.HasOne(d => d.SeizedByCast).WithMany(p => p.InverseSeizedByCast)
                .HasForeignKey(d => d.SeizedByCastId)
                .HasConstraintName("spell_casts_seized_by_cast_id_fkey");

            entity.HasOne(d => d.SourceCast).WithMany(p => p.InverseSourceCast)
                .HasForeignKey(d => d.SourceCastId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("spell_casts_source_cast_id_fkey");

            entity.HasOne(d => d.TargetPlayer).WithMany(p => p.SpellCastTargetPlayers)
                .HasForeignKey(d => d.TargetPlayerId)
                .HasConstraintName("spell_casts_target_player_id_fkey");
        });

        modelBuilder.Entity<SpellDeckInstance>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_deck_instances_pkey");

            entity.ToTable("spell_deck_instances");

            entity.HasIndex(e => e.HeldByPlayer, "spell_deck_instances_one_held_per_player")
                .IsUnique()
                .HasFilter("(location = 'held'::text)");

            entity.HasIndex(e => e.HeldByPlayer, "spell_deck_instances_one_pending_per_player")
                .IsUnique()
                .HasFilter("(location = 'pending_swap'::text)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardId).HasColumnName("card_id");
            entity.Property(e => e.HeldByPlayer).HasColumnName("held_by_player");
            entity.Property(e => e.IsTestCopy)
                .HasComment("Issue #644: a Test Room copy of a card, made by an admin allocation to a Test Player. Never in_deck (parked at test_spent instead); End Test Session deletes it.")
                .HasColumnName("is_test_copy");
            entity.Property(e => e.Location)
                .HasDefaultValueSql("'in_deck'::text")
                .HasColumnName("location");

            entity.HasOne(d => d.Card).WithMany(p => p.SpellDeckInstances)
                .HasForeignKey(d => d.CardId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_deck_instances_card_id_fkey");

            entity.HasOne(d => d.HeldByPlayerNavigation).WithOne(p => p.SpellDeckInstance)
                .HasForeignKey<SpellDeckInstance>(d => d.HeldByPlayer)
                .HasConstraintName("spell_deck_instances_held_by_player_fkey");
        });

        modelBuilder.Entity<SpellDraw>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_draws_pkey");

            entity.ToTable("spell_draws");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.CardInstanceId).HasColumnName("card_instance_id");
            entity.Property(e => e.DrawnAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("drawn_at");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.Trigger).HasColumnName("trigger");

            entity.HasOne(d => d.CardInstance).WithMany(p => p.SpellDraws)
                .HasForeignKey(d => d.CardInstanceId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_draws_card_instance_id_fkey");

            entity.HasOne(d => d.Player).WithMany(p => p.SpellDraws)
                .HasForeignKey(d => d.PlayerId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_draws_player_id_fkey");
        });

        modelBuilder.Entity<SpellReactionPass>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_reaction_passes_pkey");

            entity.ToTable("spell_reaction_passes");

            entity.HasIndex(e => new { e.WindowId, e.PollRound, e.PlayerId }, "spell_reaction_passes_window_id_poll_round_player_id_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.PassedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("passed_at");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.PollRound).HasColumnName("poll_round");
            entity.Property(e => e.Reason)
                .HasDefaultValueSql("'pass'::text")
                .HasColumnName("reason");
            entity.Property(e => e.WindowId).HasColumnName("window_id");

            entity.HasOne(d => d.Player).WithMany(p => p.SpellReactionPasses)
                .HasForeignKey(d => d.PlayerId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_reaction_passes_player_id_fkey");

            entity.HasOne(d => d.Window).WithMany(p => p.SpellReactionPasses)
                .HasForeignKey(d => d.WindowId)
                .HasConstraintName("spell_reaction_passes_window_id_fkey");
        });

        modelBuilder.Entity<SpellReactionSkipVote>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_reaction_skip_votes_pkey");

            entity.ToTable("spell_reaction_skip_votes");

            entity.HasIndex(e => new { e.WindowId, e.PollRound, e.PlayerId }, "spell_reaction_skip_votes_window_id_poll_round_player_id_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.PollRound).HasColumnName("poll_round");
            entity.Property(e => e.VotedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("voted_at");
            entity.Property(e => e.WindowId).HasColumnName("window_id");

            entity.HasOne(d => d.Player).WithMany(p => p.SpellReactionSkipVotes)
                .HasForeignKey(d => d.PlayerId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("spell_reaction_skip_votes_player_id_fkey");

            entity.HasOne(d => d.Window).WithMany(p => p.SpellReactionSkipVotes)
                .HasForeignKey(d => d.WindowId)
                .HasConstraintName("spell_reaction_skip_votes_window_id_fkey");
        });

        modelBuilder.Entity<SpellReactionWindow>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("spell_reaction_windows_pkey");

            entity.ToTable("spell_reaction_windows");

            entity.HasIndex(e => e.RoundId, "spell_reaction_windows_one_open_per_round")
                .IsUnique()
                .HasFilter("(status = 'open'::text)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("id");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at");
            entity.Property(e => e.Generation).HasColumnName("generation");
            entity.Property(e => e.Layer).HasColumnName("layer");
            entity.Property(e => e.OpenedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("opened_at");
            entity.Property(e => e.PollRound)
                .HasDefaultValue(1)
                .HasColumnName("poll_round");
            entity.Property(e => e.PollRoundStartedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("poll_round_started_at");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.Status)
                .HasDefaultValueSql("'open'::text")
                .HasColumnName("status");

            entity.HasOne(d => d.Round).WithOne(p => p.SpellReactionWindow)
                .HasForeignKey<SpellReactionWindow>(d => d.RoundId)
                .HasConstraintName("spell_reaction_windows_round_id_fkey");
        });

        modelBuilder.Entity<StatsBrewRatingAllTime>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_brew_rating_all_time");

            entity.Property(e => e.AverageScore).HasColumnName("average_score");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsBrewRatingLast30Day>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_brew_rating_last_30_days");

            entity.Property(e => e.AverageScore).HasColumnName("average_score");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsCupsMadeAllTime>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_cups_made_all_time")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.CupsMade).HasColumnName("cups_made");
            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsCupsMadeLast30Day>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_cups_made_last_30_days")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.CupsMade).HasColumnName("cups_made");
            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsLossPercentageAllTime>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_loss_percentage_all_time")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.LossPercentage).HasColumnName("loss_percentage");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RoundsLost).HasColumnName("rounds_lost");
            entity.Property(e => e.RoundsPlayed).HasColumnName("rounds_played");
        });

        modelBuilder.Entity<StatsLossPercentageLast30Day>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_loss_percentage_last_30_days")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.LossPercentage).HasColumnName("loss_percentage");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RoundsLost).HasColumnName("rounds_lost");
            entity.Property(e => e.RoundsPlayed).HasColumnName("rounds_played");
        });

        modelBuilder.Entity<StatsModifierPeakAllTime>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_modifier_peak_all_time")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PeakModifier).HasColumnName("peak_modifier");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsModifierPeakLast30Day>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_modifier_peak_last_30_days")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PeakModifier).HasColumnName("peak_modifier");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
        });

        modelBuilder.Entity<StatsRoomAdjustment>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_room_adjustments")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.ActorDisplayName).HasColumnName("actor_display_name");
            entity.Property(e => e.ActorEmail).HasColumnName("actor_email");
            entity.Property(e => e.ActorId).HasColumnName("actor_id");
            entity.Property(e => e.AdjustmentId).HasColumnName("adjustment_id");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.Delta).HasColumnName("delta");
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.TargetDisplayName).HasColumnName("target_display_name");
            entity.Property(e => e.TargetEmail).HasColumnName("target_email");
            entity.Property(e => e.TargetId).HasColumnName("target_id");
        });

        modelBuilder.Entity<StatsRoomHistory>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_room_history")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.Date).HasColumnName("date");
            entity.Property(e => e.ResolvedRoundCount).HasColumnName("resolved_round_count");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
        });

        modelBuilder.Entity<StatsRoomRound>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_room_rounds")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.Backfilled).HasColumnName("backfilled");
            entity.Property(e => e.BrewerDisplayName).HasColumnName("brewer_display_name");
            entity.Property(e => e.BrewerEmail).HasColumnName("brewer_email");
            entity.Property(e => e.BrewerId).HasColumnName("brewer_id");
            entity.Property(e => e.CupsMade).HasColumnName("cups_made");
            entity.Property(e => e.HasProxyRoll).HasColumnName("has_proxy_roll");
            entity.Property(e => e.ResolvedAt).HasColumnName("resolved_at");
            entity.Property(e => e.RoomId).HasColumnName("room_id");
            entity.Property(e => e.RoundId).HasColumnName("round_id");
            entity.Property(e => e.StarterDisplayName).HasColumnName("starter_display_name");
            entity.Property(e => e.StarterEmail).HasColumnName("starter_email");
            entity.Property(e => e.StarterId).HasColumnName("starter_id");
        });

        modelBuilder.Entity<StatsRoundsLostAllTime>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_rounds_lost_all_time")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RoundsLost).HasColumnName("rounds_lost");
        });

        modelBuilder.Entity<StatsRoundsLostLast30Day>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("stats_rounds_lost_last_30_days")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "on");

            entity.Property(e => e.DisplayName).HasColumnName("display_name");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.RoundsLost).HasColumnName("rounds_lost");
        });

        modelBuilder.Entity<UsualDrink>(entity =>
        {
            entity.HasKey(e => new { e.PlayerId, e.DrinkType }).HasName("usual_drinks_pkey");

            entity.ToTable("usual_drinks");

            entity.Property(e => e.PlayerId).HasColumnName("player_id");
            entity.Property(e => e.DrinkType).HasColumnName("drink_type");
            entity.Property(e => e.Decaf).HasColumnName("decaf");
            entity.Property(e => e.Milk).HasColumnName("milk");
            entity.Property(e => e.Sugar).HasColumnName("sugar");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Player).WithMany(p => p.UsualDrinks)
                .HasForeignKey(d => d.PlayerId)
                .HasConstraintName("usual_drinks_player_id_fkey");
        });

        modelBuilder.Entity<Whitelist>(entity =>
        {
            entity.HasKey(e => e.Email).HasName("whitelist_pkey");

            entity.ToTable("whitelist");

            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
