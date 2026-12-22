using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

internal sealed record QuestionRequest(Guid? Id, string? Text);
/// <summary>
/// A fact chip as people read it (rehearsal 3): the read's names, and the card's words for them - the entity's label, the
/// field's label, the record's name. The chip says "Adventurer GPS Watch · #99 · Available stock 100", never a property name.
/// </summary>
internal sealed record QuestionFactView(string Tool, string? Entity, string? Key, string? Field, string? Value)
{
    /// <summary>The entity in people's words ("Catalog item"), as the card's diff says it.</summary>
    public string? EntityLabel { get; init; }
    /// <summary>The field in people's words ("Available stock"), as the card's diff says it.</summary>
    public string? FieldLabel { get; init; }
    /// <summary>The record's name ("Adventurer GPS Watch"): its display field as read, else the card's name for it; null: none.</summary>
    public string? RecordName { get; init; }
}

internal sealed record QuestionAnswer(string Text, IReadOnlyList<QuestionFactView> Facts)
{
    /// <summary>The model's own words before the scrub (ADR 0023): only for an auditor or an admin; null for everyone else.</summary>
    public string? ModelText { get; init; }
}
internal sealed record QuestionTurn(Guid Id, int Seq, string AskedBy, string AskedByName, DateTimeOffset AskedAtUtc, string StatusAtAsk, string Text,
    QuestionAnswer? Answer, string AnswerState);
internal sealed record QuestionPage(IReadOnlyList<QuestionTurn> Items, string? Next);

internal static class QuestionStates
{
    public const string Answered = "answered", Answering = "answering", Failed = "failed", Interrupted = "interrupted", HiddenForYou = "hidden-for-you";

    /// <summary>After the question's time limit, this much more before a turn with no answer is taken for interrupted.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);
}

/// <summary>
/// What a question is about and who may read its answer (ADR 0023). The context is the asker's own view of the change, as data;
/// an answer is shown to another person only when their rights cover what it read - decided at read, by rights, not a deny-list.
/// </summary>
internal static class QuestionViews
{
    // Not HTML-escaped: the model reads the text as it is, and the agent can take out anything that looks like a block marker.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The change as the asker sees it (title, reason, the diff, status, approvals) and the steps of the run that proposed it -
    /// tool and entity only, never what they returned (read with the author's rights) - in a marked data block. The model never
    /// gets a sensitive value (ADR 0023, owner's decision): sensitive fields read *** as for an agent, whatever the asker may
    /// read, and the value safety net goes over all of it.
    /// </summary>
    public static async Task<(string Context, AnswerWords Words)> ContextAsync(IServiceProvider sp, Principal asker, ChangeSet cs, IReadOnlyCollection<string> secret, CancellationToken ct)
    {
        var shown = await PeopleView.ShowAsync(sp, asker, cs, readNow: false, ct);
        var model = sp.GetService<SemanticModel>();
        bool Sensitive(string entity, string field) => model?.Entity(entity)?.Fields.FirstOrDefault(f => f.Name == field)?.Sensitive == true;
        string? AsAgent(string entity, string field, string? value) => value is not null && Sensitive(entity, field) ? IVetoableQuery.Masked : value;
        var steps = new List<(string? Tool, string? Entity)>();
        if (cs.Author.ActingAgent is not null && sp.GetService<IAgentConversationStore>() is { } runs
            && await runs.FindByChangeSetAsync(cs.Id, ct) is { } runId && await runs.GetAsync(runId, ct) is { } run)
            steps.AddRange(AgentRunSteps.Of(run).Where(s => s.Kind == AgentRunStep.Call).Select(s => (s.Name, EntityOf(s.Arguments))));
        // The effects as the card says them ("Tell the other services about the new price"), never their keys - every field
        // reference as ***, the rest through the value safety net; one whose records the asker may not see keeps its words.
        var planned = (cs.AppliedDiff ?? cs.Diff).Effects;
        shown = shown with
        {
            Effects = shown.Effects.Select((e, i) => i < planned.Count && !e.Text.StartsWith('(') && planned[i].Kind == e.Kind
                ? e with { Text = PersonCard.Mask(EffectText.ForPeople(EffectText.ReplaceFields(planned[i].Description, _ => EffectText.Masked), cs.AppliedDiff ?? cs.Diff), secret) }
                : e).ToList(),
        };
        var data = new
        {
            title = shown.Title,
            reason = shown.Summary,
            action = shown.ActionLabel,
            status = ChangeSetStatusWords.Of(cs.Status, shown.CanApprove, shown.OutOfDate == true), // people's words (docs/glossary.md): "Waiting for others", never "Pending"
            requiredApprovals = shown.RequiredApprovals,
            approvals = shown.Approvals,
            decisions = shown.Decisions.Select(d => new { by = d.ApproverName, d.Decision, d.Reason }),
            // A row of an event log or outbox is what the card shows of it, "Will notify: ProductPriceChanged" (ADR 0021 §2):
            // its raw fields are plumbing, and a person asking about them gets plumbing back.
            changes = shown.Changes.Select(c => c.Notice is { } notice ? (object)new { entity = c.EntityLabel ?? c.Entity, notice } : new
            {
                entity = c.EntityLabel ?? c.Entity, c.Key, kind = c.Kind,
                fields = c.Fields.Select(f => new { field = f.Label, before = AsAgent(c.Entity, f.Field, f.Before), after = AsAgent(c.Entity, f.Field, f.After) }),
            }),
            hasChangesYouCannotSee = shown.HasChangesYouCannotSee,
            effects = shown.Effects.Select(e => e.Text),
            howTheAssistantGotHere = steps.Select(s => new { tool = s.Tool, entity = s.Entity }),
        };
        var sources = new PersonCard.Sources(sp.GetService<ActionRegistry>(), model, null);
        var words = AnswerWords.For(shown, sources, steps.Select(s => s.Tool).OfType<string>());
        return (PersonCard.MaskJson(JsonSerializer.Serialize(data, Web), secret), words); // the agent frames it in its data block
    }

    /// <summary>The turn for this viewer: their own in full; another's answer only when their rights cover what it read.</summary>
    public static async Task<QuestionTurn> TurnAsync(IServiceProvider sp, Principal viewer, Question q, IReadOnlyCollection<string> secret,
        PeopleNames names, CancellationToken ct, ChangeSet? cs = null)
    {
        var limits = sp.GetService<AgentChatOptions>()?.Questions ?? new AgentQuestionLimits();
        var now = (sp.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        string state;
        QuestionAnswer? answer = null;
        if (q.AnswerText is { } text)
        {
            state = q.AskedBy == viewer.Id || await CoversAsync(sp, viewer, q.Reads, ct) ? QuestionStates.Answered : QuestionStates.HiddenForYou;
            if (state == QuestionStates.Answered)
                answer = new QuestionAnswer(text, FactViews(sp.GetService<SemanticModel>(), q.Facts, cs))
                {
                    // Like the audit's unmasked detail: auditors and admins check what people read against what the model said.
                    ModelText = q.AnswerModelText is { } said && await MayReadModelTextAsync(sp, viewer, ct) ? said : null,
                };
        }
        else if (q.AnswerError is not null) state = QuestionStates.Failed;
        // From the stored row alone, so every instance says the same: still inside its time limit (and a margin) it is being
        // answered; after that nobody will answer it.
        else if (q.AskedAtUtc + limits.MaxDuration + QuestionStates.Margin > now) state = QuestionStates.Answering;
        else state = QuestionStates.Interrupted;
        return new QuestionTurn(q.Id, q.Seq, q.AskedBy, await names.OfAsync(Principal.Human(q.AskedBy), ct), q.AskedAtUtc, q.StatusAtAsk.ToString(),
            PersonCard.Mask(q.Text, secret), answer, state);
    }

    /// <summary>
    /// The facts in the card's words: entity and field labels as the diff gives them, and the record's name - the value of its
    /// display field when the answer read it (that fact is then the name, not a chip field), else the diff's name for it.
    /// </summary>
    internal static IReadOnlyList<QuestionFactView> FactViews(SemanticModel? model, IReadOnlyList<QuestionFact> facts, ChangeSet? cs)
    {
        var diff = cs is null ? [] : (cs.AppliedDiff ?? cs.Diff).Changes;
        string? DisplayField(string? entity) => entity is null ? null : model?.Entity(entity)?.DisplayField;
        string? NameOf(string? entity, string? key) =>
            facts.FirstOrDefault(f => f.Entity == entity && f.Key == key && f.Field is not null && f.Field == DisplayField(entity) && f.Value is { Length: > 0 } && f.Value != "***")?.Value
            ?? diff.FirstOrDefault(c => c.Entity == entity && c.Key == key)?.DisplayName;
        return facts.Select(f => new QuestionFactView(f.Tool, f.Entity, f.Key, f.Field, f.Value)
        {
            EntityLabel = f.Entity is null ? null : PersonCard.EntityLabel(f.Entity),
            FieldLabel = f.Field is null ? null : PersonCard.Label(f.Field),
            RecordName = NameOf(f.Entity, f.Key),
        }).ToList();
    }

    private static async Task<bool> MayReadModelTextAsync(IServiceProvider sp, Principal viewer, CancellationToken ct) =>
        await AuditEndpoints.IsAuditorAsync(sp, viewer, ct) || await AgentEndpoints.IsAdminAsync(sp, viewer, ct);

    /// <summary>Every entity the answer read, every sensitive field among its fields, every row it read: this viewer's too.</summary>
    internal static async Task<bool> CoversAsync(IServiceProvider sp, Principal viewer, IReadOnlyList<QuestionRead> reads, CancellationToken ct)
    {
        var auth = PackageAwareAuthorizer.Wrap(sp.GetRequiredService<IVetoableAuthorizer>(), sp.GetService<IPackageEntityMap>());
        var model = sp.GetService<SemanticModel>();
        var rows = sp.GetService<IRowScopeCheck>();
        foreach (var r in reads)
        {
            if (!await auth.CanReadAsync(viewer, r.Entity, ct)) return false;
            var sensitive = model?.Entity(r.Entity)?.Fields.Where(f => f.Sensitive).Select(f => f.Name).ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var f in r.Fields.Where(sensitive.Contains))
                if (!await auth.CanReadSensitiveAsync(viewer, r.Entity, f, ct)) return false;
            if (rows is not null)
                foreach (var key in r.Keys)
                    if (!await rows.CanSeeRowAsync(viewer, new RecordRef(r.Entity, key), ct)) return false;
        }
        return true;
    }

    private static string? EntityOf(string? arguments)
    {
        if (arguments is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(arguments);
            return doc.RootElement.TryGetProperty("entity", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
