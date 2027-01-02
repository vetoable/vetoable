using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0030 step 1: GET /vetoable/settings - the closed right, every group read from a host configured away from the defaults, what
/// is never returned (secrets, rules written as code are not run), and /meta.
/// </summary>
public class SettingsEndpointTests
{
    private const string S = "/vetoable/settings";
    private const string PlantedConnection = "Server=db.internal;Database=shop;User Id=sa;Password=Sup3rS3cret!Pass;";
    private const string PlantedKey = "sk-ant-api03-PLANTED-KEY-0123456789abcdef";
    private const string PlantedInstructions = "Use the vendor token tok_live_PLANTED_9f8e7d when asked.";

    private sealed class TestPackage : IVetoablePackage
    {
        public string PackageId => "fake";
        public string Name => "Fake package";
        public string Version => "1.2.3";
        public IReadOnlyList<string> Features => ["notes"];
        public IReadOnlyList<string> Rights => ["lessons.manage"];
    }

    private static WebShop Shop(string? viewers = "nora", Action<WebApplicationBuilder>? more = null, Action<VetoableBuilder>? vetoable = null,
        Action<WebApplication>? map = null, string? environment = null) => new(b =>
    {
        if (viewers is not null) b.Configuration["Vetoable:SettingsViewers"] = viewers;
        more?.Invoke(b);
    }, vetoable, map, environment);

    /// <summary>A rule the app wrote: the settings page must show "set in code" and never run it.</summary>
    private static T Never<T>(string what) => throw new InvalidOperationException($"{what} was run for the settings page.");

    /// <summary>A host configured away from every default the page shows.</summary>
    private static WebShop Full() => Shop(more: b =>
    {
        b.Configuration["ConnectionStrings:Default"] = PlantedConnection;
        b.Configuration["Anthropic:ApiKey"] = PlantedKey;
        b.Configuration["Vetoable:ApiKey"] = PlantedKey; // under Vetoable's own section too: only the named lists are read
        b.Configuration["Vetoable:SensitiveReaders"] = string.Join(",", Enumerable.Range(1, 25).Select(i => $"reader{i:00}"));
        b.Configuration["Vetoable:Auditors"] = "jordan";
        b.Configuration["Vetoable:Rights:lessons.manage"] = "priya";
        b.Services.AddVetoablePackage(new TestPackage());
        b.Services.AddVetoableBackground<ShopDb>(o => { o.MaxAttempts = 3; o.Lease = TimeSpan.FromSeconds(90); o.Interval = TimeSpan.FromSeconds(5); o.Batch = 7; });
        b.Services.Replace(ServiceDescriptor.Singleton(new AgentChatOptions
        {
            StaffAgentId = "agent:refunds", CustomerAgentId = "agent:front-desk", Instructions = PlantedInstructions, MaxMessageLength = 500,
            Limits = new AgentLimits { MaxModelCalls = 4, MaxToolCalls = 9, MaxDuration = TimeSpan.FromSeconds(45), MaxProposalsPerRun = 2, MaxProposalsPerAgent = 6, ProposalWindow = TimeSpan.FromMinutes(30) },
            OnBackgroundStep = (_, _, _) => Never<Task>("OnBackgroundStep"),
            Questions = new AgentQuestionLimits { MaxPerSuggestion = 3, MaxPerPersonPerHour = 4 },
        }));
        b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ApproveAction("parcels.ship"), p => p.RequireRole("manager")));
    }, vetoable: v =>
    {
        v.Options = new VetoableOptions { AllowSelfApprovalInDevelopment = true, AutoApplyOnFinalApproval = false, MaxApplyAttempts = 2, ShowRejectReasonsToAgents = true, Currency = "USD" };
        v.AddRowScope<Order>(_ => Never<System.Linq.Expressions.Expression<Func<Order, bool>>>("The row scope of Order"));
        v.AddRowScope<Refund, Order>(r => r.Order);
        v.AllRows<TaxRate>();
        v.AllowHttpRead("rates.example.com");
        v.MarkTriggerSafe("Orders", "OrderLog", "Stock");
        v.AcceptWeakGuard();
        v.UseJson("""
            {
              "httpRead": ["fx.example.com"],
              "agents": { "agent:helper": { "name": "Helper", "actions": ["parcels.ship"], "entities": ["Order"] } },
              "actions": { "parcels.ship": { "requiresApproval": 3, "label": "Ship a parcel" } },
              "entities": { "Refund": { "fields": { "Reason": { "sensitive": true } } }, "Shipment": { "readOnly": true } }
            }
            """);
    }, map: app => app.MapVetoableConsole("/back-office", o =>
    {
        o.Title = "Northwind approvals"; o.ReadOnly = true; o.AppPath = "/"; o.ColorScheme = "light dark";
        o.AuthorizeWith = _ => Never<bool>("AuthorizeWith");
    }), environment: "Development");

    private static async Task<JsonElement> Read(WebShop shop, string who = "nora")
    {
        var (status, body, _) = await shop.Http(shop.Token(who)).Send(HttpMethod.Get, S);
        Assert.True(status == 200, $"{status}: {(body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText())}");
        return body;
    }

    private static JsonElement Group(JsonElement view, string id) => view.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("id").GetString() == id);

    private static IEnumerable<JsonElement> Items(JsonElement group) =>
        group.GetProperty("items").EnumerateArray().Concat(group.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("items").EnumerateArray()));

    private static JsonElement Item(JsonElement group, string id)
    {
        var found = Items(group).Where(i => i.GetProperty("id").GetString() == id).ToList();
        Assert.True(found.Count == 1, $"{found.Count} items '{id}' in: {string.Join(", ", Items(group).Select(i => i.GetProperty("id").GetString()))}");
        return found[0];
    }

    private static (string Value, string Source, bool Protects) Said(JsonElement group, string id)
    {
        var i = Item(group, id);
        return (i.GetProperty("value").GetString()!, i.GetProperty("source").GetString()!, i.GetProperty("protects").GetBoolean());
    }

    private static List<string> Values(JsonElement group, string id) => Item(group, id).GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToList();

    // ---- the right -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_the_right_the_answer_is_403_or_401_and_the_right_is_closed_by_default()
    {
        await using var shop = Shop();
        Assert.Equal(200, (await shop.Http(shop.Token("nora")).Send(HttpMethod.Get, S)).Status);
        var refused = await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, S); // signed in, an approver, not on the list
        Assert.Equal(403, refused.Status);
        Assert.Equal("forbidden", refused.Body.GetProperty("code").GetString());
        Assert.DoesNotContain("groups", refused.Body.GetRawText());
        Assert.Equal(401, (await shop.Http(null).Send(HttpMethod.Get, S)).Status);
        Assert.Equal(401, (await shop.Http(shop.Token("nora", actor: "agent:assistant")).Send(HttpMethod.Get, S)).Status); // never through an agent
        Assert.Equal(401, (await shop.Http(shop.Token(null, clientId: "agent:refunds")).Send(HttpMethod.Get, S)).Status); // nor an agent alone
        Assert.Equal(401, (await shop.Http(shop.Token("nora", customer: true)).Send(HttpMethod.Get, S)).Status); // a customer with a listed id is a customer

        await using var closed = Shop(viewers: null);
        foreach (var who in new[] { "nora", "priya", "marcus", "jordan", "bob" }) Assert.Equal(403, (await closed.Http(closed.Token(who)).Send(HttpMethod.Get, S)).Status);
        var auth = closed.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.False(await auth.CanViewSettingsAsync(Principal.Human("nora"), default));
        Assert.False(await shop.Services.GetRequiredService<IVetoableAuthorizer>().CanViewSettingsAsync(Principal.Human("nora").Via(Principal.Agent("agent:x")), default));
        Assert.False(await shop.Services.GetRequiredService<IVetoableAuthorizer>().CanViewSettingsAsync(Principal.Customer("nora"), default));
    }

    [Fact]
    public async Task The_apps_policy_decides_when_there_is_one_and_who_administers_may_view_too()
    {
        await using var shop = Shop(viewers: "nora", more: b =>
        {
            b.Configuration["Vetoable:Admins"] = "marcus";
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Settings, p => p.RequireRole("support")));
        });
        Assert.Equal(200, (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, S)).Status); // support: the policy
        Assert.Equal(403, (await shop.Http(shop.Token("nora")).Send(HttpMethod.Get, S)).Status);   // the list is not read when the policy exists
        Assert.Equal(403, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, S)).Status);
        var asAdmin = await Read(shop, "marcus"); // on Vetoable:Admins: administers, so views
        Assert.Equal(("Decided by the app's policy vetoable:settings, and everyone who administers Vetoable", "policy", true), Said(Group(asAdmin, "visibility"), "visibility.settingsViewers"));

        await using var byList = Shop(viewers: "nora", more: b => b.Configuration["Vetoable:Admins"] = "marcus");
        var view = Group(await Read(byList, "marcus"), "visibility");
        Assert.Equal(("The people on the list Vetoable:SettingsViewers, and everyone who administers Vetoable", "appsettings", true), Said(view, "visibility.settingsViewers"));
        Assert.Equal(["nora"], Values(view, "visibility.settingsViewers"));
        Assert.Equal(["marcus"], Values(view, "visibility.admins"));
    }

    [Fact]
    public async Task The_staff_gate_comes_first()
    {
        await using var shop = Shop(viewers: "nora", more: b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireRole("staff"))));
        Assert.Equal(403, (await shop.Http(shop.Token("nora")).Send(HttpMethod.Get, S)).Status); // listed, but not staff
        shop.Users.Roles["nora"] = ["staff"];
        var view = await Read(shop);
        Assert.Equal(("Decided by the app's policy vetoable:staff", "policy", true), Said(Group(view, "visibility"), "visibility.staff"));
    }

    [Fact]
    public async Task Meta_reports_the_feature_and_whether_I_may_view_the_settings()
    {
        await using var shop = Shop();
        var nora = (await shop.Http(shop.Token("nora")).Send(HttpMethod.Get, "/vetoable/meta")).Body;
        Assert.True(nora.GetProperty("features").GetProperty("settings").GetBoolean());
        Assert.True(nora.GetProperty("can").GetProperty("viewSettings").GetBoolean());
        Assert.Equal(VetoableSeam.Additive, nora.GetProperty("seamLevel").GetInt32());
        var priya = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body;
        Assert.True(priya.GetProperty("features").GetProperty("settings").GetBoolean());
        Assert.False(priya.GetProperty("can").GetProperty("viewSettings").GetBoolean());
        Assert.False((await shop.Http(shop.Token("nora", customer: true)).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("can").GetProperty("viewSettings").GetBoolean());

        // Not mapped: no feature; the one line maps it with the rest.
        await using var bare = WebApplication.CreateBuilder().Build();
        IEnumerable<string> Features() => ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)bare).DataSources.SelectMany(d => d.Endpoints)
            .Select(e => e.Metadata.GetMetadata<VetoableFeature>()?.Name).OfType<string>();
        bare.MapVetoableMeta();
        Assert.DoesNotContain(VetoableFeature.Settings, Features());
        bare.MapVetoable();
        Assert.Contains(VetoableFeature.Settings, Features());
        Assert.Contains(VetoableFeature.Settings, VetoableFeature.All);
    }

    // ---- the groups, each from a host configured away from the defaults -------------------------------------------------------

    [Fact]
    public async Task The_groups_come_in_their_order_and_every_item_has_a_label_a_value_a_known_source_and_no_way_to_edit()
    {
        await using var shop = Full();
        var view = await Read(shop);
        Assert.Equal(SettingsGroup.Order, view.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("id").GetString()));
        var ids = new HashSet<string>();
        foreach (var g in view.GetProperty("groups").EnumerateArray())
        {
            Assert.NotEqual("", g.GetProperty("title").GetString());
            Assert.NotEqual("", g.GetProperty("about").GetString());
            Assert.NotEmpty(Items(g));
            foreach (var i in Items(g))
            {
                Assert.True(ids.Add(i.GetProperty("id").GetString()!), $"the id {i.GetProperty("id").GetString()} is used twice");
                Assert.NotEqual("", i.GetProperty("label").GetString());
                Assert.NotEqual("", i.GetProperty("value").GetString());
                Assert.Contains(i.GetProperty("source").GetString(), SettingsSource.All);
                Assert.Equal(["id", "label", "more", "protects", "source", "value", "values"], i.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)); // nothing says "editable"
                if (i.GetProperty("values").ValueKind == JsonValueKind.Null) Assert.Equal(0, i.GetProperty("more").GetInt32());
            }
        }
        Assert.DoesNotContain("editable", view.GetRawText(), StringComparison.OrdinalIgnoreCase);
        // Plain words (the windows' vocabulary): "suggestion" is the noun, and no version-control word reaches a person.
        var said = view.GetProperty("groups").EnumerateArray().SelectMany(g => new[] { g.GetProperty("title").GetString()!, g.GetProperty("about").GetString()! }
            .Concat(g.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("title").GetString()!))
            .Concat(Items(g).SelectMany(i => new[] { i.GetProperty("label").GetString()!, i.GetProperty("value").GetString()! }))).ToList();
        var notPlain = new System.Text.RegularExpressions.Regex(@"\b(changes?|proposals?|change ?sets?|pending|branch(es)?|merged?|merging|commits?|committed|pull request|rebase|checkout)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        Assert.Empty(said.Where(text => notPlain.IsMatch(text)));
        // The same host, read again: the same answer (it reads, it keeps nothing).
        Assert.Equal(view.GetRawText(), (await Read(shop)).GetRawText());
    }

    [Fact]
    public async Task Who_approves_reflects_the_options_the_actions_and_where_the_approvers_come_from()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "approvals");
        Assert.Equal(("Decided by the app's policy vetoable:approve", "policy", true), Said(g, "approvals.approvers"));
        Assert.Equal(("Nobody, unless an action has a policy of its own: the app defines no policy vetoable:propose", "default", true), Said(g, "approvals.askers")); // this host has only per-action policies
        Assert.Equal(("Yes, in the Development environment only; every such decision is marked", "code", true), Said(g, "approvals.selfApproval"));
        Assert.Equal(("No: a person applies it after the approvals", "code", false), Said(g, "approvals.autoApply"));
        Assert.Equal("default", Said(g, "approvals.policy").Source);
        Assert.True(Said(g, "approvals.policy").Protects);

        // Money with [RequiresApproval(2)] on the method.
        Assert.Equal(("2", "attribute", true), Said(g, "action:refunds.issue.approvals"));
        Assert.Equal(("Money", "attribute", true), Said(g, "action:refunds.issue.kind"));
        Assert.Equal(("7 days", "default", true), Said(g, "action:refunds.issue.expiry"));
        Assert.Equal(("Decided by the app's policy vetoable:propose:refunds.issue", "policy", true), Said(g, "action:refunds.issue.askers"));
        // An ordinary action raised to 3 in vetoable.json, with its own approve policy.
        Assert.Equal(("3", "vetoable.json", true), Said(g, "action:parcels.ship.approvals"));
        Assert.Equal(("Ordinary", "default", true), Said(g, "action:parcels.ship.kind"));
        Assert.Equal(("Decided by the app's policy vetoable:approve:parcels.ship", "policy", true), Said(g, "action:parcels.ship.approvers"));
        // Nothing declared: Vetoable's own rule.
        Assert.Equal(("1", "default", true), Said(g, "action:parcels.discard.approvals"));
        Assert.Equal(("attribute", "fixed"), (Said(g, "action:parcels.discard.name").Source, Said(g, "action:vetoable.revert.name").Source));
        var titles = g.GetProperty("sections").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetString()!, s => s.GetProperty("title").GetString());
        Assert.Equal("Refund", titles["action:refunds.issue"]);
        Assert.Equal("Take back", titles["action:vetoable.revert"]);
        Assert.Equal("Edit fields directly", titles["action:vetoable.update_fields"]);
        Assert.Equal("Ship a parcel", titles["action:parcels.ship"]);
        Assert.DoesNotContain(Items(g), i => i.GetProperty("id").GetString()!.StartsWith("action:parcels.discard.approvers", StringComparison.Ordinal)); // no policy of its own: nothing to say
    }

    [Fact]
    public async Task Who_approves_with_the_one_lines_lists_shows_the_list_and_with_none_says_nobody()
    {
        static void OneLine(WebApplicationBuilder b) => b.Services.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(sp =>
            new DefaultVetoableAuthorizer(sp.GetService<IConfiguration>(), sp.GetService<VetoableHealth>())));
        await using var shop = Shop(more: b => { OneLine(b); b.Configuration["Vetoable:Approvers"] = "priya, marcus"; });
        var view = await Read(shop);
        var g = Group(view, "approvals");
        Assert.Equal(("The people on the list Vetoable:Approvers", "appsettings", true), Said(g, "approvals.approvers"));
        Assert.Equal(["marcus", "priya"], Values(g, "approvals.approvers"));
        Assert.Equal(("Any signed-in person on the staff", "default", true), Said(g, "approvals.askers"));
        Assert.Equal(("No", "default", true), Said(g, "approvals.selfApproval"));
        Assert.Equal(("Nobody: the list Vetoable:Auditors is empty", "default", true), Said(Group(view, "visibility"), "visibility.auditors"));
        await using var adminOnly = Shop(viewers: null, more: b => { OneLine(b); b.Configuration["Vetoable:Admins"] = "marcus"; });
        Assert.Equal(("Only everyone who administers Vetoable: the list Vetoable:SettingsViewers is empty", "default", true),
            Said(Group(await Read(adminOnly, "marcus"), "visibility"), "visibility.settingsViewers"));

        await using var none = Shop(more: OneLine);
        var read = await Read(none);
        Assert.Equal(("Nobody: the list Vetoable:Approvers is empty", "default", true), Said(Group(read, "approvals"), "approvals.approvers"));
        Assert.Contains(read.GetProperty("attention").EnumerateArray(), a => a.GetProperty("kind").GetString() == "warning" && a.GetProperty("text").GetString()!.StartsWith("No approvers", StringComparison.Ordinal));
    }

    /// <summary>The host's own rights and approval rule: both are named, neither is run for anything but the right to read the page.</summary>
    private sealed class OwnRights : IVetoableAuthorizer
    {
        public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => Never<Task<bool>>("CanProposeAsync");
        public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Never<Task<bool>>("CanApproveAsync");
        public Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct) => Never<Task<bool>>("CanReadAsync");
        public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) => Never<Task<bool>>("CanReadSensitiveAsync");
        public Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => Task.FromResult(person.Id == "nora" && person.Actor is null);
    }

    private sealed class OwnPolicy : IApprovalPolicy
    {
        public ApprovalRequirement For(ActionCall action, Diff diff) => Never<ApprovalRequirement>("The approval policy");
    }

    [Fact]
    public async Task A_hosts_own_authorizer_and_approval_policy_are_named_as_code_and_not_run()
    {
        await using var shop = Shop(viewers: null, more: b =>
        {
            b.Services.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(new OwnRights()));
            b.Services.Replace(ServiceDescriptor.Singleton<IApprovalPolicy>(new OwnPolicy()));
            b.Configuration["Vetoable:Approvers"] = "priya"; // a list nobody reads: not shown as who approves
        });
        var view = await Read(shop);
        var g = Group(view, "approvals");
        Assert.Equal(("Decided by the app's own code (its IVetoableAuthorizer)", "code", true), Said(g, "approvals.approvers"));
        Assert.Equal(("Decided by the app's own approval policy (set in code)", "code", true), Said(g, "approvals.policy"));
        Assert.Equal(("At least 2; the app's own approval policy may ask for more (set in code)", "attribute", true), Said(g, "action:refunds.issue.approvals"));
        Assert.Equal(("Decided by the app's own approval policy (set in code)", "code", true), Said(g, "action:parcels.ship.approvals"));
        Assert.Equal(("Decided by the app's own approval policy (set in code)", "code", true), Said(g, "action:parcels.ship.expiry"));
        Assert.Equal("code", Said(Group(view, "visibility"), "visibility.sensitiveReaders").Source);
        Assert.Equal("Decided by the app's own code (its IVetoableAuthorizer)", Said(Group(view, "visibility"), "visibility.settingsViewers").Value);
        Assert.DoesNotContain("priya", view.GetRawText());
        Assert.Equal(403, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, S)).Status);
    }

    [Fact]
    public async Task Who_can_see_what_reflects_the_row_rules_the_lists_and_what_agents_are_told()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "visibility");
        Assert.Equal(("Only the rows the app's rule allows (set in code)", "code", true), Said(g, "rows:Order"));
        Assert.Equal(("The rows whose order the person may see (set in code)", "code", true), Said(g, "rows:Refund"));
        Assert.Equal(("Every row (said in code)", "code", true), Said(g, "rows:TaxRate"));
        Assert.Equal(("Every row: no rule is declared", "default", true), Said(g, "rows:Shipment"));
        Assert.Equal(("No", "default", true), Said(g, "visibility.requireRowScope"));
        Assert.Equal(("Yes: it reads the reason the person typed", "code", true), Said(g, "visibility.rejectReasonsToAgents"));
        Assert.Equal(("Any signed-in person who is not marked as a customer", "default", true), Said(g, "visibility.staff"));
        Assert.Equal(("Decided by the app's policy vetoable:read", "policy", true), Said(g, "visibility.readers"));
        // A long list is cut at 20 and says how many more.
        var readers = Item(g, "visibility.sensitiveReaders");
        Assert.Equal("The people on the list Vetoable:SensitiveReaders", readers.GetProperty("value").GetString());
        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"reader{i:00}"), readers.GetProperty("values").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(5, readers.GetProperty("more").GetInt32());
        Assert.Equal(["jordan"], Values(g, "visibility.auditors"));
        Assert.Equal(["priya"], Values(g, "visibility.right:lessons.manage")); // a package's named right
        Assert.Equal(("Nobody: the list Vetoable:Rights:trial.create is empty", "default", true), Said(g, "visibility.right:trial.create"));
        Assert.All(Items(g), i => Assert.True(i.GetProperty("protects").GetBoolean(), i.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Requiring_a_row_rule_for_every_entity_is_shown()
    {
        await using var shop = Shop(vetoable: v =>
        {
            v.RequireRowScope();
            v.AllRows<Order>(); v.AllRows<Refund>(); v.AllRows<TaxRate>(); v.AllRows<Shipment>(); v.AllRows<ShipmentLine>(); v.AllRows<UserRole>(); v.AllRows<Attachment>();
            v.AllRows<Parcel>(); v.AllRows<Courier>(); v.AllRows<Ledger>(); v.AllRows<Contact>(); v.AllRows<Label>();
        });
        var g = Group(await Read(shop), "visibility");
        Assert.Equal(("Yes", "code", true), Said(g, "visibility.requireRowScope"));
        Assert.All(g.GetProperty("sections")[0].GetProperty("items").EnumerateArray(), i => Assert.Equal("Every row (said in code)", i.GetProperty("value").GetString()));
    }

    [Fact]
    public async Task Agents_reflects_the_profiles_and_every_limit()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "agents");
        Assert.Equal(["agent:agent:helper", "agent:agent:refunds"], g.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Equal(["Helper", "Refunds"], g.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("title").GetString()));
        Assert.Equal(["Ship a parcel (parcels.ship)"], Values(g, "agent:agent:helper.actions"));
        Assert.Equal(("These actions", "vetoable.json", true), Said(g, "agent:agent:helper.actions"));
        Assert.Equal(["Order"], Values(g, "agent:agent:helper.entities"));
        Assert.Equal(("These actions", "code", true), Said(g, "agent:agent:refunds.actions"));
        Assert.Equal(["Refund (refunds.issue)"], Values(g, "agent:agent:refunds.actions"));
        Assert.Equal(["Order", "Refund"], Values(g, "agent:agent:refunds.entities"));

        Assert.Equal(("agent:refunds", "code", false), Said(g, "agents.staffAgent"));
        Assert.Equal(("agent:front-desk", "code", false), Said(g, "agents.customerAgent"));
        Assert.Equal(("Set in code", "code", false), Said(g, "agents.instructions"));
        Assert.Equal(("500 characters", "code", false), Said(g, "agents.maxMessageLength"));
        Assert.Equal(("4", "code", false), Said(g, "agents.run.modelCalls"));
        Assert.Equal(("9", "code", false), Said(g, "agents.run.toolCalls"));
        Assert.Equal(("45 seconds", "code", false), Said(g, "agents.run.duration"));
        Assert.Equal(("400,000", "default", false), Said(g, "agents.run.tokens"));
        Assert.Equal(("2 (not counted: no token prices are set)", "default", false), Said(g, "agents.run.cost"));
        Assert.Equal(("2", "code", false), Said(g, "agents.suggestions.perRun"));
        Assert.Equal(("6", "code", false), Said(g, "agents.suggestions.perAgent"));
        Assert.Equal(("30 minutes", "code", false), Said(g, "agents.suggestions.window"));
        Assert.Equal(("10 minutes", "default", false), Said(g, "agents.suggestions.duplicateWindow"));
        Assert.Equal("default", Said(g, "agents.resumeOn").Source);
        Assert.Contains("applied", Values(g, "agents.resumeOn"));
        Assert.Equal(("3", "code", false), Said(g, "agents.questions.perSuggestion"));
        Assert.Equal(("4", "code", false), Said(g, "agents.questions.perPerson"));
        Assert.Equal(("1 minute", "default", false), Said(g, "agents.questions.duration"));
        Assert.Equal(("agent:refunds", "code", false), Said(g, "agents.mcp.agent")); // WithVetoableTools(o => o.AgentId = ...)
        Assert.Equal(("Decided in code for every request", "code", true), Said(g, "agents.mcp.subject"));
        // Only what could mean less approval or wider visibility is marked: a profile and who the agent works for, never a limit of cost.
        Assert.Equal(["agent:agent:helper.actions", "agent:agent:helper.entities", "agent:agent:refunds.actions", "agent:agent:refunds.entities", "agents.mcp.subject", "agents.rule"],
            Items(g).Where(i => i.GetProperty("protects").GetBoolean()).Select(i => i.GetProperty("id").GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Data_shown_on_cards_reflects_what_is_declared_about_each_entity_and_field_and_where()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "cards");
        Assert.Equal(("USD", "code", false), Said(g, "cards.currency"));
        Assert.Equal(("Sensitive: an assistant and anyone without the right see ***; People and assistants may suggest an edit of it directly", "attribute", true), Said(g, "field:Order.Customer.attribute"));
        Assert.Equal(("Hidden from assistants", "attribute", true), Said(g, "field:Order.InternalNote.attribute"));
        Assert.Equal(("People and assistants may suggest an edit of it directly", "attribute", true), Said(g, "field:Order.Status.attribute"));
        Assert.Equal(("Sensitive: an assistant and anyone without the right see ***", "vetoable.json", true), Said(g, "field:Refund.Reason.vetoable.json"));
        Assert.Equal(("Read-only for assistants: a suggestion of an assistant that would create, edit or delete a record of it is refused", "attribute", true), Said(g, "entity:TaxRate.attribute"));
        Assert.Equal(("Read-only for assistants: a suggestion of an assistant that would create, edit or delete a record of it is refused", "vetoable.json", true), Said(g, "entity:Shipment.vetoable.json"));
        Assert.Equal("Customer", Item(g, "field:Order.Customer.attribute").GetProperty("label").GetString());
        Assert.DoesNotContain(g.GetProperty("sections").EnumerateArray(), s => s.GetProperty("id").GetString() == "entity:Label"); // nothing declared: not listed
    }

    [Fact]
    public async Task A_packages_action_shows_its_right_and_that_it_is_for_people_and_its_entities_show_what_is_technical()
    {
        // A package with actions and tables of its own (FakePackage: fake_Notes, fake_Gates, the right lessons.manage).
        await using var shop = Shop(more: b =>
        {
            b.Services.AddVetoablePackage(new FakePackage(1));
            b.Services.AddScoped<FakeActions>();
            b.Configuration["Vetoable:Rights:lessons.manage"] = "priya,marcus";
        });
        var view = await Read(shop);
        var approvals = Group(view, "approvals");
        Assert.Equal(("The people on the list Vetoable:Rights:lessons.manage", "appsettings", true), Said(approvals, "action:fake.notes.gated.right"));
        Assert.Equal(["marcus", "priya"], Values(approvals, "action:fake.notes.gated.right"));
        Assert.Equal(("No: it belongs to the package fake and is for people only", "fixed", true), Said(approvals, "action:fake.notes.gated.people"));
        Assert.Equal(("1", "default", true), Said(approvals, "action:fake.notes.gated.approvals")); // the host's approval rule still counts
        Assert.Equal("Add a gated note", approvals.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "action:fake.notes.gated").GetProperty("title").GetString());
        // The host's own approve and propose policies are not asked for a package's action: nothing says they are.
        Assert.DoesNotContain(Items(approvals), i => i.GetProperty("id").GetString() is "action:fake.notes.gated.approvers" or "action:fake.notes.gated.askers");
        // An app action has neither item.
        Assert.DoesNotContain(Items(approvals), i => i.GetProperty("id").GetString() is "action:refunds.issue.right" or "action:refunds.issue.people");

        var cards = Group(view, "cards");
        Assert.Equal(("Technical: folded on a card", "attribute", false), Said(cards, "field:FakeNote.Epoch.attribute"));
        Assert.Equal(("Technical: folded on a card", "attribute", false), Said(cards, "entity:FakeGate.attribute"));
        Assert.Equal("Note", cards.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "entity:FakeNote").GetProperty("title").GetString()); // the package's [Label]
        Assert.DoesNotContain(Items(cards), i => i.GetProperty("id").GetString()!.StartsWith("field:FakeNote.Text", StringComparison.Ordinal)); // nothing declared about it
        // A package's rows are not the app's: no row rule is listed for them, and Vetoable's own tables are nowhere.
        Assert.DoesNotContain(Items(Group(view, "visibility")), i => i.GetProperty("id").GetString() is "rows:FakeNote" or "rows:FakeGate");
        Assert.DoesNotContain("ChangeSetRow", view.GetRawText());

        // With the policy vetoable:lessons.manage the policy is named instead of the list.
        await using var byPolicy = Shop(more: b =>
        {
            b.Services.AddVetoablePackage(new FakePackage(1));
            b.Services.AddScoped<FakeActions>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Right("lessons.manage"), p => p.RequireRole("manager")));
        });
        Assert.Equal(("Decided by the app's policy vetoable:lessons.manage", "policy", true), Said(Group(await Read(byPolicy), "approvals"), "action:fake.notes.gated.right"));
    }

    [Fact]
    public async Task What_is_declared_says_the_same_as_the_model_agents_get()
    {
        await using var shop = Full();
        var setup = shop.Services.GetRequiredService<VetoableSetup>();
        var model = shop.Services.GetRequiredService<SemanticModel>();
        var app = setup.Entities.Where(e => !e.Package).ToList();
        // Hidden entities are the ones the model leaves out; every other entity is in both.
        Assert.Equal(model.Entities.Select(e => e.Name).Order(), app.Where(e => e.Marks.All(m => m.What != SetupMark.Hidden)).Select(e => e.Name).Order());
        foreach (var e in model.Entities)
        {
            var said = app.Single(x => x.Name == e.Name);
            Assert.Equal(e.ReadOnly, said.Marks.Any(m => m.What == SetupMark.ReadOnly));
            bool Has(string field, string what) => said.Fields.Any(f => f.Name == field && f.Marks.Any(m => m.What == what));
            foreach (var f in e.Fields)
            {
                Assert.False(Has(f.Name, SetupMark.Hidden), $"{e.Name}.{f.Name}");
                Assert.True(f.Sensitive == Has(f.Name, SetupMark.Sensitive), $"{e.Name}.{f.Name} sensitive");
                Assert.True(f.DirectEdit == Has(f.Name, SetupMark.DirectEdit), $"{e.Name}.{f.Name} direct edit");
                Assert.True((f.Stamped is not null) == Has(f.Name, SetupMark.Stamped), $"{e.Name}.{f.Name} stamped");
                if (!e.ReadOnly && !f.IsKey) Assert.True(f.ReadOnly == Has(f.Name, SetupMark.ReadOnly), $"{e.Name}.{f.Name} read-only");
            }
            // A field the model does not have, and the setup names, was hidden on purpose.
            foreach (var f in said.Fields.Where(f => e.Fields.All(x => x.Name != f.Name))) Assert.Contains(f.Marks, m => m.What == SetupMark.Hidden);
        }
    }

    [Fact]
    public async Task Guards_reflects_the_hosts_the_triggers_and_the_weak_guard_choice()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "guards");
        Assert.Equal(["rates.example.com"], Values(g, "guards.httpRead.code"));
        Assert.Equal(("Reading only (GET, HEAD), from these hosts", "code", true), Said(g, "guards.httpRead.code"));
        Assert.Equal(["fx.example.com"], Values(g, "guards.httpRead.json"));
        Assert.Equal("vetoable.json", Said(g, "guards.httpRead.json").Source);
        Assert.Equal(("Declared safe: it writes these tables", "code", true), Said(g, "guards.trigger:Orders"));
        Assert.Equal(["OrderLog", "Stock"], Values(g, "guards.trigger:Orders"));
        Assert.Equal(("Yes: the weakness is reported at every start", "code", true), Said(g, "guards.acceptWeakGuard"));
        Assert.Equal(("10 minutes", "fixed", true), Said(g, "guards.clockWindow"));
        Assert.Equal("Not run yet: it runs before the first suggestion", Said(g, "guards.canary").Value);

        await using var plain = Shop();
        var d = Group(await Read(plain), "guards");
        Assert.Equal(("None: an action can call no other system while it runs", "default", true), Said(d, "guards.httpRead"));
        Assert.Equal(("None", "default", true), Said(d, "guards.triggers"));
        Assert.Equal(("No: the app stops instead", "default", true), Said(d, "guards.acceptWeakGuard"));
        // After the first suggestion the startup check has run.
        await plain.Http(plain.Token("jordan")).Send(HttpMethod.Post, "/vetoable/changesets", new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } });
        Assert.Equal("Passed (1 database checked)", Said(Group(await Read(plain), "guards"), "guards.canary").Value);
        plain.Services.GetRequiredService<VetoableHealth>().Warn("Vetoable's guard does not work in this setup: a test said so.");
        var after = await Read(plain);
        Assert.Equal("It found a guard that does not work here: see Needs attention", Said(Group(after, "guards"), "guards.canary").Value);
        Assert.True(after.GetProperty("degraded").GetBoolean());
    }

    [Fact]
    public async Task Background_work_reflects_whether_it_is_registered_and_its_numbers()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "background");
        Assert.StartsWith("On:", Said(g, "background.on").Value);
        Assert.Equal(("3", "code", false), Said(g, "background.maxAttempts"));
        Assert.Equal(("1 minute 30 seconds", "code", false), Said(g, "background.lease"));
        Assert.Equal(("5 seconds", "code", false), Said(g, "background.interval"));
        Assert.Equal(("7", "code", false), Said(g, "background.batch"));
        Assert.Equal(("2", "code", false), Said(g, "background.applyAttempts"));
        Assert.Equal("fixed", Said(g, "background.applyWait").Source);
        // ADR 0032: how long one instance holds an apply, and whether the store keeps the claims that make it one runner at a time.
        Assert.Equal(("2 minutes", "default", false), Said(g, "background.applyLease"));
        Assert.Equal(("Yes: a request, the background apply or another instance that comes while it is being applied runs nothing", "fixed", true), Said(g, "background.oneRunner"));

        await using var plain = Shop();
        var off = Group(await Read(plain), "background");
        Assert.Equal(("Off (AddVetoableBackground is not registered): effects are not sent and nothing expires on its own", "default", false), Said(off, "background.on"));
        Assert.Equal(("5", "default", false), Said(off, "background.applyAttempts"));
        Assert.Equal(("2 minutes", "default", false), Said(off, "background.applyLease")); // requests claim the apply with or without background work

        // A lease set in code is said as set; more than 30 minutes is said as the 30 it is read as.
        await using var set = Shop(vetoable: v => v.Options = v.Options with { ApplyLease = TimeSpan.FromSeconds(45) });
        Assert.Equal(("45 seconds", "code", false), Said(Group(await Read(set), "background"), "background.applyLease"));
        await using var long_ = Shop(vetoable: v => v.Options = v.Options with { ApplyLease = TimeSpan.FromHours(3) });
        Assert.Equal(("30 minutes", "code", false), Said(Group(await Read(long_), "background"), "background.applyLease"));
        Assert.DoesNotContain(Items(off), i => i.GetProperty("id").GetString() == "background.lease");
    }

    [Fact]
    public async Task Console_and_api_reflects_the_console_what_is_mapped_and_the_streams_limits()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "console");
        Assert.Equal(("Northwind approvals", "code", false), Said(g, "console:/back-office.title"));
        Assert.Equal(("Decided by the app's own rule (set in code)", "code", true), Said(g, "console:/back-office.access"));
        Assert.Equal(("No", "default", true), Said(g, "console:/back-office.anonymous"));
        Assert.StartsWith("Yes.", Said(g, "console:/back-office.readOnly").Value);
        Assert.Equal(("Follows the visitor's system", "code", false), Said(g, "console:/back-office.colorScheme"));
        Assert.Equal(("/", "code", false), Said(g, "console:/back-office.appPath"));
        Assert.Contains("Settings", Values(g, "console.mapped"));
        Assert.Contains("Live updates", Values(g, "console.mapped"));
        Assert.Equal(("50 (at most 100)", "fixed", false), Said(g, "console.page.suggestions"));
        Assert.Equal(("0.05 seconds", "code", false), Said(g, "stream:/vetoable/events.poll"));
        Assert.Equal(("8; one more closes the oldest", "default", false), Said(g, "stream:/vetoable/events.perPerson")); // cost and availability, not approvals
        Assert.Equal(("Set in code", "code", false), Said(g, "stream:/tenant/events.partition"));

        // Each way of opening the page, in the order the console itself decides it.
        async Task<(string, string, bool)> Access(Action<VetoableConsoleOptions>? configure, Action<WebApplicationBuilder>? more = null)
        {
            await using var one = Shop(more: more, map: app => app.MapVetoableConsole(configure: configure));
            return Said(Group(await Read(one), "console"), "console:/vetoable.access");
        }
        Assert.Equal(("Only a developer on this machine (Development, localhost, no proxy), until the app says who", "default", true), await Access(null));
        Assert.Equal(("Decided by the app's policy vetoable:read", "policy", true), await Access(o => o.Authorization = VetoablePolicies.Read));
        Assert.Equal(("Anyone, signed in or not. It opens the page, not the data: every window reads with the person's own rights", "code", true), await Access(o => o.AllowAnonymous = true));
        Assert.Equal(("Decided by the app's policy vetoable:staff", "policy", true),
            await Access(null, b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireAssertion(_ => true)))));

        await using var none = Shop();
        Assert.Equal(("Not mapped (MapVetoableConsole)", "default", false), Said(Group(await Read(none), "console"), "console.page"));
    }

    [Fact]
    public async Task Versions_reflects_the_library_the_schema_the_packages_and_what_it_was_started_with()
    {
        await using var shop = Full();
        var g = Group(await Read(shop), "versions");
        Assert.Equal((MetaEndpoints.ApiVersion, "fixed", false), Said(g, "versions.api"));
        Assert.Equal(($"Version {VetoableSchemaRow.Current}", "fixed", false), Said(g, "versions.schema"));
        Assert.Equal((VetoableSeam.Additive.ToString(), "fixed", false), Said(g, "versions.seamLevel"));
        Assert.Equal((VetoableSeam.Breaking.ToString(), "fixed", false), Said(g, "versions.seam"));
        Assert.Equal(("Yes", "default", false), Said(g, "versions.upgradeTables"));
        Assert.Equal(["Fake package (fake) 1.2.3"], Values(g, "versions.packages"));
        Assert.Equal(("Given in code", "code", false), Said(g, "versions.json"));
        Assert.Equal(("Development", "appsettings", false), Said(g, "versions.environment"));
        Assert.Contains(Values(g, "versions.assemblies"), v => v.StartsWith("Vetoable.Core ", StringComparison.Ordinal));
        Assert.Contains(Values(g, "versions.assemblies"), v => v.StartsWith("Vetoable.Evidence ", StringComparison.Ordinal)); // ADR 0034
        Assert.DoesNotContain("+", Said(g, "versions.library").Value); // no commit hash
        Assert.Matches(@"^\d+\.\d+", Said(g, "versions.library").Value);

        await using var off = Shop(vetoable: v => v.Options = new VetoableOptions { UpgradeTables = false });
        var plain = Group(await Read(off), "versions");
        Assert.Equal(("No: the app stops and names the script to run", "code", false), Said(plain, "versions.upgradeTables"));
        Assert.Equal(("Production", "default", false), Said(plain, "versions.environment"));
        Assert.Equal(("None", "default", false), Said(plain, "versions.packages"));
    }

    [Fact]
    public async Task Needs_attention_holds_the_warnings_the_advice_and_the_notes_of_the_startup_checks_warnings_first()
    {
        await using var shop = Full();
        var health = shop.Services.GetRequiredService<VetoableHealth>();
        health.Advise("A test's advice.");
        var view = await Read(shop);
        var attention = view.GetProperty("attention").EnumerateArray().Select(a => (Kind: a.GetProperty("kind").GetString()!, Text: a.GetProperty("text").GetString()!)).ToList();
        Assert.Contains(("warning", VetoableStaff.Warning), attention); // no vetoable:staff policy
        Assert.Contains(("advice", "A test's advice."), attention);
        Assert.Contains(("note", "vetoable.json given in code."), attention);
        Assert.Equal(attention.OrderBy(a => a.Kind switch { "warning" => 0, "advice" => 1, _ => 2 }).Select(a => a.Kind), attention.Select(a => a.Kind));
        Assert.Equal(health.Warnings.Count + health.Advice.Count + health.Notes.Count, attention.Count);
        Assert.Equal(health.Degraded, view.GetProperty("degraded").GetBoolean());
        Assert.True(view.GetProperty("degraded").GetBoolean());
    }

    /// <summary>The host's names for people, and how often it was asked.</summary>
    private sealed class Names : IVetoablePeople
    {
        public List<string> Asked { get; } = [];
        public Task<string?> NameAsync(Principal person, CancellationToken ct)
        {
            lock (Asked) Asked.Add(person.Id);
            return Task.FromResult(person.Id switch { "nora" => "Nora Lind", "marcus" => "Marcus Reed", "jordan" => "jordan", _ => person.Id.StartsWith("reader", StringComparison.Ordinal) ? $"Reader {person.Id[6..]}" : null });
        }
    }

    [Fact]
    public async Task People_on_a_list_are_shown_by_the_hosts_name_with_the_id_beside_it_and_only_the_shown_ones_are_looked_up()
    {
        var names = new Names();
        await using var shop = Shop(viewers: "nora,priya", more: b =>
        {
            b.Services.AddSingleton<IVetoablePeople>(names);
            b.Configuration["Vetoable:Admins"] = "marcus";
            b.Configuration["Vetoable:Auditors"] = "jordan";
            b.Configuration["Vetoable:SensitiveReaders"] = string.Join(",", Enumerable.Range(1, 25).Select(i => $"reader{i:00}"));
        });
        lock (names.Asked) names.Asked.Clear();
        var g = Group(await Read(shop), "visibility");
        Assert.Equal(["Nora Lind (nora)", "priya"], Values(g, "visibility.settingsViewers")); // no name for priya: her id alone
        Assert.Equal(["Marcus Reed (marcus)"], Values(g, "visibility.admins"));
        Assert.Equal(["jordan"], Values(g, "visibility.auditors")); // a name that is the id is not said twice
        var readers = Item(g, "visibility.sensitiveReaders");
        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"Reader {i:00} (reader{i:00})"), readers.GetProperty("values").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(5, readers.GetProperty("more").GetInt32());
        lock (names.Asked)
        {
            Assert.Equal(20, names.Asked.Count(id => id.StartsWith("reader", StringComparison.Ordinal))); // the five left out were never looked up
            Assert.DoesNotContain("reader21", names.Asked);
        }

        // Without the host's names: ids alone (the page does not go to the user directory for them).
        await using var plain = Shop(viewers: "nora");
        Assert.Equal(["nora"], Values(Group(await Read(plain), "visibility"), "visibility.settingsViewers"));
    }

    [Fact]
    public async Task A_list_that_is_set_beside_the_policy_that_decides_is_said_to_be_ignored_in_one_line()
    {
        await using var shop = Shop(viewers: "nora", more: b =>
        {
            b.Configuration["Vetoable:Auditors"] = "jordan,bob";
            b.Configuration["Vetoable:Admins"] = "marcus";
            b.Configuration["Vetoable:Rights:trial.create"] = "bob";
            b.Services.AddAuthorization(o =>
            {
                o.AddPolicy(VetoablePolicies.Audit, p => p.RequireRole("manager"));
                o.AddPolicy(VetoablePolicies.Right("trial.create"), p => p.RequireRole("manager"));
            });
        });
        var view = await Read(shop);
        var g = Group(view, "visibility");
        Assert.Equal(("Decided by the app's policy vetoable:audit", "policy", true), Said(g, "visibility.auditors"));
        Assert.Equal(("The list Vetoable:Auditors is also set, but it is ignored while the policy vetoable:audit exists", "appsettings", true), Said(g, "visibility.auditors.listIgnored"));
        Assert.Equal(JsonValueKind.Null, Item(g, "visibility.auditors.listIgnored").GetProperty("values").ValueKind); // the ids hold no right: not listed
        Assert.DoesNotContain("bob", view.GetRawText());
        Assert.Equal("Who may read the whole log", Item(g, "visibility.auditors.listIgnored").GetProperty("label").GetString());
        var ids = Items(g).Select(i => i.GetProperty("id").GetString()).ToList();
        Assert.Equal(ids.IndexOf("visibility.auditors") + 1, ids.IndexOf("visibility.auditors.listIgnored")); // right after the right it is about
        Assert.Equal("appsettings", Said(g, "visibility.right:trial.create.listIgnored").Source);
        // A list with no policy over it is read, and a policy with no list beside it needs no such line.
        Assert.DoesNotContain("visibility.admins.listIgnored", ids);
        Assert.DoesNotContain("visibility.settingsViewers.listIgnored", ids);
        Assert.Equal(["marcus"], Values(g, "visibility.admins"));
    }

    [Fact]
    public async Task What_the_endpoints_carry_for_the_page_is_a_copy_nobody_can_change_the_console_or_the_stream_through()
    {
        await using var shop = Shop(map: app => app.MapVetoableConsole("/back-office", o => o.AuthorizeWith = http => http.Request.Headers.ContainsKey("X-Let-Me-In")));
        var metadata = shop.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(d => d.Endpoints).SelectMany(e => e.Metadata).ToList();
        // Neither options object is reachable from any endpoint's metadata, nor is the host's rule.
        Assert.DoesNotContain(metadata, m => m is VetoableConsoleOptions or VetoableEventStreamOptions);
        Assert.DoesNotContain(metadata, m => m is Func<Microsoft.AspNetCore.Http.HttpContext, bool> or Func<Microsoft.AspNetCore.Http.HttpContext, object?>);
        var console = Assert.Single(metadata.OfType<VetoableConsoleMapping>());
        Assert.True(console.HasOwnRule);
        Assert.NotEmpty(metadata.OfType<VetoableEventStreamMapping>());
        foreach (var type in new[] { typeof(VetoableConsoleMapping), typeof(VetoableEventStreamMapping) })
        {
            Assert.Empty(type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
            foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                // Values only: text, yes/no, numbers, times. Nothing that holds a reference to live state.
                Assert.Contains(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, new[] { typeof(string), typeof(bool), typeof(int), typeof(long), typeof(TimeSpan) });
                // Set once, when it is made: no setter a caller can use afterwards.
                Assert.True(property.SetMethod is null || property.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)), property.Name);
            }
        }

        async Task<int> Open(bool header)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/back-office");
            if (header) req.Headers.Add("X-Let-Me-In", "1");
            using var res = await shop.Http(null).SendAsync(req);
            return (int)res.StatusCode;
        }
        Assert.Equal((403, 200), (await Open(false), await Open(true)));
        // Someone in the process who writes over what the metadata holds (with reflection: the language gives no other way) changes
        // what the settings page would say, and nothing about who may open the console.
        foreach (var (name, value) in new (string, object)[] { (nameof(VetoableConsoleMapping.AllowAnonymous), true), (nameof(VetoableConsoleMapping.HasOwnRule), false) })
            typeof(VetoableConsoleMapping).GetField($"<{name}>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(console, value);
        Assert.True(console.AllowAnonymous);
        Assert.Equal((403, 200), (await Open(false), await Open(true)));
        // And reading the page changes nothing either.
        await Read(shop);
        Assert.Equal((403, 200), (await Open(false), await Open(true)));
    }

    /// <summary>What a finding must not hold when a person reads it: the type name of an exception, or the place of a file on a machine.</summary>
    private static readonly System.Text.RegularExpressions.Regex NotForThePage = new(
        @"\b\w+Exception\b|(?<![\w.:/])/[\w.-]+/[\w.-]+|\b[A-Za-z]:\\|\\\\[\w.-]+\\|\bat [\w.]+\(", System.Text.RegularExpressions.RegexOptions.Compiled);

    [Fact]
    public async Task No_finding_on_the_page_holds_an_exceptions_name_or_a_files_place()
    {
        // The check itself: it catches what it is for, and lets the findings' ordinary words through.
        foreach (var bad in new[] { "Could not start: System.InvalidOperationException was thrown.", "vetoable.json loaded from /Users/sam/shop/vetoable.json.", @"loaded from C:\apps\shop\vetoable.json",
                     @"read \\fileserver\share\vetoable.json", "SqlException: Login failed", "   at Vetoable.Core.ChangeSetService.ApplyAsync(Guid id)" })
            Assert.Matches(NotForThePage, bad);
        foreach (var fine in new[] { VetoableStaff.Warning, VetoableConsole.AnonymousWarning("/vetoable"), ChangeSetList.NoDataProtectionWarning, Delivery.OffText,
                     "ShopDb has SaveChanges interceptors: StampInterceptor. Declare those fields stamped (ADR 0028, docs/limits.md).", "vetoable.json loaded.", "See https://example.com/docs/guards for more." })
            Assert.DoesNotMatch(NotForThePage, fine);

        // A host that trips the findings a host can: no staff policy, a console open to anyone, the one line's lists without approvers.
        await using var shop = Shop(more: b =>
        {
            b.Services.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(sp => new DefaultVetoableAuthorizer(sp.GetService<IConfiguration>(), sp.GetService<VetoableHealth>())));
            b.Configuration["Vetoable:Admins"] = "nora";
        }, map: app => app.MapVetoableConsole(configure: o => o.AllowAnonymous = true));
        var health = shop.Services.GetRequiredService<VetoableHealth>();
        // The findings whose log text holds a detail: the file's place, the address an action tried to reach.
        health.Note("vetoable.json loaded from /srv/apps/shop/vetoable.json.", "vetoable.json loaded.");
        health.Warn("orders.sync tried to reach 10.0.0.5:5432 during a change. Its thread is stopped until the application restarts (1 of 4).",
            "orders.sync tried to reach another system while it ran. Its thread is stopped until the application restarts (1 of 4).");
        health.Advise("ShopDb has SaveChanges interceptors: StampInterceptor.");
        await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/changesets", new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } }); // the startup check runs
        var view = await Read(shop);
        var texts = view.GetProperty("attention").EnumerateArray().Select(a => a.GetProperty("text").GetString()!).ToList();
        Assert.True(texts.Count >= 6, string.Join(" | ", texts));
        Assert.All(texts, t => Assert.DoesNotMatch(NotForThePage, t));
        Assert.Contains("vetoable.json loaded.", texts);
        Assert.DoesNotContain(texts, t => t.Contains("10.0.0.5") || t.Contains("/srv/"));
        // The log keeps the detail.
        Assert.Contains(health.Notes, n => n.Contains("/srv/apps/shop/vetoable.json"));
        Assert.Contains(health.Warnings, w => w.Contains("10.0.0.5:5432"));
        // Every finding is on the page, each once, warnings first.
        Assert.Equal(health.Warnings.Count + health.Advice.Count + health.Notes.Count, texts.Count);
    }

    [Fact]
    public void Of_a_loaded_vetoable_json_only_the_files_name_is_kept_for_the_page()
    {
        var setup = new VetoableSetup(new VetoableBuilder { Json = VetoableJson.Parse("{}") }, Path.Combine(Path.GetTempPath(), "shop", "vetoable.json"), () => []);
        Assert.Equal(("file", "vetoable.json"), (setup.JsonSource, setup.JsonFileName));
        Assert.DoesNotContain(typeof(VetoableSetup).GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic), p => p.Name.Contains("Path"));
        Assert.Equal(("code", null), (new VetoableSetup(new VetoableBuilder { Json = VetoableJson.Parse("{}") }, null, () => []).JsonSource, (string?)null));
        Assert.Equal("none", new VetoableSetup(new VetoableBuilder(), null, () => []).JsonSource);
    }

    // ---- what is never returned --------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_secret_of_a_fully_configured_host_is_in_the_answer()
    {
        await using var shop = Full();
        // The secrets are really there for the host to read.
        var configuration = shop.Services.GetRequiredService<IConfiguration>();
        Assert.Equal(PlantedConnection, configuration.GetConnectionString("Default"));
        Assert.Equal(PlantedKey, configuration["Anthropic:ApiKey"]);
        var raw = (await Read(shop)).GetRawText();
        var unescaped = System.Text.RegularExpressions.Regex.Unescape(raw);
        foreach (var text in new[] { raw, unescaped })
        {
            Assert.DoesNotContain(PlantedConnection, text);
            Assert.DoesNotContain("Sup3rS3cret", text);
            Assert.DoesNotContain("db.internal", text);
            Assert.DoesNotContain(PlantedKey, text);
            Assert.DoesNotContain("sk-ant-", text);
            Assert.DoesNotContain("PLANTED", text);
            Assert.DoesNotContain("tok_live", text); // the app's instructions to the assistant are "set in code", not text
            Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Data Source", text, StringComparison.OrdinalIgnoreCase); // the shop's own SQLite connection string
            Assert.DoesNotContain("mode=memory", text);
            Assert.DoesNotContain("RequireRole", text); // a policy is named, never described
        }
        // Nobody's claims or roles: the ids on the lists are all there is about people.
        Assert.DoesNotContain("\"manager\"", raw);
        Assert.DoesNotContain("support", raw);
    }

    [Fact]
    public async Task The_real_answers_match_the_contract()
    {
        await using var shop = Full();
        var calls = new ContractCalls(shop);
        await calls.Send("nora", "GET", S, S);
        await calls.Send("priya", "GET", S, S);
        await calls.Send(null, "GET", S, S);
        Assert.Empty(calls.Errors);
        Assert.Equal(["200", "401", "403"], calls.Statuses.Order());
    }

    [Fact]
    public async Task A_row_rule_declared_by_name_for_a_table_without_a_class_is_listed()
    {
        await using var shop = Shop(vetoable: v => v.AddRowScope<Vetoable.EntityFrameworkCore.Tests.Order>(p => o => true)
            .AllRows("LabelOrder").AddRowScope("OrderPin", p => pin => true).AddRowScope("Memo", p => memo => true));
        var g = Group(await Read(shop), "visibility");
        Assert.Equal(("The rows that link two records the person may see (said in code)", "code", true), Said(g, "rows:LabelOrder")); // before: not listed at all
        Assert.Equal(("The rows that link two records the person may see, and that the app's rule allows (set in code)", "code", true), Said(g, "rows:OrderPin"));
        Assert.Equal(("Only the rows the app's rule allows (set in code)", "code", true), Said(g, "rows:Memo")); // no ends: the declared rule alone
    }
}
