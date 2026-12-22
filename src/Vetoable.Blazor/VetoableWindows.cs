using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace Vetoable.Blazor;

/// <summary>
/// A window as a Blazor component: it renders its tag (the windows' bundle, <c>MapVetoableUi()</c>), writes its parameters
/// as the tag's attributes and turns the tag's events into <see cref="EventCallback{T}"/>s. No logic of its own: the
/// window reads its data through the API as the signed-in person, with the app's cookie (docs/reference/windows.md).
/// </summary>
public abstract class VetoableWindow : ComponentBase
{
    /// <summary>light or dark; without it the page's color-scheme decides.</summary>
    [Parameter] public string? Theme { get; set; }

    /// <summary>The level of the window's own heading (default 2).</summary>
    [Parameter] public int? HeadingLevel { get; set; }

    /// <summary>This window's API base URL, when not the page's (<see cref="VetoableRoot"/>).</summary>
    [Parameter] public string? BaseUrl { get; set; }

    [Parameter] public string? Class { get; set; }

    [Parameter] public EventCallback<VetoableErrorEventArgs> OnError { get; set; }

    /// <summary>Any other attribute, as it is (id, style, data-*).</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected abstract string Tag { get; }

    /// <summary>The tag's own attributes, always the same names in the same order (null or false: absent).</summary>
    protected abstract IEnumerable<(string Name, object? Value)> Attributes();

    /// <summary>The tag's own events.</summary>
    protected virtual IEnumerable<(string Name, object? Callback, bool PreventDefault)> Events() => [];

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        // Attributes and event handlers in one splat (diffed by name); prevent-default per cancelable event.
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
        if (AdditionalAttributes is not null) foreach (var (k, v) in AdditionalAttributes) attributes[k] = v;
        foreach (var (name, value) in Common().Concat(Attributes()))
            if (AttributeText(value) is { } text) attributes[name] = text;
        if (OnError.HasDelegate) attributes["onvetoable-error"] = EventCallback.Factory.Create(this, OnError);
        var prevent = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, callback, preventDefault) in Events())
        {
            if (callback is null) continue;
            attributes["on" + name] = callback;
            if (preventDefault) prevent.Add(name);
        }
        builder.OpenElement(0, Tag);
        builder.AddMultipleAttributes(1, attributes);
        builder.AddEventPreventDefaultAttribute(2, "onvetoable-open", prevent.Contains("vetoable-open"));
        builder.AddEventPreventDefaultAttribute(3, "onvetoable-open-run", prevent.Contains("vetoable-open-run"));
        builder.CloseElement();
    }

    private IEnumerable<(string, object?)> Common() =>
        [("theme", Theme), ("heading-level", HeadingLevel), ("base-url", BaseUrl), ("class", Class)];

    /// <summary>true → present and empty, false/null → absent, numbers in invariant text.</summary>
    private static object? AttributeText(object? value) => value switch
    {
        null or false => null,
        true => "",
        int or long => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
        _ => value,
    };

    /// <summary>The callback when it has a delegate, else null (no event attribute is written).</summary>
    protected object? Handler<T>(EventCallback<T> callback) => callback.HasDelegate ? EventCallback.Factory.Create(this, callback) : null;
}

/// <summary>Lists with a change open next to them: <c>HandleOpen</c> lets the app open it instead.</summary>
public abstract class VetoableListWindow : VetoableWindow
{
    /// <summary>Comma-separated server statuses (not with waiting-for-me).</summary>
    [Parameter] public string? Status { get; set; }
    [Parameter] public int? Limit { get; set; }
    /// <summary>inline: the chosen change opens next to the list; none: only OnOpen.</summary>
    [Parameter] public string? Detail { get; set; }
    [Parameter] public string? Selected { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    /// <summary>With an OnOpen handler: the window does not open the change itself (its event's default is prevented).</summary>
    [Parameter] public bool HandleOpen { get; set; }

    protected IEnumerable<(string, object?)> ListAttributes() =>
        [("status", Status), ("limit", Limit), ("detail", Detail), ("selected", Selected)];

    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), HandleOpen && OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-inbox&gt;: what waits for me, the chosen change beside the list.</summary>
public sealed class VetoableInbox : VetoableListWindow
{
    protected override string Tag => "vetoable-inbox";
    protected override IEnumerable<(string, object?)> Attributes() => ListAttributes();
}

/// <summary>&lt;vetoable-changes view="all|waiting-for-me|mine"&gt;: the list of changes.</summary>
public sealed class VetoableChanges : VetoableListWindow
{
    [Parameter] public string? View { get; set; }
    protected override string Tag => "vetoable-changes";
    protected override IEnumerable<(string, object?)> Attributes() => [("view", View), .. ListAttributes()];
}

/// <summary>&lt;vetoable-change change-id&gt;: one change, its decisions by the person's own click.</summary>
public sealed class VetoableChange : VetoableWindow
{
    [Parameter, EditorRequired] public string? ChangeId { get; set; }
    [Parameter] public bool Compact { get; set; }
    [Parameter] public EventCallback<VetoableDecidedEventArgs> OnDecided { get; set; }
    [Parameter] public EventCallback<VetoableOpenRunEventArgs> OnOpenRun { get; set; }
    [Parameter] public bool HandleOpenRun { get; set; }
    protected override string Tag => "vetoable-change";
    protected override IEnumerable<(string, object?)> Attributes() => [("change-id", ChangeId), ("compact", Compact)];
    protected override IEnumerable<(string, object?, bool)> Events() =>
        [("vetoable-decided", Handler(OnDecided), false), ("vetoable-open-run", Handler(OnOpenRun), HandleOpenRun && OnOpenRun.HasDelegate)];
}

/// <summary>&lt;vetoable-record-badge entity key&gt;: "1 change waits" on a record's page.</summary>
public sealed class VetoableRecordBadge : VetoableWindow
{
    [Parameter, EditorRequired] public string? Entity { get; set; }
    /// <summary>The record's key as changes show it (a composite key escaped).</summary>
    [Parameter, EditorRequired] public string? Key { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-record-badge";
    protected override IEnumerable<(string, object?)> Attributes() => [("entity", Entity), ("key", Key)];
    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-bell href&gt;: what waits for this person, for a header (ADR 0016 §21).</summary>
public sealed class VetoableBell : VetoableWindow
{
    /// <summary>Where "All approvals" goes; the console's path by default.</summary>
    [Parameter] public string? Href { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-bell";
    protected override IEnumerable<(string, object?)> Attributes() => [("href", Href)];
    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-record-history entity key&gt;: a record's changes and their audit log.</summary>
public sealed class VetoableRecordHistory : VetoableWindow
{
    [Parameter, EditorRequired] public string? Entity { get; set; }
    [Parameter, EditorRequired] public string? Key { get; set; }
    [Parameter] public int? Limit { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-record-history";
    protected override IEnumerable<(string, object?)> Attributes() => [("entity", Entity), ("key", Key), ("limit", Limit)];
    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-audit&gt;: the audit log - search, check, export.</summary>
public sealed class VetoableAudit : VetoableWindow
{
    [Parameter] public string? ChangeSet { get; set; }
    [Parameter] public int? Limit { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-audit";
    protected override IEnumerable<(string, object?)> Attributes() => [("change-set", ChangeSet), ("limit", Limit)];
    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-agent-runs&gt;: what the assistant did, the chosen run beside the list.</summary>
public sealed class VetoableAgentRuns : VetoableWindow
{
    [Parameter] public bool Mine { get; set; }
    [Parameter] public string? Agent { get; set; }
    [Parameter] public string? ChangeSet { get; set; }
    [Parameter] public int? Limit { get; set; }
    [Parameter] public string? Detail { get; set; }
    [Parameter] public string? Selected { get; set; }
    [Parameter] public EventCallback<VetoableOpenRunEventArgs> OnOpenRun { get; set; }
    [Parameter] public bool HandleOpenRun { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-agent-runs";
    protected override IEnumerable<(string, object?)> Attributes() =>
        [("mine", Mine), ("agent", Agent), ("change-set", ChangeSet), ("limit", Limit), ("detail", Detail), ("selected", Selected)];
    protected override IEnumerable<(string, object?, bool)> Events() =>
        [("vetoable-open-run", Handler(OnOpenRun), HandleOpenRun && OnOpenRun.HasDelegate), ("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-agent-run run-id&gt;: one run, step by step.</summary>
public sealed class VetoableAgentRun : VetoableWindow
{
    [Parameter, EditorRequired] public string? RunId { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    protected override string Tag => "vetoable-agent-run";
    protected override IEnumerable<(string, object?)> Attributes() => [("run-id", RunId)];
    protected override IEnumerable<(string, object?, bool)> Events() => [("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate)];
}

/// <summary>&lt;vetoable-agents&gt;: what an assistant may do and sees.</summary>
public sealed class VetoableAgents : VetoableWindow
{
    [Parameter] public string? Agent { get; set; }
    /// <summary>me (default) or a person's id (administrators).</summary>
    [Parameter] public string? For { get; set; }
    protected override string Tag => "vetoable-agents";
    protected override IEnumerable<(string, object?)> Attributes() => [("agent", Agent), ("for", For)];
}

/// <summary>&lt;vetoable-settings&gt;: every setting in force, read-only (ADR 0030); for a person who may view settings.</summary>
public sealed class VetoableSettings : VetoableWindow
{
    /// <summary>Words already in the filter box.</summary>
    [Parameter] public string? Filter { get; set; }
    protected override string Tag => "vetoable-settings";
    protected override IEnumerable<(string, object?)> Attributes() => [("filter", Filter)];
}

/// <summary>&lt;vetoable-chat&gt;: the staff chat with the built-in assistant.</summary>
public sealed class VetoableChat : VetoableWindow
{
    [Parameter] public string? ConversationId { get; set; }
    [Parameter] public EventCallback<VetoableConversationEventArgs> OnConversation { get; set; }
    [Parameter] public EventCallback<VetoableMessageSentEventArgs> OnMessageSent { get; set; }
    [Parameter] public EventCallback<VetoableOpenEventArgs> OnOpen { get; set; }
    [Parameter] public EventCallback<VetoableDecidedEventArgs> OnDecided { get; set; }
    protected override string Tag => "vetoable-chat";
    protected override IEnumerable<(string, object?)> Attributes() => [("conversation-id", ConversationId)];
    protected override IEnumerable<(string, object?, bool)> Events() =>
    [
        ("vetoable-conversation", Handler(OnConversation), false),
        ("vetoable-message-sent", Handler(OnMessageSent), false),
        ("vetoable-open", Handler(OnOpen), OnOpen.HasDelegate),
        ("vetoable-decided", Handler(OnDecided), false),
    ];
}

/// <summary>&lt;vetoable-root base-url&gt;: one API base URL for the windows inside.</summary>
public sealed class VetoableRoot : ComponentBase
{
    [Parameter] public string? BaseUrl { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "vetoable-root");
        builder.AddAttribute(1, "base-url", BaseUrl);
        builder.AddContent(2, ChildContent);
        builder.CloseElement();
    }
}
