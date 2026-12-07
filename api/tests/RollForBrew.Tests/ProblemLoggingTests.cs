using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using RollForBrew.Api.Problems;

namespace RollForBrew.Tests;

// A 4xx ProblemException is an expected refusal: one Information line with status, code and route, no stack trace,
// and no ERROR from the exception-handler middleware. A 5xx ProblemException or any other exception still logs at
// ERROR with the exception attached.
public class ProblemLoggingTests
{
    private sealed record Entry(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class Capture : ILoggerProvider
    {
        public readonly ConcurrentQueue<Entry> Entries = new();
        public ILogger CreateLogger(string category) => new Logger(category, Entries);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<Entry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e,
                Func<TState, Exception?, string> format) =>
                entries.Enqueue(new Entry(category, level, format(state, e), e));
        }
    }

    private static async Task<(HttpStatusCode Status, Entry[] Logs)> Get(string path)
    {
        var capture = new Capture();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders().AddProvider(capture).SetMinimumLevel(LogLevel.Trace);
        await using var app = builder.Build();
        app.UseProblemHandling();
        app.MapPost("/rooms/{roomId}/rounds", (string roomId) =>
        {
            throw new ProblemException("round_in_progress", ProblemClass.State,
                "A round is already in progress in this room.");
        });
        app.MapGet("/players/{id}", (string id) =>
        {
            throw new ProblemException("player_not_found", ProblemClass.Missing, "Player not found.");
        });
        app.MapGet("/unavailable", () =>
        {
            throw new ProblemException("unavailable", ProblemClass.Unavailable, "Try again.");
        });
        app.MapGet("/boom", () => { throw new InvalidOperationException("boom"); });
        await app.StartAsync();

        var client = app.GetTestClient();
        var res = path == "/rooms/r1/rounds" ? await client.PostAsync(path, null) : await client.GetAsync(path);
        return (res.StatusCode, capture.Entries.ToArray());
    }

    [Theory]
    [InlineData("/rooms/r1/rounds", HttpStatusCode.Conflict, "rfb-problem 409 round_in_progress POST /rooms/{roomId}/rounds")]
    [InlineData("/players/p1", HttpStatusCode.NotFound, "rfb-problem 404 player_not_found GET /players/{id}")]
    public async Task A_4xx_refusal_logs_one_information_line_without_a_stack(string path, HttpStatusCode status,
        string line)
    {
        var (code, logs) = await Get(path);

        Assert.Equal(status, code);
        Assert.DoesNotContain(logs, l => l.Level >= LogLevel.Warning);
        Assert.DoesNotContain(logs, l => l.Exception is not null);
        var entry = Assert.Single(logs, l => l.Message.StartsWith("rfb-problem"));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(line, entry.Message);
    }

    [Theory]
    [InlineData("/unavailable", HttpStatusCode.ServiceUnavailable, typeof(ProblemException))]
    [InlineData("/boom", HttpStatusCode.InternalServerError, typeof(InvalidOperationException))]
    public async Task A_5xx_or_unexpected_exception_still_logs_an_error_with_the_exception(string path,
        HttpStatusCode status, Type exceptionType)
    {
        var (code, logs) = await Get(path);

        Assert.Equal(status, code);
        var error = Assert.Single(logs, l => l.Level == LogLevel.Error);
        Assert.IsType(exceptionType, error.Exception);
        Assert.DoesNotContain(logs, l => l.Message.StartsWith("rfb-problem"));
    }
}
