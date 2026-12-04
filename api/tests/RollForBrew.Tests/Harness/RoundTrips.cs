using System.Diagnostics;

namespace RollForBrew.Tests.Harness;

/// <summary>Records every statement Npgsql sends to one database while it is in scope, from
/// Npgsql's own ActivitySource: one activity per command or batch, so the count is the
/// number of round trips. Commit, rollback and connection opens are not counted.</summary>
public sealed class RoundTrips : IDisposable
{
    private readonly List<string> _statements = [];
    private readonly ActivityListener _listener;

    public RoundTrips(string database)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = src => src.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                // Physical connection opens are traced too, with no query text; they depend on
                // the pool, not the command, so they are not counted.
                if (!Equals(a.GetTagItem("db.namespace"), database) || a.GetTagItem("db.query.text") is not string q) return;
                lock (_statements) _statements.Add(q);
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<string> Statements
    {
        get { lock (_statements) return [.. _statements]; }
    }

    /// <summary>Asserts the trip count, showing every statement when it differs.</summary>
    public void AssertCount(int expected)
    {
        var s = Statements;
        Assert.True(s.Count == expected,
            $"expected {expected} round trips, saw {s.Count}:\n" + string.Join("\n---\n", s));
    }

    public void Dispose() => _listener.Dispose();
}
