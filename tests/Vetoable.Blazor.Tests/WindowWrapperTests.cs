using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.AspNetCore;

namespace Vetoable.Blazor.Tests;

/// <summary>The Blazor wrappers render their tag with its attributes and turn its events into EventCallbacks - nothing else.</summary>
public class WindowWrapperTests : TestContext
{
    [Fact]
    public void Each_wrapper_renders_its_tag_with_its_attributes()
    {
        void Has(string markup, string tag, params (string Name, string Value)[] attrs)
        {
            var html = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(markup);
            var el = html.QuerySelector(tag);
            Assert.True(el is not null, $"{tag} in {markup}");
            foreach (var (name, value) in attrs) Assert.True(el!.GetAttribute(name) == value, $"{tag} {name}: {el.GetAttribute(name)} in {markup}");
        }

        Has(RenderComponent<VetoableInbox>(p => p.Add(x => x.Theme, "dark").Add(x => x.HeadingLevel, 3).Add(x => x.BaseUrl, "/api/v").Add(x => x.Class, "mine")).Markup,
            "vetoable-inbox", ("theme", "dark"), ("heading-level", "3"), ("base-url", "/api/v"), ("class", "mine"));
        Has(RenderComponent<VetoableChanges>(p => p.Add(x => x.View, "mine").Add(x => x.Status, "Applied,Rejected").Add(x => x.Limit, 5).Add(x => x.Detail, "none")).Markup,
            "vetoable-changes", ("view", "mine"), ("status", "Applied,Rejected"), ("limit", "5"), ("detail", "none"));
        Has(RenderComponent<VetoableChange>(p => p.Add(x => x.ChangeId, "c1").Add(x => x.Compact, true)).Markup, "vetoable-change", ("change-id", "c1"), ("compact", ""));
        Has(RenderComponent<VetoableRecordBadge>(p => p.Add(x => x.Entity, "Order").Add(x => x.Key, "a\\,b,c")).Markup, "vetoable-record-badge", ("entity", "Order"), ("key", "a\\,b,c"));
        Has(RenderComponent<VetoableRecordHistory>(p => p.Add(x => x.Entity, "Order").Add(x => x.Key, "10249").Add(x => x.Limit, 3)).Markup,
            "vetoable-record-history", ("entity", "Order"), ("key", "10249"), ("limit", "3"));
        Has(RenderComponent<VetoableAudit>(p => p.Add(x => x.ChangeSet, "c1").Add(x => x.Limit, 50)).Markup, "vetoable-audit", ("change-set", "c1"), ("limit", "50"));
        Has(RenderComponent<VetoableAgentRuns>(p => p.Add(x => x.Mine, true).Add(x => x.Agent, "agent:assistant").Add(x => x.ChangeSet, "c1")).Markup,
            "vetoable-agent-runs", ("mine", ""), ("agent", "agent:assistant"), ("change-set", "c1"));
        Has(RenderComponent<VetoableAgentRun>(p => p.Add(x => x.RunId, "chat:sam:1")).Markup, "vetoable-agent-run", ("run-id", "chat:sam:1"));
        Has(RenderComponent<VetoableAgents>(p => p.Add(x => x.Agent, "*").Add(x => x.For, "priya")).Markup, "vetoable-agents", ("agent", "*"), ("for", "priya"));
        Has(RenderComponent<VetoableSettings>(p => p.Add(x => x.Filter, "refund")).Markup, "vetoable-settings", ("filter", "refund"));
        Has(RenderComponent<VetoableChat>(p => p.Add(x => x.ConversationId, "c_1")).Markup, "vetoable-chat", ("conversation-id", "c_1"));
        Has(RenderComponent<VetoableBell>(p => p.Add(x => x.Href, "/admin/approvals")).Markup, "vetoable-bell", ("href", "/admin/approvals"));
    }

    [Fact]
    public void False_and_absent_parameters_write_no_attribute_and_other_attributes_pass_through()
    {
        var cut = RenderComponent<VetoableChange>(p => p.Add(x => x.ChangeId, "c1").Add(x => x.Compact, false).AddUnmatched("data-test", "x"));
        var el = cut.Find("vetoable-change");
        Assert.False(el.HasAttribute("compact"));
        Assert.False(el.HasAttribute("theme"));
        Assert.Equal("x", el.GetAttribute("data-test"));
        Assert.DoesNotContain("onvetoable", cut.Markup); // no handler, no event attribute
    }

    [Fact]
    public async Task Events_arrive_as_EventCallbacks_with_their_detail()
    {
        VetoableDecidedEventArgs? decided = null;
        VetoableErrorEventArgs? error = null;
        var cut = RenderComponent<VetoableChange>(p => p
            .Add(x => x.ChangeId, "c1")
            .Add(x => x.OnDecided, e => decided = e)
            .Add(x => x.OnError, e => error = e));
        await cut.Find("vetoable-change").TriggerEventAsync("onvetoable-decided",
            new VetoableDecidedEventArgs { ChangeId = "c1", Action = "approve", Status = "approved", Version = 2 });
        await cut.Find("vetoable-change").TriggerEventAsync("onvetoable-error", new VetoableErrorEventArgs { Code = "forbidden", Status = 403 });
        Assert.Equal(("c1", "approve", "approved", 2L), (decided!.ChangeId, decided.Action, decided.Status, decided.Version));
        Assert.Equal(("forbidden", 403), (error!.Code, error.Status));
    }

    [Fact]
    public async Task The_chat_forwards_its_events_including_those_of_its_cards()
    {
        var calls = new List<string>();
        var cut = RenderComponent<VetoableChat>(p => p
            .Add(x => x.OnConversation, e => calls.Add("conversation " + e.ConversationId))
            .Add(x => x.OnMessageSent, e => calls.Add("sent " + e.ClientMessageId))
            .Add(x => x.OnOpen, e => calls.Add("open " + e.ChangeId))
            .Add(x => x.OnDecided, e => calls.Add("decided " + e.Status)));
        var chat = () => cut.Find("vetoable-chat");
        await chat().TriggerEventAsync("onvetoable-conversation", new VetoableConversationEventArgs { ConversationId = "c_1" });
        await chat().TriggerEventAsync("onvetoable-message-sent", new VetoableMessageSentEventArgs { ConversationId = "c_1", ClientMessageId = "k" });
        await chat().TriggerEventAsync("onvetoable-open", new VetoableOpenEventArgs { ChangeId = "x" });
        await chat().TriggerEventAsync("onvetoable-decided", new VetoableDecidedEventArgs { Status = "rejected" });
        Assert.Equal(["conversation c_1", "sent k", "open x", "decided rejected"], calls);
    }

    [Fact]
    public async Task HandleOpen_with_a_handler_prevents_the_window_opening_the_change_itself()
    {
        VetoableOpenEventArgs? opened = null;
        var handled = RenderComponent<VetoableInbox>(p => p.Add(x => x.OnOpen, e => opened = e).Add(x => x.HandleOpen, true));
        var notHandled = RenderComponent<VetoableInbox>(p => p.Add(x => x.OnOpen, _ => { }));
        var noHandler = RenderComponent<VetoableInbox>(p => p.Add(x => x.HandleOpen, true));
        Assert.Contains("onvetoable-open:preventdefault", handled.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("preventdefault", notHandled.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("preventdefault", noHandler.Markup, StringComparison.OrdinalIgnoreCase);
        await handled.Find("vetoable-inbox").TriggerEventAsync("onvetoable-open", new VetoableOpenEventArgs { ChangeId = "c9" });
        Assert.Equal("c9", opened!.ChangeId);
    }

    [Fact]
    public void The_root_passes_its_base_url_and_holds_the_windows()
    {
        var cut = RenderComponent<VetoableRoot>(p => p.Add(x => x.BaseUrl, "/other").AddChildContent<VetoableInbox>());
        Assert.Equal("/other", cut.Find("vetoable-root").GetAttribute("base-url"));
        Assert.NotNull(cut.Find("vetoable-root vetoable-inbox"));
    }

    [Fact]
    public void The_script_tag_is_the_bundle_MapVetoableUi_serves_with_its_integrity_under_the_base_path()
    {
        var script = RenderComponent<VetoableUiScript>().Find("script");
        Assert.Equal("module", script.GetAttribute("type"));
        Assert.Equal(VetoableUi.Path, script.GetAttribute("src"));
        Assert.Equal(VetoableUi.Integrity, script.GetAttribute("integrity"));
        Assert.Equal("anonymous", script.GetAttribute("crossorigin"));
        Assert.Equal("", script.TextContent); // a file, never an inline script

        using var under = new TestContext();
        under.Services.AddSingleton<NavigationManager>(new BasePathNavigation("http://shop.test/app/"));
        Assert.Equal("/app" + VetoableUi.Path, under.RenderComponent<VetoableUiScript>().Find("script").GetAttribute("src"));
    }

    private sealed class BasePathNavigation : NavigationManager
    {
        public BasePathNavigation(string baseUri) => Initialize(baseUri, baseUri);
    }
}
