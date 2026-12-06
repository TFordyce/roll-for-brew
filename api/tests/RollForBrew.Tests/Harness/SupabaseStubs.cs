namespace RollForBrew.Tests.Harness;

public static class SupabaseStubs
{
    /// <summary>supabase-stubs.sql, shared with scripts/ef-scaffold.mjs.</summary>
    public static string Sql { get; } = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Harness", "supabase-stubs.sql"));
}
