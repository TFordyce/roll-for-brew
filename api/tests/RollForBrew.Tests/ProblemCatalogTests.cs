using System.Text.RegularExpressions;
using RollForBrew.Domain;

namespace RollForBrew.Tests;

public class ProblemCatalogTests
{
    private static string FindErrorCodesDoc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "docs", "port", "error-codes.md");
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException("docs/port/error-codes.md");
    }

    [Fact]
    public void Catalog_matches_docs_port_error_codes()
    {
        var rows = Regex.Matches(File.ReadAllText(FindErrorCodesDoc()), @"^\| (RFB\d{2}) \| `([a-z_]+)` \| (\d{3}) \|", RegexOptions.Multiline)
            .Select(m => (Sql: m.Groups[1].Value, Code: m.Groups[2].Value, Status: int.Parse(m.Groups[3].Value)))
            .ToList();

        Assert.NotEmpty(rows);
        foreach (var r in rows)
        {
            var refusal = Refusals.Find(r.Code);
            Assert.NotNull(refusal);
            Assert.Equal(r.Code, refusal.Code);
            Assert.Equal(r.Status, refusal.Status);
        }
    }

    [Fact]
    public void Codes_are_unique_and_non_empty()
    {
        Assert.NotEmpty(Refusals.All);
        Assert.All(Refusals.All, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Code));
            Assert.False(string.IsNullOrWhiteSpace(r.Title));
        });
        Assert.Equal(Refusals.All.Count, Refusals.All.Select(c => c.Code).Distinct().Count());
    }

    [Fact]
    public void Unknown_code_is_not_found() => Assert.Null(Refusals.Find("does_not_exist"));
}
