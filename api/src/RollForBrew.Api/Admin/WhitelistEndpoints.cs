using System.Text.RegularExpressions;
using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.Admin;

/// <summary>#679: the whitelist, managed from the admin page. It replaces the <c>whitelist:add</c> script, which wrote
/// to <c>/rest/v1/whitelist</c> with the service-role key and stops working once the Data API is off (#667). The Auth
/// hooks match <c>lower(email)</c>, so emails are stored trimmed and lowercased, and every match here ignores case
/// too: a row typed into the SQL editor in mixed case still counts.</summary>
public static partial class WhitelistEndpoints
{
    /// <summary>An address with something on each side of one <c>@</c> and a dot in the domain, which is all the
    /// old script checked. Google decides what is really deliverable.</summary>
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailShape();

    /// <summary>RFC 5321's limit on a forward path.</summary>
    private const int MaxEmailLength = 254;

    /// <summary>Enough for a whole office pasted in at once, small enough to keep one request quick.</summary>
    public const int MaxEmailsPerRequest = 100;

    public sealed record WhitelistEntry(string Email, DateTime CreatedAt);

    public sealed record AddWhitelistRequest(List<string>? Emails);

    /// <summary>Both lists hold normalised emails in the order they were sent, without repeats.</summary>
    public sealed record AddWhitelistResponse(List<string> Added, List<string> AlreadyWhitelisted);

    public static IEndpointRouteBuilder MapWhitelist(this IEndpointRouteBuilder app)
    {
        app.MapGet("/admin/whitelist", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), async s =>
            {
                await AdminEndpoints.RequireAdmin(s, "admin_required", ct);
                return await List(s, ct);
            }, ct)))
            .Produces<List<WhitelistEntry>>().WithName("adminListWhitelist");

        app.MapPost("/admin/whitelist", async (AddWhitelistRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Filler(http.GetCaller(), async s =>
            {
                await AdminEndpoints.RequireAdmin(s, "admin_required", ct);
                return await Add(s, Normalise(body.Emails), ct);
            }, ct)))
            .Produces<AddWhitelistResponse>().WithName("adminAddToWhitelist");

        app.MapDelete("/admin/whitelist/{email}", async (string email, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            await store.Filler(http.GetCaller(), async s =>
            {
                await AdminEndpoints.RequireAdmin(s, "admin_required", ct);
                await Remove(s, email.Trim().ToLowerInvariant(), ct);
                return 0;
            }, ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithName("adminRemoveFromWhitelist");
        return app;
    }

    /// <summary>Trims and lowercases each email, drops blanks and repeats, and refuses the whole request if any email
    /// is malformed, so a typo never half-applies a paste. Runs after the admin check, so a non-admin learns nothing
    /// from it.</summary>
    public static List<string> Normalise(IEnumerable<string>? emails)
    {
        var cleaned = (emails ?? []).Select(e => (e ?? "").Trim().ToLowerInvariant()).Where(e => e.Length > 0).Distinct().ToList();
        if (cleaned.Count == 0) throw new CommandRefusal("whitelist_emails_required", "send at least one email");
        if (cleaned.Count > MaxEmailsPerRequest)
            throw new CommandRefusal("whitelist_too_many_emails", $"send at most {MaxEmailsPerRequest} emails at once");
        var invalid = cleaned.Where(e => e.Length > MaxEmailLength || !EmailShape().IsMatch(e)).ToList();
        if (invalid.Count > 0) throw new CommandRefusal("whitelist_email_invalid", $"not a valid email: {string.Join(", ", invalid)}");
        return cleaned;
    }

    private static async Task<List<WhitelistEntry>> List(StoreSession s, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select email, created_at from public.whitelist order by lower(email)", s.Connection, s.Transaction);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<WhitelistEntry>();
        while (await r.ReadAsync(ct)) rows.Add(new WhitelistEntry(r.GetString(0), r.GetDateTime(1)));
        return rows;
    }

    /// <summary>One statement: an email already on the list in any case is skipped, the rest go in. <c>on conflict</c>
    /// covers a concurrent add of the same email, which then counts as already whitelisted.</summary>
    private static async Task<AddWhitelistResponse> Add(StoreSession s, List<string> emails, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            insert into public.whitelist (email)
            select e from unnest(@emails::text[]) e
             where not exists (select 1 from public.whitelist w where lower(w.email) = e)
            on conflict (email) do nothing
            returning email
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("emails", emails.ToArray());
        var inserted = new HashSet<string>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) inserted.Add(r.GetString(0));
        return new AddWhitelistResponse(
            emails.Where(inserted.Contains).ToList(),
            emails.Where(e => !inserted.Contains(e)).ToList());
    }

    /// <summary>Removes every row matching the email in any case. The player keeps their account and history; the
    /// Custom Access Token hook refuses their next token, so they are locked out at their next sign-in or refresh.</summary>
    private static async Task Remove(StoreSession s, string email, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("delete from public.whitelist where lower(email) = @email", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("email", email);
        if (await cmd.ExecuteNonQueryAsync(ct) == 0)
            throw new CommandRefusal("whitelist_email_not_found", "that email is not on the whitelist");
    }
}
