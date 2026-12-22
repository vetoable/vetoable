# Limits of questions about a suggestion

A person who looks at a suggestion can ask the assistant about it ("why this customer?"). Every question is a call to your
model, so it costs tokens. `AgentChatOptions.Questions` (namespace `Vetoable.Agent`) holds the caps, and the host sets them
where it registers the assistant:

```csharp
builder.Services.AddVetoableAgent(o =>
{
    o.Questions = new AgentQuestionLimits { MaxPerPersonPerHour = 5, MaxOutputTokens = 400 };
});
```

That is the one supported way to set them. The Settings page (Admin · Settings, under Agents) shows the values in force and
marks the ones that differ from the defaults.

| Property | Default | What it caps |
|---|---|---|
| `MaxPerPersonPerHour` | 10 | Questions one person may ask in an hour, over all suggestions. The next one is refused with a sentence that says so. |
| `MaxPerSuggestion` | 20 | Questions about one suggestion, from everybody together. After that the card no longer offers asking. |
| `MaxOutputTokens` | 800 | Output tokens of one answer. It is sent to the model as its limit, and an answer the model reports as longer is dropped. |
| `MaxToolCalls` | 6 | Lookups (describe, query, get) the assistant may make for one answer. Further ones are not run and it is told to answer with what it has. |
| `MaxDuration` | 60 seconds | Time for one answer. After it the question ends as "could not answer". |

`AgentQuestionLimits` is a record: write `new AgentQuestionLimits { ... }`, or `o.Questions with { ... }` to change one value.

What to know:

- **The hourly count is kept in memory, per process**, like the assistant's proposal limit ([limits](../limits.md)): it starts
  again when the process restarts, and several processes each count their own. The count per suggestion is read from the
  stored questions, so it holds across processes and restarts.
- A question only reads. Whatever the limits are, it can never suggest, approve or change anything.
- The limits of the assistant's own runs (model calls, tool calls, tokens, suggestions per run) are `AgentChatOptions.Limits`,
  an `AgentLimits`, set in the same place.
- Without `MapVetoable()` (or with no `IChatClient` registered) nobody can ask, and the limits do nothing.
