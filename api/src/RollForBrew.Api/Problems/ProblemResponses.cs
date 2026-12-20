using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging;
using RollForBrew.Domain;

namespace RollForBrew.Api.Problems;

public static class ProblemResponses
{
    public const string ContentType = "application/problem+json";

    public static async Task WriteAsync(HttpContext ctx, int status, string code, string title, string? detail = null)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = ContentType;
        var body = new Dictionary<string, object?>
        {
            ["type"] = $"urn:rfb:problem:{code}",
            ["title"] = title,
            ["status"] = status,
            ["code"] = code,
        };
        if (detail is not null) body["detail"] = detail;
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(body));
    }

    // A 4xx RefusalException is an expected refusal ("A round is already in progress", "Player not found"), so it is
    // logged here at Information with its status, code and route and no stack trace, and the middleware's own
    // ERROR-with-stack diagnostic is suppressed for it. Anything else, including a 5xx RefusalException, keeps that
    // diagnostic.
    public static IApplicationBuilder UseProblemHandling(this IApplicationBuilder app) =>
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            SuppressDiagnosticsCallback = c => IsRefusal(c.Exception),
            ExceptionHandler = async ctx =>
            {
                var feature = ctx.Features.Get<IExceptionHandlerFeature>();
                if (feature?.Error is RefusalException p)
                {
                    if (IsRefusal(p))
                        ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ProblemResponses))
                            .LogInformation("rfb-problem {Status} {Code} {Method} {Route}",
                                p.Status, p.Code, ctx.Request.Method, RouteOf(feature));
                    await WriteAsync(ctx, p.Status, p.Code, p.Title, p.Detail);
                }
                else
                    await WriteAsync(ctx, 500, "internal_error", "Something went wrong.");
            },
        });

    private static bool IsRefusal(Exception e) => e is RefusalException { Status: < 500 };

    private static string RouteOf(IExceptionHandlerFeature feature) =>
        (feature.Endpoint as RouteEndpoint)?.RoutePattern.RawText ?? feature.Path;

    public static IApplicationBuilder UseStatusCodeProblems(this IApplicationBuilder app) =>
        app.UseStatusCodePages(async c =>
        {
            var ctx = c.HttpContext;
            if (ctx.Response.ContentType is not null) return;
            var (code, title) = ctx.Response.StatusCode switch
            {
                401 => ("unauthenticated", "Sign in again."),
                403 => ("forbidden", "You do not have access to that."),
                404 => ("not_found", "Not found."),
                405 => ("method_not_allowed", "Method not allowed."),
                _ => ("error", "The request failed."),
            };
            await WriteAsync(ctx, ctx.Response.StatusCode, code, title);
        });
}
