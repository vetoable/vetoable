using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.AspNetCore;

/// <summary>
/// Reads every setting in force for the settings page (ADR 0030): from the singletons <c>AddVetoable</c> registered, the endpoints'
/// metadata and the configuration's <c>Vetoable:</c> lists. It runs no rule the app wrote (a row scope, <c>AuthorizeWith</c>, a custom
/// approval policy or authorizer are "set in code"), reads no other configuration value and never a policy's requirements.
/// </summary>
internal sealed class SettingsReport
{
    private const string InCode = "Set in code";
    private readonly IServiceProvider _sp;
    private readonly IServiceProviderIsService? _registered;
    private readonly IVetoableAuthorizer _authorizer;
    private readonly IConfiguration? _configuration;
    private readonly IAuthorizationPolicyProvider? _policies;
    private readonly VetoableOptions _options;
    private readonly VetoableSetup _setup;
    private readonly ActionRegistry _registry;
    private readonly SemanticModel _model;
    private readonly PersonCard.Sources _words;
    private readonly List<Endpoint> _endpoints;
    private readonly CancellationToken _ct;

    private SettingsReport(IServiceProvider sp, CancellationToken ct)
    {
        _sp = sp;
        _ct = ct;
        _registered = sp.GetService<IServiceProviderIsService>();
        _authorizer = sp.GetRequiredService<IVetoableAuthorizer>(); // first: the default authorizer switches the default profile on and says if approvers are missing
        _configuration = sp.GetService<IConfiguration>();
        _policies = sp.GetService<IAuthorizationPolicyProvider>();
        _options = sp.GetRequiredService<VetoableOptions>();
        _setup = sp.GetRequiredService<VetoableSetup>();
        _registry = sp.GetRequiredService<ActionRegistry>();
        _model = sp.GetRequiredService<SemanticModel>();
        _words = new PersonCard.Sources(_registry, _model, _options.Currency, Packages: sp.GetService<IPackageEntityMap>());
        _endpoints = sp.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).ToList();
    }

    public static async Task<SettingsView> ReadAsync(IServiceProvider sp, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var r = new SettingsReport(sp, ct);
        var groups = new List<SettingsGroup>
        {
            await r.ApprovalsAsync(), await r.VisibilityAsync(), r.Agents(), r.Cards(), r.Guards(), r.Background(), await r.ConsoleAsync(), r.Versions(),
        };
        var health = sp.GetRequiredService<VetoableHealth>(); // last: reading the settings may be what first makes the authorizer or the model
        // As people may read them: where the log's text holds an address or a path, the page's own sentence (ADR 0030 §4).
        var attention = health.ForPeople.Select(e => new SettingsAttention(e.Kind, e.Text)).ToList();
        return new SettingsView(health.Degraded, attention, groups);
    }

    // ---- small words -------------------------------------------------------------------------------------------------

    private static SettingsItem Item(string id, string label, string value, string source, bool protects = false) => new(id, label, value, source, protects);

    /// <summary>A list: at most <see cref="SettingsEndpoints.MaxListed"/> entries, the rest as a count.</summary>
    private static SettingsItem List(string id, string label, string value, IEnumerable<string> entries, string source, bool protects = false)
    {
        var all = entries.ToList();
        return new SettingsItem(id, label, value, source, protects) { Values = all.Take(SettingsEndpoints.MaxListed).ToList(), More = Math.Max(0, all.Count - SettingsEndpoints.MaxListed) };
    }

    private static string YesNo(bool value) => value ? "Yes" : "No";
    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    private static string Number(decimal n) => n.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>"7 days", "1 minute", "2 seconds", "1 hour 30 minutes".</summary>
    internal static string Words(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "0 seconds";
        var parts = new List<string>();
        void Add(long n, string unit) { if (n > 0) parts.Add($"{n.ToString(CultureInfo.InvariantCulture)} {unit}{(n == 1 ? "" : "s")}"); }
        Add(t.Days, "day"); Add(t.Hours, "hour"); Add(t.Minutes, "minute");
        if (t.Milliseconds > 0 && t.TotalSeconds < 60) parts.Add($"{(t.Seconds + t.Milliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture)} seconds");
        else Add(t.Seconds, "second");
        return string.Join(' ', parts);
    }

    /// <summary>A value of an options class: "default" when it is what Vetoable ships, else the app's code set it.</summary>
    private static string From<T>(T value, T shipped) => EqualityComparer<T>.Default.Equals(value, shipped) ? SettingsSource.Default : SettingsSource.Code;

    private static SettingsItem Option<T>(string id, string label, T value, T shipped, Func<T, string> say, bool protects = false) =>
        Item(id, label, say(value), From(value, shipped), protects);

    private bool IsRegistered(Type service) => _registered?.IsService(service) == true;

    private async Task<bool> HasPolicyAsync(string name) => _policies is not null && await _policies.GetPolicyAsync(name) is not null;

    private static string ByPolicy(string name) => $"Decided by the app's policy {name}";

    /// <summary>An action in people's words; Vetoable's own two by their short names (their descriptions are sentences for a model).</summary>
    private string ActionTitle(string action) => action switch
    {
        RevertAction.Name => "Take back",
        UpdateFieldsAction.Name => "Edit fields directly",
        _ => PersonCard.ActionLabel(action, _words),
    };

    private string ActionWords(string action) => $"{ActionTitle(action)} ({action})";

    // ---- rights --------------------------------------------------------------------------------------------------------

    /// <summary>The ids a list holds: the default authorizer's as it read them when it was made, else the configuration's.</summary>
    private IReadOnlyList<string> Ids(string key) =>
        (_authorizer is DefaultVetoableAuthorizer d ? key == VetoableAccessLists.ApproversKey ? d.Approvers : d.Lists.Of(key) : VetoableAccessLists.Read(_configuration, key))
        .Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A list's people: the name the host gives (its <see cref="IVetoablePeople"/>) with the id beside it, else the id alone. Only the
    /// entries that are shown are looked up, never more than <see cref="SettingsEndpoints.MaxListed"/>.
    /// </summary>
    private async Task<SettingsItem> FromListAsync(string id, string label, string key, string? also = null)
    {
        var ids = Ids(key);
        if (ids.Count == 0)
            return Item(id, label, also is null ? $"Nobody: the list {key} is empty" : $"Only {also}: the list {key} is empty", SettingsSource.Default, protects: true);
        var shown = new List<string>();
        var asks = true; // a host's source that throws is not asked again for this list: the ids stand (HostPeople)
        foreach (var person in ids.Take(SettingsEndpoints.MaxListed))
        {
            var (name, failed) = asks ? await HostPeople.NameAsync(_sp, Principal.Human(person), _ct) : (null, false);
            asks &= !failed;
            shown.Add(name is { Length: > 0 } && name != person ? $"{name} ({person})" : person);
        }
        return new SettingsItem(id, label, $"The people on the list {key}{(also is null ? "" : $", and {also}")}", SettingsSource.AppSettings, true)
        {
            Values = shown, More = Math.Max(0, ids.Count - SettingsEndpoints.MaxListed),
        };
    }

    private static SettingsItem OwnAuthorizer(string id, string label) =>
        Item(id, label, "Decided by the app's own code (its IVetoableAuthorizer)", SettingsSource.Code, protects: true);

    /// <summary>
    /// A right that is closed by default (ADR 0016 §3), as the authorizer in use decides it: the default one by its list, the ASP.NET
    /// Core one by the app's policy when there is one, else the list; a host's own authorizer in its code.
    /// </summary>
    private async Task<SettingsItem> ClosedAsync(string id, string label, string key, string policy, string? also = null) => _authorizer switch
    {
        DefaultVetoableAuthorizer => await FromListAsync(id, label, key, also),
        AspNetCoreAuthorizer => await HasPolicyAsync(policy)
            ? Item(id, label, ByPolicy(policy) + (also is null ? "" : $", and {also}"), SettingsSource.Policy, protects: true)
            : await FromListAsync(id, label, key, also),
        _ => OwnAuthorizer(id, label),
    };

    /// <summary>
    /// Where the app's policy decides a closed right and its list is set too, one line after the right says the list is not read
    /// (its ids are not shown: they hold no right).
    /// </summary>
    private async Task SayIgnoredListsAsync(List<SettingsItem> items, params (string Id, string Key, string Policy)[] rights)
    {
        if (_authorizer is not AspNetCoreAuthorizer) return;
        foreach (var (id, key, policy) in rights)
        {
            var at = items.FindIndex(i => i.Id == id);
            if (at < 0 || !await HasPolicyAsync(policy) || VetoableAccessLists.Read(_configuration, key).Count == 0) continue;
            items.Insert(at + 1, Item($"{id}.listIgnored", items[at].Label, $"The list {key} is also set, but it is ignored while the policy {policy} exists", SettingsSource.AppSettings, protects: true));
        }
    }

    /// <summary>A right the ASP.NET Core authorizer gives by a policy and nothing else (propose, read, approve): no policy, nobody.</summary>
    private async Task<SettingsItem> OpenAsync(string id, string label, string policy, string byDefault, string specific = "an action") => _authorizer switch
    {
        DefaultVetoableAuthorizer => Item(id, label, byDefault, SettingsSource.Default, protects: true),
        AspNetCoreAuthorizer => await HasPolicyAsync(policy)
            ? Item(id, label, ByPolicy(policy), SettingsSource.Policy, protects: true)
            : Item(id, label, $"Nobody, unless {specific} has a policy of its own: the app defines no policy {policy}", SettingsSource.Default, protects: true),
        _ => OwnAuthorizer(id, label),
    };

    // ---- who approves --------------------------------------------------------------------------------------------------

    private async Task<SettingsGroup> ApprovalsAsync()
    {
        var policy = _sp.GetRequiredService<IApprovalPolicy>();
        var builtIn = policy as DefaultApprovalPolicy;
        var shipped = new VetoableOptions();
        var items = new List<SettingsItem>
        {
            _authorizer is DefaultVetoableAuthorizer
                ? await FromListAsync("approvals.approvers", "Who may approve", VetoableAccessLists.ApproversKey)
                : await OpenAsync("approvals.approvers", "Who may approve", VetoablePolicies.Approve, ""),
            await OpenAsync("approvals.askers", "Who may make a suggestion", VetoablePolicies.Propose, "Any signed-in person on the staff"),
            builtIn is not null
                ? Item("approvals.policy", "How many approvals, and how long a suggestion waits",
                    "Vetoable's own rule: money and decisions about a person need 2 approvals, everything else 1; a suggestion nobody decides expires after 7 days", SettingsSource.Default, protects: true)
                : Item("approvals.policy", "How many approvals, and how long a suggestion waits", "Decided by the app's own approval policy (set in code)", SettingsSource.Code, protects: true),
            Option("approvals.selfApproval", "The author may decide on their own suggestion", _options.AllowSelfApprovalInDevelopment, shipped.AllowSelfApprovalInDevelopment,
                v => v ? "Yes, in the Development environment only; every such decision is marked" : "No", protects: true),
            Option("approvals.autoApply", "A suggestion is applied as soon as the last approval arrives", _options.AutoApplyOnFinalApproval, shipped.AutoApplyOnFinalApproval,
                v => v ? "Yes" : "No: a person applies it after the approvals"),
        };

        var sections = new List<SettingsSection>();
        foreach (var a in _registry.Actions.OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            var id = $"action:{a.Name}";
            var own = new List<SettingsItem>
            {
                Item($"{id}.name", "Its name in code", a.Name,
                    _setup.Json?.Actions.GetValueOrDefault(a.Name)?.Method is not null ? SettingsSource.Json
                    : BuiltInActionNames.Contains(a.Name) ? SettingsSource.Fixed : SettingsSource.Attribute),
            };
            var category = a.Attribute.Category;
            var categorySource = category == ActionCategory.Ordinary ? SettingsSource.Default
                : a.Method.GetCustomAttribute<AgentActionAttribute>() is { } said && said.Category == category ? SettingsSource.Attribute : SettingsSource.Json;
            own.Add(Item($"{id}.kind", "Kind of action", category switch
            {
                ActionCategory.Money => "Money",
                ActionCategory.DecisionAboutPerson => "A decision about a person",
                _ => "Ordinary",
            }, categorySource, protects: true));

            var declared = _registry.ApprovalsOf(a.Name);
            var declaredSource = a.Method.GetCustomAttribute<RequiresApprovalAttribute>() is not null ? SettingsSource.Attribute : SettingsSource.Json;
            if (builtIn is not null)
            {
                // Vetoable's own rule, asked as the service asks it (the strictest of the rule, the declaration and 1 wins).
                var rule = builtIn.For(new ActionCall(a.Name, a.SignatureHash, "{}", category), new Diff([], []));
                var needed = Math.Max(Math.Max(rule.RequiredApprovals, declared ?? 0), 1);
                own.Add(Item($"{id}.approvals", "Approvals needed", Number(needed), declared is { } d && d >= rule.RequiredApprovals ? declaredSource : SettingsSource.Default, protects: true));
                own.Add(Item($"{id}.expiry", "Expires when nobody decides within", Words(rule.TimeToLive), SettingsSource.Default, protects: true));
            }
            else
            {
                own.Add(declared is { } d
                    ? Item($"{id}.approvals", "Approvals needed", $"At least {Number(d)}; the app's own approval policy may ask for more (set in code)", declaredSource, protects: true)
                    : Item($"{id}.approvals", "Approvals needed", "Decided by the app's own approval policy (set in code)", SettingsSource.Code, protects: true));
                own.Add(Item($"{id}.expiry", "Expires when nobody decides within", "Decided by the app's own approval policy (set in code)", SettingsSource.Code, protects: true));
            }

            if (a is { PackageId: { } package, Right: { } right })
            {
                own.Add(await ClosedAsync($"{id}.right", "Who may suggest and approve it", VetoableAccessLists.RightsPrefix + right, VetoablePolicies.Right(right)));
                await SayIgnoredListsAsync(own, ($"{id}.right", VetoableAccessLists.RightsPrefix + right, VetoablePolicies.Right(right)));
                own.Add(Item($"{id}.people", "An assistant can suggest it", $"No: it belongs to the package {package} and is for people only", SettingsSource.Fixed, protects: true));
            }
            else if (_authorizer is AspNetCoreAuthorizer)
            {
                if (await HasPolicyAsync(VetoablePolicies.ApproveAction(a.Name)))
                    own.Add(Item($"{id}.approvers", "Who may approve it", ByPolicy(VetoablePolicies.ApproveAction(a.Name)), SettingsSource.Policy, protects: true));
                if (await HasPolicyAsync(VetoablePolicies.ProposeAction(a.Name)))
                    own.Add(Item($"{id}.askers", "Who may suggest it", ByPolicy(VetoablePolicies.ProposeAction(a.Name)), SettingsSource.Policy, protects: true));
            }
            sections.Add(new SettingsSection(id, ActionTitle(a.Name), own));
        }
        return new SettingsGroup(SettingsGroup.Approvals, "Who approves", "Who may approve a suggestion, how many approvals each action needs and how long it waits.", items, sections);
    }

    // ---- who can see what --------------------------------------------------------------------------------------------------

    private async Task<SettingsGroup> VisibilityAsync()
    {
        var scopes = _sp.GetRequiredService<RowScopes>();
        var shipped = new VetoableOptions();
        var staff = await HasPolicyAsync(VetoablePolicies.Staff);
        var items = new List<SettingsItem>
        {
            staff
                ? Item("visibility.staff", "Who counts as staff", ByPolicy(VetoablePolicies.Staff), SettingsSource.Policy, protects: true)
                : Item("visibility.staff", "Who counts as staff", "Any signed-in person who is not marked as a customer", SettingsSource.Default, protects: true),
            await OpenAsync("visibility.readers", "Who may read the app's data through Vetoable", VetoablePolicies.Read, "Any signed-in person on the staff", "an entity"),
            Item("visibility.requireRowScope", "Every entity must say which rows people may see", YesNo(scopes.Required), scopes.Required ? SettingsSource.Code : SettingsSource.Default, protects: true),
            await ClosedAsync("visibility.sensitiveReaders", "Who may read sensitive values (everyone else sees ***)", VetoableAccessLists.SensitiveReadersKey, VetoablePolicies.Sensitive),
            Option("visibility.rejectReasonsToAgents", "An assistant is told why a suggestion was rejected", _options.ShowRejectReasonsToAgents, shipped.ShowRejectReasonsToAgents,
                v => v ? "Yes: it reads the reason the person typed" : "No: it learns only that it was rejected", protects: true),
            await ClosedAsync("visibility.auditors", "Who may read the whole log", VetoableAccessLists.AuditorsKey, VetoablePolicies.Audit),
            await ClosedAsync("visibility.agentOperators", "Who may see every run of the assistant", VetoableAccessLists.AgentOperatorsKey, VetoablePolicies.AgentRuns),
            await ClosedAsync("visibility.reviewRecordViewers", "Who may see how the assistant is doing", VetoableAccessLists.ReviewRecordViewersKey, VetoablePolicies.ReviewRecord),
            await ClosedAsync("visibility.admins", "Who administers Vetoable", VetoableAccessLists.AdminsKey, VetoablePolicies.Admin),
            await ClosedAsync("visibility.settingsViewers", "Who may see these settings", VetoableAccessLists.SettingsViewersKey, VetoablePolicies.Settings,
                also: _authorizer is DefaultVetoableAuthorizer or AspNetCoreAuthorizer ? "everyone who administers Vetoable" : null),
        };
        foreach (var right in _sp.GetServices<IVetoablePackage>().SelectMany(p => p.Rights).Append(ChangeSetEndpoints.TrialRight).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            items.Add(await ClosedAsync($"visibility.right:{right}", $"Who holds the right {right}", VetoableAccessLists.RightsPrefix + right, VetoablePolicies.Right(right)));
            await SayIgnoredListsAsync(items, ($"visibility.right:{right}", VetoableAccessLists.RightsPrefix + right, VetoablePolicies.Right(right)));
        }
        await SayIgnoredListsAsync(items,
            ("visibility.sensitiveReaders", VetoableAccessLists.SensitiveReadersKey, VetoablePolicies.Sensitive), ("visibility.auditors", VetoableAccessLists.AuditorsKey, VetoablePolicies.Audit),
            ("visibility.agentOperators", VetoableAccessLists.AgentOperatorsKey, VetoablePolicies.AgentRuns), ("visibility.reviewRecordViewers", VetoableAccessLists.ReviewRecordViewersKey, VetoablePolicies.ReviewRecord),
            ("visibility.admins", VetoableAccessLists.AdminsKey, VetoablePolicies.Admin), ("visibility.settingsViewers", VetoableAccessLists.SettingsViewersKey, VetoablePolicies.Settings));

        var rows = new List<SettingsItem>();
        foreach (var e in _setup.Entities.Where(e => !e.Package))
        {
            rows.Add(e.RowScope switch
            {
                // A table that links two records: both of them must be the person's, and what the app declared for the link is asked as well.
                RowScopeKind.Rule when e.JoinTable => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), "The rows that link two records the person may see, and that the app's rule allows (set in code)", SettingsSource.Code, protects: true),
                RowScopeKind.AllRows when e.JoinTable => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), "The rows that link two records the person may see (said in code)", SettingsSource.Code, protects: true),
                RowScopeKind.Rule => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), "Only the rows the app's rule allows (set in code)", SettingsSource.Code, protects: true),
                RowScopeKind.ViaParent => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), $"The rows whose {PersonCard.EntityLabel(e.RowScopeParent ?? "parent").ToLowerInvariant()} the person may see (set in code)", SettingsSource.Code, protects: true),
                RowScopeKind.AllRows => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), "Every row (said in code)", SettingsSource.Code, protects: true),
                _ => Item($"rows:{e.Name}", PersonCard.EntityLabel(e.Name), "Every row: no rule is declared", SettingsSource.Default, protects: true),
            });
            if (_authorizer is AspNetCoreAuthorizer && await HasPolicyAsync(VetoablePolicies.ReadEntity(e.Name)))
                rows.Add(Item($"rows:{e.Name}.readers", $"Who may read {PersonCard.EntityLabel(e.Name).ToLowerInvariant()}", ByPolicy(VetoablePolicies.ReadEntity(e.Name)), SettingsSource.Policy, protects: true));
        }
        var sections = rows.Count == 0 ? new List<SettingsSection>() : [new SettingsSection("rows", "Which rows people may see", rows)];
        return new SettingsGroup(SettingsGroup.Visibility, "Who can see what", "Which rows and values a person may read, and who holds the rights that read more.", items, sections);
    }

    // ---- agents --------------------------------------------------------------------------------------------------------

    private SettingsGroup Agents()
    {
        var profiles = _sp.GetRequiredService<AgentProfiles>();
        var items = new List<SettingsItem>();
        var sections = new List<SettingsSection>();

        SettingsSection Profile(AgentProfile p, string id, string title, string source)
        {
            var own = new List<SettingsItem>
            {
                Item($"agent:{id}.id", "Its id", id == "*" ? "Any assistant without a profile of its own" : id, source),
                List($"agent:{id}.actions", "It may suggest, at most", p.Actions.Count == 0 ? "Nothing" : "These actions", p.Actions.Order(StringComparer.Ordinal).Select(ActionWords), source, protects: true),
                p.Entities is null
                    ? Item($"agent:{id}.entities", "It may read, at most", "Everything the person it works for may read", source, protects: true)
                    : List($"agent:{id}.entities", "It may read, at most", p.Entities.Count == 0 ? "Nothing" : "These entities", p.Entities.Order(StringComparer.Ordinal), source, protects: true),
            };
            return new SettingsSection($"agent:{id}", title, own);
        }

        foreach (var p in profiles.Declared.OrderBy(p => p.AgentId, StringComparer.Ordinal))
            sections.Add(Profile(p, p.AgentId, profiles.NameOf(p.AgentId), _setup.Json?.Agents.ContainsKey(p.AgentId) == true ? SettingsSource.Json : SettingsSource.Code));
        if (profiles.Default is { } any) sections.Add(Profile(any, "*", "Any assistant without its own profile", SettingsSource.Default));
        if (sections.Count == 0)
            items.Add(Item("agents.profiles", "Profiles", "None: an assistant without a profile can do nothing", SettingsSource.Default, protects: true));
        else
            items.Add(Item("agents.rule", "What an assistant may do", "Never more than the person it works for, and never more than its profile", SettingsSource.Fixed, protects: true));

        if (IsRegistered(typeof(AgentChatOptions)) && _sp.GetService<AgentChatOptions>() is { } chat)
        {
            var d = new AgentChatOptions();
            var l = chat.Limits;
            var dl = d.Limits;
            items.Add(Option("agents.staffAgent", "The assistant of the staff chat", chat.StaffAgentId, d.StaffAgentId, v => v));
            items.Add(Option("agents.customerAgent", "The assistant of the customer chat", chat.CustomerAgentId, d.CustomerAgentId, v => v));
            items.Add(Item("agents.instructions", "The app's own instructions to the assistant", chat.Instructions is { Length: > 0 } ? InCode : "None", chat.Instructions is { Length: > 0 } ? SettingsSource.Code : SettingsSource.Default));
            items.Add(Option("agents.maxMessageLength", "Longest message a person may send", chat.MaxMessageLength, d.MaxMessageLength, v => $"{Number(v)} characters"));
            items.Add(List("agents.resumeOn", "The assistant continues a conversation when its suggestion is", "One of these", chat.ResumeOn.Order(StringComparer.Ordinal).Select(EventWord),
                chat.ResumeOn.SetEquals(d.ResumeOn) ? SettingsSource.Default : SettingsSource.Code));
            items.Add(Option("agents.run.modelCalls", "One run: calls to the model, at most", l.MaxModelCalls, dl.MaxModelCalls, v => Number(v)));
            items.Add(Option("agents.run.toolCalls", "One run: tool calls, at most", l.MaxToolCalls, dl.MaxToolCalls, v => Number(v)));
            items.Add(Option("agents.run.duration", "One run: time, at most", l.MaxDuration, dl.MaxDuration, Words));
            items.Add(Option("agents.run.tokens", "One run: tokens, at most", l.MaxTokens, dl.MaxTokens, v => Number(v)));
            items.Add(Option("agents.run.cost", "One run: cost, at most", l.MaxCost, dl.MaxCost,
                v => l.InputPricePerMillionTokens == 0 && l.OutputPricePerMillionTokens == 0 ? $"{Number(v)} (not counted: no token prices are set)" : Number(v)));
            items.Add(Option("agents.run.inputPrice", "Price of a million input tokens", l.InputPricePerMillionTokens, dl.InputPricePerMillionTokens, v => v == 0 ? "Not set" : Number(v)));
            items.Add(Option("agents.run.outputPrice", "Price of a million output tokens", l.OutputPricePerMillionTokens, dl.OutputPricePerMillionTokens, v => v == 0 ? "Not set" : Number(v)));
            items.Add(Option("agents.run.toolResult", "A tool's answer is cut after", l.MaxToolResultChars, dl.MaxToolResultChars, v => $"{Number(v)} characters"));
            items.Add(Option("agents.run.history", "The model sees the newest", l.MaxHistoryMessages, dl.MaxHistoryMessages, v => $"{Number(v)} messages"));
            items.Add(Option("agents.suggestions.perRun", "Suggestions one run may make", l.MaxProposalsPerRun, dl.MaxProposalsPerRun, v => Number(v)));
            items.Add(Option("agents.suggestions.perAgent", "Suggestions one assistant may make in the window below", l.MaxProposalsPerAgent, dl.MaxProposalsPerAgent, v => Number(v)));
            items.Add(Option("agents.suggestions.window", "The window for an assistant's suggestions", l.ProposalWindow, dl.ProposalWindow, Words));
            items.Add(Option("agents.suggestions.duplicateWindow", "The same suggestion again within this time counts as the first one", l.DuplicateWindow, dl.DuplicateWindow, Words));
            items.Add(Option("agents.instructions.max", "Added instructions, at most", l.MaxInstructionChars, dl.MaxInstructionChars, v => $"{Number(v)} characters"));
            items.Add(Option("agents.instructions.timeout", "A source of added instructions may take", l.ContributorTimeout, dl.ContributorTimeout, Words));
        }
        else items.Add(Item("agents.builtIn", "The built-in assistant", "Not registered (AddVetoableAgent)", SettingsSource.Default));

        if (IsRegistered(typeof(AgentChatOptions)) && _sp.GetService<AgentChatOptions>()?.Questions is { } q)
        {
            var d = new AgentQuestionLimits();
            items.Add(Option("agents.questions.perSuggestion", "Questions about one suggestion, at most", q.MaxPerSuggestion, d.MaxPerSuggestion, v => Number(v)));
            items.Add(Option("agents.questions.perPerson", "Questions one person may ask in an hour", q.MaxPerPersonPerHour, d.MaxPerPersonPerHour, v => Number(v)));
            items.Add(Option("agents.questions.toolCalls", "One answer: tool calls, at most", q.MaxToolCalls, d.MaxToolCalls, v => Number(v)));
            items.Add(Option("agents.questions.tokens", "One answer: output tokens, at most", q.MaxOutputTokens, d.MaxOutputTokens, v => Number(v)));
            items.Add(Option("agents.questions.duration", "One answer: time, at most", q.MaxDuration, d.MaxDuration, Words));
        }

        if (IsRegistered(typeof(IReadOnlyList<ModelContextProtocol.Server.McpServerTool>)) && _sp.GetService<VetoableToolOptions>() is { } mcp)
        {
            items.Add(Option("agents.mcp.agent", "The assistant that other tools connect as (MCP)", mcp.AgentId, new VetoableToolOptions().AgentId, v => v));
            items.Add(Item("agents.mcp.subject", "The person it works for over MCP", "Decided in code for every request", SettingsSource.Code, protects: true));
        }
        else items.Add(Item("agents.mcp", "A connection for other tools (MCP)", "Not registered (WithVetoableTools)", SettingsSource.Default));

        return new SettingsGroup(SettingsGroup.Agents, "Agents", "What each assistant may do at most, and the limits of its work.", items, sections);
    }

    /// <summary>"vetoable.changeset.applied" → "applied".</summary>
    private static string EventWord(string type) => type.StartsWith("vetoable.changeset.", StringComparison.Ordinal) ? type["vetoable.changeset.".Length..] : type;

    // ---- data shown on cards -------------------------------------------------------------------------------------------

    private SettingsGroup Cards()
    {
        var items = new List<SettingsItem>
        {
            Option("cards.currency", "Money is shown in", _options.Currency, new VetoableOptions().Currency, v => v ?? "Plain amounts, no currency"),
        };
        var sections = new List<SettingsSection>();
        foreach (var e in _setup.Entities.Where(e => e.Marks.Count > 0 || e.Fields.Count > 0))
        {
            var own = new List<SettingsItem>();
            foreach (var bySource in e.Marks.GroupBy(m => m.Source))
                own.Add(Item($"entity:{e.Name}.{bySource.Key}", "The whole entity", string.Join("; ", bySource.Select(m => MarkWords(m, entity: true))), bySource.Key, bySource.Any(Protective)));
            foreach (var f in e.Fields)
                foreach (var bySource in f.Marks.GroupBy(m => m.Source))
                    own.Add(Item($"field:{e.Name}.{f.Name}.{bySource.Key}", f.Name, string.Join("; ", bySource.Select(m => MarkWords(m, entity: false))), bySource.Key, bySource.Any(Protective)));
            sections.Add(new SettingsSection($"entity:{e.Name}", PersonCard.EntityLabel(e.Name, _words), own));
        }
        if (sections.Count == 0)
            items.Add(Item("cards.declarations", "Fields with a rule of their own", "None: nothing is hidden, sensitive, read-only or stamped", SettingsSource.Default));
        return new SettingsGroup(SettingsGroup.Cards, "Data shown on cards", "What is declared about the app's entities and fields: what an assistant sees, and what people see on a card.", items, sections);
    }

    private static bool Protective(SetupMark m) => m.What is SetupMark.Hidden or SetupMark.ReadOnly or SetupMark.Sensitive or SetupMark.DirectEdit;

    private static string MarkWords(SetupMark m, bool entity) => m.What switch
    {
        SetupMark.Hidden => m.Detail is { } why ? $"Hidden from assistants ({why})" : "Hidden from assistants",
        // ADR 0033: the mark means more on an entity than on a field, and the page says which.
        SetupMark.ReadOnly => entity ? "Read-only for assistants: a suggestion of an assistant that would create, edit or delete a record of it is refused"
                                     : "Never edited directly; assistants can read it, and an action of the app may still write it",
        SetupMark.Sensitive => "Sensitive: an assistant and anyone without the right see ***",
        SetupMark.DirectEdit => "People and assistants may suggest an edit of it directly",
        SetupMark.Stamped => $"Set by the app on every save ({m.Detail}): a card shows \"set when applied\"",
        _ => "Technical: folded on a card",
    };

    // ---- guards --------------------------------------------------------------------------------------------------------

    private SettingsGroup Guards()
    {
        var db = _sp.GetRequiredService<DatabaseDeclarations>();
        var health = _sp.GetRequiredService<VetoableHealth>();
        var items = new List<SettingsItem>();
        var fromJson = (_setup.Json?.HttpRead ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inCode = db.HttpReadHosts.Where(h => !fromJson.Contains(h)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        const string hosts = "Other systems an action may read from while it runs";
        if (db.HttpReadHosts.Count == 0) items.Add(Item("guards.httpRead", hosts, "None: an action can call no other system while it runs", SettingsSource.Default, protects: true));
        if (inCode.Count > 0) items.Add(List("guards.httpRead.code", hosts, "Reading only (GET, HEAD), from these hosts", inCode, SettingsSource.Code, protects: true));
        if (fromJson.Count > 0) items.Add(List("guards.httpRead.json", hosts, "Reading only (GET, HEAD), from these hosts", fromJson.Order(StringComparer.OrdinalIgnoreCase), SettingsSource.Json, protects: true));

        if (db.TriggerSafe.Count == 0) items.Add(Item("guards.triggers", "Database triggers declared safe", "None", SettingsSource.Default, protects: true));
        foreach (var (table, writes) in db.TriggerSafe.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
            items.Add(writes.Length == 0
                ? Item($"guards.trigger:{table}", $"The trigger on {table}", "Declared safe: it writes no other table", SettingsSource.Code, protects: true)
                : List($"guards.trigger:{table}", $"The trigger on {table}", "Declared safe: it writes these tables", writes, SettingsSource.Code, protects: true));

        items.Add(Item("guards.acceptWeakGuard", "Start even when a guard does not work in this setup", db.AcceptWeakGuard ? "Yes: the weakness is reported at every start" : "No: the app stops instead",
            db.AcceptWeakGuard ? SettingsSource.Code : SettingsSource.Default, protects: true));
        var weak = health.Warnings.Any(w => w.StartsWith("Vetoable's guard does not work", StringComparison.Ordinal));
        items.Add(Item("guards.canary", "The check of the guards at startup",
            health.CanaryRuns == 0 ? "Not run yet: it runs before the first suggestion" : weak ? "It found a guard that does not work here: see Needs attention"
            : $"Passed ({Number(health.CanaryRuns)} {(health.CanaryRuns == 1 ? "database" : "databases")} checked)", SettingsSource.Fixed, protects: true));
        items.Add(Item("guards.network", "While an action runs, it can send nothing to another system", "Always: email, messages and writes over HTTP are refused; what it wants to send waits for the approval", SettingsSource.Fixed, protects: true));
        items.Add(Item("guards.clockWindow", "A time the app stamps may differ from the run's clock by", Words(StampedColumns.ClockWindow), SettingsSource.Fixed, protects: true));
        return new SettingsGroup(SettingsGroup.Guards, "Guards", "What keeps a suggestion from doing more than its card shows.", items, []);
    }

    // ---- background work -----------------------------------------------------------------------------------------------

    private SettingsGroup Background()
    {
        var items = new List<SettingsItem>();
        var shipped = new VetoableOptions();
        if (IsRegistered(typeof(VetoableBackgroundOptions)) && _sp.GetService<VetoableBackgroundOptions>() is { } o)
        {
            var d = new VetoableBackgroundOptions();
            items.Add(Item("background.on", "Background work", "On: effects are sent, old suggestions expire, approved suggestions are applied again after a failure", SettingsSource.Code));
            items.Add(Option("background.maxAttempts", "Tries to send an effect before it is given up", o.MaxAttempts, d.MaxAttempts, v => Number(v)));
            items.Add(Option("background.lease", "One instance holds an effect it is sending for", o.Lease, d.Lease, Words));
            items.Add(Option("background.interval", "It looks for work every", o.Interval, d.Interval, Words));
            items.Add(Option("background.batch", "It takes at most this many at a time", o.Batch, d.Batch, v => Number(v)));
            items.Add(Item("background.sendWait", "Wait between tries to send an effect", "Doubles each time, up to 1 hour", SettingsSource.Fixed));
        }
        else
            items.Add(Item("background.on", "Background work", "Off (AddVetoableBackground is not registered): effects are not sent and nothing expires on its own", SettingsSource.Default));
        items.Add(Option("background.applyAttempts", "Tries to apply an approved suggestion before it ends as failed", _options.MaxApplyAttempts, shipped.MaxApplyAttempts, v => Number(v)));
        items.Add(Item("background.applyWait", "Wait between tries to apply", "Doubles each time, up to 5 minutes", SettingsSource.Fixed));
        items.Add(Option("background.applyLease", "One instance holds a suggestion it is applying for", _options.EffectiveApplyLease, shipped.ApplyLease, Words));
        if (IsRegistered(typeof(IChangeSetStore)) && _sp.GetService<IChangeSetStore>() is { } store)
            items.Add(Item("background.oneRunner", "One runner applies a suggestion at a time", store is IApplyClaims
                ? "Yes: a request, the background apply or another instance that comes while it is being applied runs nothing"
                : $"No: the store ({store.GetType().Name}) keeps no apply claims (IApplyClaims), so an action can run twice at apply", SettingsSource.Fixed, protects: true));
        return new SettingsGroup(SettingsGroup.Background, "Background work", "What runs without a person: sending effects, expiring suggestions, trying an apply again.", items, []);
    }

    // ---- console and API -----------------------------------------------------------------------------------------------

    private static readonly (string Feature, string Words)[] FeatureWords =
    [
        (VetoableFeature.Changes, "Suggestions and decisions"), (VetoableFeature.Records, "A record's badge and history"), (VetoableFeature.Audit, "The log"),
        (VetoableFeature.AgentRuns, "Assistant activity"), (VetoableFeature.ReviewRecord, "How the assistant is doing"), (VetoableFeature.Agents, "What the assistant sees"),
        (VetoableFeature.Chat, "The assistant chat"), (VetoableFeature.Events, "Live updates"), (VetoableFeature.Ask, "Questions about a suggestion"), (VetoableFeature.Settings, "Settings"),
    ];

    private async Task<SettingsGroup> ConsoleAsync()
    {
        var items = new List<SettingsItem>();
        var sections = new List<SettingsSection>();
        var mapped = _endpoints.Select(e => e.Metadata.GetMetadata<VetoableFeature>()?.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
        items.Add(List("console.mapped", "What this server offers", "These parts are mapped", FeatureWords.Where(f => mapped.Contains(f.Feature)).Select(f => f.Words), SettingsSource.Code));
        if (FeatureWords.Where(f => !mapped.Contains(f.Feature)).Select(f => f.Words).ToList() is { Count: > 0 } off)
            items.Add(List("console.unmapped", "What it does not offer", "These parts are not mapped", off, SettingsSource.Default));
        items.Add(Item("console.apiVersion", "The API's version", MetaEndpoints.ApiVersion, SettingsSource.Fixed));
        items.Add(Item("console.page.suggestions", "Suggestions in one page", $"{ChangeSetList.DefaultLimit} (at most {ChangeSetList.MaxLimit})", SettingsSource.Fixed));
        items.Add(Item("console.page.audit", "Log entries in one page", $"{AuditEndpoints.DefaultLimit} (at most {AuditEndpoints.MaxLimit})", SettingsSource.Fixed));

        var staff = await HasPolicyAsync(VetoablePolicies.Staff);
        var consoles = _endpoints.Select(e => e.Metadata.GetMetadata<VetoableConsoleMapping>()).OfType<VetoableConsoleMapping>().ToList();
        if (consoles.Count == 0) items.Add(Item("console.page", "The console page", "Not mapped (MapVetoableConsole)", SettingsSource.Default));
        var shipped = VetoableConsoleMapping.Of("/vetoable", new VetoableConsoleOptions());
        foreach (var c in consoles)
        {
            var id = $"console:{c.Path}";
            var access = c.AllowAnonymous ? Item($"{id}.access", "Who can open the page", "Anyone, signed in or not. It opens the page, not the data: every window reads with the person's own rights", SettingsSource.Code, protects: true)
                : c.HasOwnRule ? Item($"{id}.access", "Who can open the page", "Decided by the app's own rule (set in code)", SettingsSource.Code, protects: true)
                : c.Authorization is { } name ? Item($"{id}.access", "Who can open the page", ByPolicy(name), SettingsSource.Policy, protects: true)
                : staff ? Item($"{id}.access", "Who can open the page", ByPolicy(VetoablePolicies.Staff), SettingsSource.Policy, protects: true)
                : Item($"{id}.access", "Who can open the page", "Only a developer on this machine (Development, localhost, no proxy), until the app says who", SettingsSource.Default, protects: true);
            sections.Add(new SettingsSection(id, $"The console at {c.Path}",
            [
                Option($"{id}.title", "Its title", c.Title, shipped.Title, v => v),
                access,
                Option($"{id}.anonymous", "Open without signing in", c.AllowAnonymous, shipped.AllowAnonymous, YesNo, protects: true),
                Option($"{id}.readOnly", "A viewer only: no button that decides or writes", c.ReadOnly, shipped.ReadOnly, v => v ? "Yes. It is a view, not a right: what a person may do is still decided by their rights" : "No"),
                Option($"{id}.appPath", "Its link back to the app", c.AppPath, shipped.AppPath, v => v ?? "None"),
                Option($"{id}.colorScheme", "Light or dark", c.ColorScheme, shipped.ColorScheme, v => v == "light dark" ? "Follows the visitor's system" : v),
                Option($"{id}.apiBase", "Where it reads the API", c.ApiBase, shipped.ApiBase, v => v),
            ]));
        }

        var defaults = VetoableEventStreamMapping.Of("", new VetoableEventStreamOptions());
        foreach (var o in _endpoints.Select(e => e.Metadata.GetMetadata<VetoableEventStreamMapping>()).OfType<VetoableEventStreamMapping>())
        {
            var id = $"stream:{o.Pattern}";
            var own = new List<SettingsItem>
            {
                Option($"{id}.perPerson", "Open streams one person may hold", o.MaxStreamsPerPerson, defaults.MaxStreamsPerPerson, v => $"{Number(v)}; one more closes the oldest"),
                Option($"{id}.maxDuration", "A stream ends and reconnects after", o.MaxDuration, defaults.MaxDuration, Words),
                Option($"{id}.keepAlive", "A sign of life is sent every", o.KeepAlive, defaults.KeepAlive, Words),
                Option($"{id}.poll", "The log is read for news every", o.Poll, defaults.Poll, Words),
                Option($"{id}.resyncAfter", "A window this far behind reads everything again", o.ResyncAfter, defaults.ResyncAfter, v => $"{Number(v)} entries"),
            };
            if (o.Partitioned) own.Add(Item($"{id}.partition", "One reader per tenant or store", InCode, SettingsSource.Code));
            sections.Add(new SettingsSection(id, $"Live updates at {o.Pattern}", own));
        }
        return new SettingsGroup(SettingsGroup.Console, "Console and API", "The page people open, what the server offers and the limits of live updates.", items, sections);
    }

    // ---- versions ------------------------------------------------------------------------------------------------------

    private static readonly string[] Product = ["Vetoable.Evidence", "Vetoable.Abstractions", "Vetoable.Core", "Vetoable.EntityFrameworkCore", "Vetoable.AspNetCore", "Vetoable.Agent", "Vetoable.Mcp", "Vetoable.Blazor"];

    internal static string VersionOf(Assembly a)
    {
        var v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "unknown";
        return v.Split('+')[0]; // without the commit the build adds
    }

    private SettingsGroup Versions()
    {
        var shipped = new VetoableOptions();
        var environment = _options.EffectiveEnvironment;
        var packages = _sp.GetServices<IVetoablePackage>().OrderBy(p => p.PackageId, StringComparer.Ordinal).Select(p => $"{p.Name} ({p.PackageId}) {p.Version}").ToList();
        var items = new List<SettingsItem>
        {
            Item("versions.library", "Vetoable", VersionOf(typeof(ChangeSetService).Assembly), SettingsSource.Fixed),
            Item("versions.api", "The API", MetaEndpoints.ApiVersion, SettingsSource.Fixed),
            Item("versions.schema", "Vetoable's tables", $"Version {VetoableSchemaRow.Current}", SettingsSource.Fixed),
            Option("versions.upgradeTables", "Vetoable upgrades its own tables when it finds an older version", _options.UpgradeTables, shipped.UpgradeTables,
                v => v ? "Yes" : "No: the app stops and names the script to run"),
            Item("versions.seam", "Extension version (a package must match it)", Number(VetoableSeam.Breaking), SettingsSource.Fixed),
            Item("versions.seamLevel", "Extension level (a package needs at most this)", Number(VetoableSeam.Additive), SettingsSource.Fixed),
            List("versions.assemblies", "Vetoable's parts in this app", "These are loaded",
                AppDomain.CurrentDomain.GetAssemblies().Where(a => Product.Contains(a.GetName().Name)).OrderBy(a => a.GetName().Name, StringComparer.Ordinal)
                    .Select(a => $"{a.GetName().Name} {VersionOf(a)}").Distinct(StringComparer.Ordinal), SettingsSource.Fixed),
            packages.Count == 0
                ? Item("versions.packages", "Installed packages", "None", SettingsSource.Default)
                : List("versions.packages", "Installed packages", "These extend Vetoable", packages, SettingsSource.Code),
            _setup.JsonSource switch
            {
                "file" => Item("versions.json", "vetoable.json", $"Loaded from the file {_setup.JsonFileName} (where it lies is in the startup log)", SettingsSource.Json),
                "code" => Item("versions.json", "vetoable.json", "Given in code", SettingsSource.Code),
                _ => Item("versions.json", "vetoable.json", "None: only attributes and code configure Vetoable", SettingsSource.Default),
            },
            Item("versions.environment", "The environment", environment, string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase) ? SettingsSource.Default : SettingsSource.AppSettings),
        };
        return new SettingsGroup(SettingsGroup.Versions, "Versions", "Which Vetoable this is and what it was started with.", items, []);
    }
}
