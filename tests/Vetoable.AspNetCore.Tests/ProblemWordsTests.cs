using System.Text.RegularExpressions;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §18 (QA pass 6, P14): a problem's detail is a sentence for people; the status and code are for programs.</summary>
public class ProblemWordsTests
{
    private const string P = "/vetoable/changesets";

    [Fact]
    public async Task No_refusal_a_person_reads_starts_with_a_status_code_or_speaks_to_developers()
    {
        await using var shop = new WebShop();
        var jordan = shop.Http(shop.Token("jordan"));
        var refund = (await jordan.Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 5m, reason = "late" } })).Body.GetProperty("id").GetGuid();
        var problems = new List<(int Status, string Body)>();
        async Task Add(HttpClient http, HttpMethod m, string path, object? body = null)
        {
            var (status, json, _) = await http.Send(m, path, body);
            problems.Add((status, json.GetRawText()));
        }
        await Add(jordan, HttpMethod.Post, $"{P}/{refund}/approve", new { });                    // 403: one's own change
        await Add(jordan, HttpMethod.Get, $"{P}/{Guid.NewGuid()}");                               // 404
        await Add(jordan, HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 500m, reason = "x" } }); // the limit
        await Add(shop.Http(shop.Token("priya")), HttpMethod.Post, $"{P}/{refund}/revert");       // not applied
        await Add(jordan, HttpMethod.Get, "/vetoable/agents");                                    // 403: administrators only
        await Add(jordan, HttpMethod.Get, $"{P}?limit=0");                                        // 400
        Assert.All(problems, p =>
        {
            Assert.InRange(p.Status, 400, 499);
            var detail = System.Text.Json.JsonDocument.Parse(p.Body).RootElement.GetProperty("detail").GetString()!;
            Assert.False(Regex.IsMatch(detail, @"^\s*\d{3}\b"), $"{p.Status}: \"{detail}\" starts with a status code");
            Assert.DoesNotContain("Declare Undo", detail);
        });
    }
}
