using Microsoft.AspNetCore.Components;

namespace Vetoable.Blazor;

/// <summary>vetoable-open: a change to open (the record badge adds its record). Cancelable: see <c>HandleOpen</c>.</summary>
public class VetoableOpenEventArgs : EventArgs
{
    public string? ChangeId { get; set; }
    public string? Entity { get; set; }
    public string? Key { get; set; }
}

/// <summary>vetoable-open-run: a run of the assistant to open.</summary>
public class VetoableOpenRunEventArgs : EventArgs
{
    public string RunId { get; set; } = "";
}

/// <summary>vetoable-decided: a decision the person made in a window, and what the server answered.</summary>
public class VetoableDecidedEventArgs : EventArgs
{
    public string ChangeId { get; set; } = "";
    /// <summary>approve, reject, withdraw, apply or revert.</summary>
    public string Action { get; set; } = "";
    public string Status { get; set; } = "";
    public long Version { get; set; }
    /// <summary>On take back: the new change that takes this one back.</summary>
    public string? NewChangeId { get; set; }
}

/// <summary>vetoable-error: a request failed, by its code (the window already said it to the person).</summary>
public class VetoableErrorEventArgs : EventArgs
{
    public string Code { get; set; } = "";
    public int? Status { get; set; }
    public string? TraceId { get; set; }
}

/// <summary>vetoable-conversation: the chat started a conversation (keep its id to continue it).</summary>
public class VetoableConversationEventArgs : EventArgs
{
    public string ConversationId { get; set; } = "";
}

/// <summary>vetoable-message-sent: the chat delivered a message.</summary>
public class VetoableMessageSentEventArgs : EventArgs
{
    public string ConversationId { get; set; } = "";
    public string ClientMessageId { get; set; } = "";
}

/// <summary>
/// The windows' DOM events as Blazor events (<c>@onvetoable-decided</c>, …). Their <c>detail</c> becomes the event args
/// through <c>Vetoable.Blazor.lib.module.js</c>, which Blazor loads by itself (a JS initializer: a file, no inline script).
/// </summary>
[EventHandler("onvetoable-open", typeof(VetoableOpenEventArgs), enableStopPropagation: true, enablePreventDefault: true)]
[EventHandler("onvetoable-open-run", typeof(VetoableOpenRunEventArgs), enableStopPropagation: true, enablePreventDefault: true)]
[EventHandler("onvetoable-decided", typeof(VetoableDecidedEventArgs), enableStopPropagation: true, enablePreventDefault: false)]
[EventHandler("onvetoable-error", typeof(VetoableErrorEventArgs), enableStopPropagation: true, enablePreventDefault: false)]
[EventHandler("onvetoable-conversation", typeof(VetoableConversationEventArgs), enableStopPropagation: true, enablePreventDefault: false)]
[EventHandler("onvetoable-message-sent", typeof(VetoableMessageSentEventArgs), enableStopPropagation: true, enablePreventDefault: false)]
public static class EventHandlers;
