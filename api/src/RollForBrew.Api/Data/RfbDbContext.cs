using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using RollForBrew.Api.Data.Schema;

namespace RollForBrew.Api.Data;

// The model is scaffolded from the migrations into Data/Schema/ by `npm run ef:scaffold` (ADR 0012).
// Don't hand-edit Data/Schema/. Corrections the scaffold can't express go here. A schema change is
// an EF migration (docs/port/ef-migrations.md), and EfModelTests checks the model against the
// database the migrations build.
public partial class RfbDbContext
{
    /// <summary>EF's migration history lives outside <c>public</c>, so PostgREST never exposes it
    /// (#569). Every place that builds the context must use this.</summary>
    public const string HistorySchema = "rfb_ef";

    public static void Configure(NpgsqlDbContextOptionsBuilder o) =>
        o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, HistorySchema);

    // EF would index every foreign key. The schema indexes only some of them, and the scaffold
    // already carries each index that exists.
    protected override void ConfigureConventions(ModelConfigurationBuilder b) =>
        b.Conventions.Remove<ForeignKeyIndexConvention>();

    partial void OnModelCreatingPartial(ModelBuilder b)
    {
        // The scaffold drops a column default that equals the CLR default (false, 0), but the
        // schema has these defaults.
        b.Entity<Player>().Property(e => e.IsAdmin).HasDefaultValue(false);
        b.Entity<Player>().Property(e => e.IsTest).HasDefaultValue(false);
        b.Entity<Roll>().Property(e => e.Layer).HasDefaultValue(0);
        b.Entity<Roll>().Property(e => e.EnteredByAdmin).HasDefaultValue(false);
        b.Entity<Roll>().Property(e => e.Generation).HasDefaultValue(0);
        b.Entity<RoomPlayer>().Property(e => e.Modifier).HasDefaultValue(0);
        b.Entity<Room>().Property(e => e.IsTest).HasDefaultValue(false);
        b.Entity<Room>().Property(e => e.Version).HasDefaultValue(0L);
        b.Entity<Round>().Property(e => e.CurrentLayer).HasDefaultValue(0);
        b.Entity<Round>().Property(e => e.BrewerModifierGain).HasDefaultValue(0);
        b.Entity<Round>().Property(e => e.ReplayGeneration).HasDefaultValue(0);
        b.Entity<SpellActiveEffect>().Property(e => e.IsUndispellable).HasDefaultValue(false);
        b.Entity<SpellCardEffect>().Property(e => e.Ordinal).HasDefaultValue(0);
        b.Entity<SpellCast>().Property(e => e.TargetPending).HasDefaultValue(false);
        b.Entity<SpellCast>().Property(e => e.Negated).HasDefaultValue(false);
        b.Entity<SpellCast>().Property(e => e.Generation).HasDefaultValue(0);
        b.Entity<SpellDeckInstance>().Property(e => e.IsTestCopy).HasDefaultValue(false);
        b.Entity<SpellReactionWindow>().Property(e => e.Generation).HasDefaultValue(0);
        b.Entity<UsualDrink>().Property(e => e.Decaf).HasDefaultValue(false);

        // The scaffold does not read NULLS NOT DISTINCT (0158): one global row per slice.
        b.Entity<PortFlag>().HasIndex(e => new { e.Slice, e.RoomId }, "port_flags_slice_room_id_key").AreNullsDistinct(false);
    }
}

/// <summary>For <c>dotnet ef migrations add/script</c>. Neither connects, so the connection
/// string is a placeholder.</summary>
public sealed class RfbDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RfbDbContext>
{
    public RfbDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<RfbDbContext>().UseNpgsql("Host=unused;Database=unused", RfbDbContext.Configure).Options);
}
