using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0015 §1 (design U6): openapi/vetoable.json is the contract; the endpoints and their answers must keep it.</summary>
public class OpenApiContractTests
{
    /// <summary>The document Microsoft.AspNetCore.OpenApi generates from a host that maps only the library's endpoints.</summary>
    public static async Task<OpenApiDocument> GeneratedAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        b.Services.AddOpenApi();
        b.Services.ConfigureHttpJsonOptions(o => VetoableHttpJson.CopyTo(o.SerializerOptions)); // the schemas of what is really written
        await using var app = b.Build();
        app.MapOpenApi();
        app.MapVetoableChangeSets();
        app.MapVetoableRecords();
        app.MapVetoableAudit();
        app.MapVetoableAgentRuns();
        app.MapVetoableAgents();
        app.MapVetoableReviewRecord();
        app.MapVetoableSettings();
        app.MapVetoableAgentChat();
        app.MapVetoableQuestions();
        app.MapVetoableMeta();
        app.MapVetoableEvents();
        await app.StartAsync();
        return OpenApiDocument.Load(await app.GetTestClient().GetStringAsync("/openapi/v1.json"));
    }

    [Fact]
    public async Task The_document_and_the_mapped_endpoints_agree()
    {
        var contract = OpenApiDocument.Contract();
        var generated = await GeneratedAsync();
        var differences = new List<string>();

        var ours = contract.Operations();
        var theirs = generated.Operations();
        foreach (var op in ours.Keys.Except(theirs.Keys)) differences.Add($"{op}: in the document, not mapped");
        foreach (var op in theirs.Keys.Except(ours.Keys)) differences.Add($"{op}: mapped, not in the document");
        foreach (var op in ours.Keys.Intersect(theirs.Keys))
            Compare(op, contract.Describe(ours[op]), generated.Describe(theirs[op]), differences);

        foreach (var name in contract.UsedSchemas())
            Compare($"schema {name}", contract.DescribeSchema(name), generated.DescribeSchema(name), differences);
        foreach (var name in generated.UsedSchemas().Except(contract.UsedSchemas()))
            differences.Add($"schema {name}: used by the endpoints, not in the document");

        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    private static void Compare(string what, IEnumerable<string> document, IEnumerable<string> endpoints, List<string> differences)
    {
        var d = document.ToHashSet();
        var e = endpoints.ToHashSet();
        foreach (var line in d.Except(e)) differences.Add($"{what}: document says '{line}', the endpoints do not");
        foreach (var line in e.Except(d)) differences.Add($"{what}: the endpoints say '{line}', the document does not");
    }

    [Fact]
    public void The_response_check_itself_catches_an_undeclared_property_a_missing_one_and_a_wrong_null()
    {
        var doc = OpenApiDocument.Contract();
        var schema = JsonNode.Parse("""{"$ref": "#/components/schemas/DecisionView"}""")!;
        JsonElement Of(string json) => JsonDocument.Parse(json).RootElement;
        Assert.Empty(SchemaCheck.Errors(doc, schema, Of("""{"approverId":"a","approverName":"A","decision":"Approve","atUtc":"2026-12-09T10:00:00Z","reason":null,"askedQuestions":0,"selfApprovalInDevelopment":false}""")));
        Assert.Contains(SchemaCheck.Errors(doc, schema, Of("""{"approverId":"a","approverName":"A","decision":"Approve","atUtc":"2026-12-09T10:00:00Z","reason":null,"askedQuestions":0,"selfApprovalInDevelopment":false,"x":1}""")), e => e.Contains("$.x"));
        Assert.Contains(SchemaCheck.Errors(doc, schema, Of("""{"approverId":"a","approverName":"A","decision":"Approve","reason":null,"askedQuestions":0,"selfApprovalInDevelopment":false}""")), e => e.Contains("atUtc"));
        Assert.Contains(SchemaCheck.Errors(doc, schema, Of("""{"approverId":null,"approverName":"A","decision":"Approve","atUtc":"2026-12-09T10:00:00Z","reason":null,"askedQuestions":0,"selfApprovalInDevelopment":false}""")), e => e.Contains("approverId"));
        Assert.Contains(SchemaCheck.Errors(doc, schema, Of("""{"approverId":"a","approverName":"A","decision":"Maybe","atUtc":"2026-12-09T10:00:00Z","reason":null,"askedQuestions":0,"selfApprovalInDevelopment":false}""")), e => e.Contains("enum"));
    }

    [Fact]
    public async Task Every_answer_of_a_real_host_is_documented_and_matches_its_schema()
    {
        await using var shop = new WebShop();
        var calls = new ContractCalls(shop);
        const string list = "/vetoable/changesets", one = "/vetoable/changesets/{id}";
        await calls.Send(null, "GET", list, list);
        await calls.Send("priya", "GET", list, list + "?status=Nonsense");
        var id = (await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } })).GetProperty("id").GetGuid();
        await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 60m, reason = "damaged" } });
        await calls.Send("jordan", "POST", list, list, new { action = "nope", arguments = new { } });
        await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue" });
        await calls.Send("priya", "GET", list, list);
        await calls.Send("priya", "GET", list, list + "?view=waiting-for-me&limit=1");
        await calls.Send("priya", "GET", list, list + "?limit=0");
        await calls.Send("priya", "GET", one, $"{list}/{id}");
        await calls.Send("priya", "GET", one, $"{list}/{Guid.NewGuid()}");
        await calls.Send("jordan", "POST", one + "/approve", $"{list}/{id}/approve", new { });
        await calls.Send("priya", "POST", one + "/approve", $"{list}/{id}/approve", new { reason = "ok" });
        await calls.Send("priya", "POST", one + "/approve", $"{list}/{id}/approve", new { });
        await calls.Send("marcus", "POST", one + "/approve", $"{list}/{id}/approve", headers: r => r.Headers.TryAddWithoutValidation("If-Match", "\"v1\""));
        await calls.Send("marcus", "POST", one + "/approve", $"{list}/{id}/approve", headers: r => r.Headers.TryAddWithoutValidation("If-Match", "v1"));
        await calls.Send("marcus", "POST", one + "/approve", $"{list}/{id}/approve");
        await calls.Send("marcus", "POST", one + "/apply", $"{list}/{id}/apply");
        await calls.Send("priya", "POST", one + "/revert", $"{list}/{id}/revert");
        var second = (await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 5m, reason = "late" } })).GetProperty("id").GetGuid();
        const string questions = one + "/questions"; // ADR 0023: asked while waiting, read back, refused once decided
        var qid = Guid.NewGuid();
        await calls.Send("priya", "POST", questions, $"{list}/{second}/questions", new { id = qid, text = "why 5?" });
        await calls.Send("priya", "POST", questions, $"{list}/{second}/questions", new { id = qid, text = "why 5?" });
        await calls.Send("priya", "POST", questions, $"{list}/{second}/questions", new { id = Guid.NewGuid(), text = "" });
        await calls.Send("priya", "GET", questions, $"{list}/{second}/questions?limit=1");
        await calls.Send("priya", "GET", questions, $"{list}/{second}/questions?cursor=nope");
        await calls.Send("bob", "GET", questions, $"{list}/{second}/questions");
        await calls.Send(null, "GET", questions, $"{list}/{second}/questions");
        await calls.Send("priya", "POST", questions, $"{list}/{id}/questions", new { id = Guid.NewGuid(), text = "after?" });
        await calls.Send("jordan", "POST", one + "/withdraw", $"{list}/{second}/withdraw");
        await calls.Send("priya", "POST", one + "/reject", $"{list}/{second}/reject", new { reason = "too late" });
        var third = (await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 6m, reason = "late" } })).GetProperty("id").GetGuid();
        await calls.Send("priya", "POST", one + "/reject", $"{list}/{third}/reject", new { reason = "photo, please" });
        const string summary = "/vetoable/records/{entity}/summary", history = "/vetoable/records/{entity}/history";
        await calls.Send("priya", "GET", list, list + "?record=Order:1048&status=Pending,Applied,Rejected,Withdrawn,Reverted");
        await calls.Send("priya", "GET", list, list + "?record=nonsense");
        await calls.Send("priya", "GET", summary, "/vetoable/records/Order/summary?key=1048");
        await calls.Send("priya", "GET", summary, "/vetoable/records/Order/summary?key=9999");
        await calls.Send("priya", "GET", summary, "/vetoable/records/Order/summary");
        await calls.Send("bob", "GET", summary, "/vetoable/records/Order/summary?key=1048");
        await calls.Send(null, "GET", summary, "/vetoable/records/Order/summary?key=1048");
        await calls.Send("priya", "GET", history, "/vetoable/records/Order/history?key=1048&limit=2");
        await calls.Send("priya", "GET", history, "/vetoable/records/Order/history?key=1048&limit=0");
        await calls.Send("bob", "GET", history, "/vetoable/records/Order/history?key=1048");
        await calls.Send(null, "GET", history, "/vetoable/records/Order/history?key=1048");
        const string audit = "/vetoable/audit";
        await calls.Send("jordan", "GET", audit, $"{audit}?changeSet={id}");
        await calls.Send("jordan", "GET", audit, audit);
        await calls.Send("bob", "GET", audit, $"{audit}?changeSet={id}");
        await calls.Send("jordan", "GET", audit, $"{audit}?limit=0&changeSet={id}");
        await calls.Send(null, "GET", audit, audit);
        await calls.Send("jordan", "GET", audit + "/verify", $"{audit}/verify?changeSet={id}");
        await calls.Send("jordan", "GET", audit + "/verify", $"{audit}/verify");
        await calls.Send("bob", "GET", audit + "/verify", $"{audit}/verify?changeSet={id}");
        await calls.Send(null, "GET", audit + "/verify", $"{audit}/verify");
        await calls.Send("jordan", "GET", audit + "/export", $"{audit}/export");
        await calls.Send("jordan", "GET", audit + "/export", $"{audit}/export?from=never");
        await calls.Send(null, "GET", audit + "/export", $"{audit}/export");
        const string runs = "/vetoable/agents/runs";
        await AgentRunTests.Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), id);
        await calls.Send("jordan", "GET", runs, runs);
        await calls.Send("jordan", "GET", runs, $"{runs}?limit=0");
        await calls.Send(null, "GET", runs, runs);
        await calls.Send("jordan", "GET", runs + "/{id}", $"{runs}/chat:jordan?limit=2");
        await calls.Send("jordan", "GET", runs + "/{id}", $"{runs}/chat:jordan?cursor=nope");
        await calls.Send("priya", "GET", runs + "/{id}", $"{runs}/chat:jordan");
        await calls.Send(null, "GET", runs + "/{id}", $"{runs}/chat:jordan");
        const string agents = "/vetoable/agents";
        await calls.Send("jordan", "GET", agents, agents);
        await calls.Send(null, "GET", agents, agents);
        await calls.Send("jordan", "GET", agents + "/{id}/view", $"{agents}/agent:refunds/view");
        await calls.Send("jordan", "GET", agents + "/{id}/view", $"{agents}/agent:refunds/view?for=priya");
        await calls.Send("jordan", "GET", agents + "/{id}/view", $"{agents}/agent:nobody/view");
        await calls.Send(null, "GET", agents + "/{id}/view", $"{agents}/agent:refunds/view");
        const string chat = "/vetoable/agents/chat/conversations", messages = chat + "/{id}/messages";
        var conversation = (await calls.Send("jordan", "POST", chat, chat)).GetProperty("id").GetString();
        await calls.Send(null, "POST", chat, chat);
        await calls.Send("jordan", "POST", messages, $"{chat}/{conversation}/messages", new { clientMessageId = "m1", text = "refund 5 on 1048" });
        await calls.Send("jordan", "POST", messages, $"{chat}/{conversation}/messages", new { clientMessageId = "", text = "hi" });
        await calls.Send("priya", "POST", messages, $"{chat}/{conversation}/messages", new { clientMessageId = "m2", text = "hi" });
        await calls.Send("jordan", "GET", messages, $"{chat}/{conversation}/messages?limit=2");
        await calls.Send("jordan", "GET", messages, $"{chat}/{conversation}/messages?cursor=nope");
        await calls.Send("priya", "GET", messages, $"{chat}/{conversation}/messages");
        await calls.Send("jordan", "GET", chat, chat);
        await calls.Send("jordan", "GET", chat, $"{chat}?limit=1");
        await calls.Send("jordan", "GET", chat, $"{chat}?cursor=nope");
        await calls.Send(null, "GET", chat, chat);
        await calls.Send("priya", "GET", "/vetoable/meta", "/vetoable/meta");
        await calls.Send(null, "GET", "/vetoable/meta", "/vetoable/meta");
        await calls.Send("priya", "GET", "/vetoable/events", "/vetoable/events");
        await calls.Send(null, "GET", "/vetoable/events", "/vetoable/events");

        Assert.True(calls.Errors.Count == 0, string.Join("\n", calls.Errors));
        Assert.Superset(new HashSet<string> { "200", "201", "400", "401", "403", "404", "409", "412", "422" }, calls.Statuses);
        // ADR 0015 §3: the code says what happened, the same way for every endpoint.
        var codes = new Dictionary<string, string>
        {
            ["400"] = "bad-request", ["401"] = "unauthenticated", ["403"] = "forbidden", ["404"] = "not-found", ["409"] = "conflict",
            ["412"] = "version-mismatch", ["422"] = "refused",
        };
        Assert.All(calls.Problems, p => Assert.Equal(codes[p.Status], p.Code));
    }

    [Fact]
    public async Task The_hosts_json_settings_do_not_change_the_contract()
    {
        await using var shop = new WebShop(b => b.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = null; // PascalCase
            o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.WriteAsString;
        }));
        var calls = new ContractCalls(shop);
        const string list = "/vetoable/changesets";
        var id = (await calls.Send("jordan", "POST", list, list, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } })).GetProperty("id").GetGuid();
        await calls.Send("priya", "GET", list + "/{id}", $"{list}/{id}");
        await calls.Send(null, "GET", list, list);
        Assert.True(calls.Errors.Count == 0, string.Join("\n", calls.Errors));
    }
}

/// <summary>Sends requests to a real host and checks each answer against the operation and status in the contract.</summary>
public sealed class ContractCalls(WebShop shop, OpenApiDocument? contract = null)
{
    private readonly OpenApiDocument _doc = contract ?? OpenApiDocument.Contract();
    public List<string> Errors { get; } = [];
    public HashSet<string> Statuses { get; } = [];
    public List<(string Status, string? Code)> Problems { get; } = [];

    public async Task<JsonElement> Send(string? user, string method, string template, string path, object? body = null,
        Action<HttpRequestMessage>? headers = null)
    {
        using var http = shop.Http(user is null ? null : shop.Token(user));
        using var req = new HttpRequestMessage(new HttpMethod(method), path) { Content = body is null ? null : JsonContent.Create(body) };
        headers?.Invoke(req);
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var status = ((int)res.StatusCode).ToString();
        Statuses.Add(status);
        var where = $"{method} {path} -> {status}";
        if (!_doc.Operations().TryGetValue($"{method} {template}", out var op)) { Errors.Add($"{where}: no such operation"); return default; }
        if (op["responses"]![status] is not { } documented) { Errors.Add($"{where}: status not documented"); return default; }
        foreach (var (name, header) in _doc.Resolve(documented)["headers"]?.AsObject() ?? [])
            if (_doc.Resolve(header!)["required"]?.GetValue<bool>() == true && !res.Headers.Contains(name)) Errors.Add($"{where}: no {name} header");
        var type = res.Content.Headers.ContentType?.MediaType ?? "";
        if (type is "text/event-stream" or "application/x-ndjson") return default; // streams: their lines are tested where they are made
        var raw = await res.Content.ReadAsStringAsync();
        var content = _doc.Resolve(documented)["content"]?.AsObject();
        if (content is null) { if (raw.Length > 0) Errors.Add($"{where}: a body the document does not describe"); return default; }
        if (content[type] is not { } media) { Errors.Add($"{where}: content type '{type}' not documented ({raw})"); return default; }
        var json = JsonDocument.Parse(raw).RootElement.Clone();
        if (type == "application/problem+json") Problems.Add((status, json.TryGetProperty("code", out var c) ? c.GetString() : null));
        Errors.AddRange(SchemaCheck.Errors(_doc, media["schema"]!, json).Select(e => $"{where}: {e}"));
        return json;
    }
}
