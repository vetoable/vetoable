namespace Vetoable.AspNetCore;

/// <summary>What a person may see of a ChangeSet and do with it (ADR 0010).</summary>
public static class PeopleView
{
    /// <summary>
    /// The one rule of who sees a suggestion at all: the author's subject, or someone who may approve it and sees every row it
    /// changes (ADR 0006: under a row scope an approval is not accepted from someone who cannot, so such a person has no
    /// business with the diff, the title or the reasons either). Lists, the card, the audit, the events stream, questions, the
    /// review record and the Blazor component all ask here.
    /// </summary>
    public static Task<bool> MaySeeAsync(IVetoableAuthorizer auth, Principal me, ChangeSet cs, CancellationToken ct, ChangeSetService service) =>
        service.MaySeeAsync(me, cs, ct); // the rule itself is the service's, shared with approve, reject, apply and take back; the service is not optional: a caller cannot skip the row scope


    private static bool IsAuthor(Principal me, ChangeSet cs) => ChangeSetService.IsAuthor(me, cs);

    public static Task<PersonChangeSet> ShowAsync(IVetoableAuthorizer auth, Principal me, ChangeSet cs, CancellationToken ct, ChangeSetService service) =>
        ShowAsync(auth, me, cs, ct, service, null, null, null, null, null, list: false);

    /// <summary>
    /// The change as this person sees it without reading rows now (a component in the app's own process): the field rule
    /// (<see cref="PersonFieldPolicy"/>, from <paramref name="model"/>) and the value safety net (<paramref name="sensitive"/>) still apply.
    /// </summary>
    public static Task<PersonChangeSet> ShowAsync(IVetoableAuthorizer auth, Principal me, ChangeSet cs, ChangeSetService service, SemanticModel? model,
        ISensitiveValues? sensitive, CancellationToken ct) =>
        ShowAsync(auth, me, cs, ct, service, new PersonCard.Sources(null, model, service.Options.Currency), null, null, null, sensitive, list: false);

    /// <summary>
    /// The change as this person sees it, with the card's words from the host's registrations (ADR 0016 §5). With
    /// <paramref name="readNow"/> (the change's own answer) a pending change also reads its rows now, those the person may see.
    /// </summary>
    public static async Task<PersonChangeSet> ShowAsync(IServiceProvider sp, Principal me, ChangeSet cs, bool readNow, CancellationToken ct)
    {
        var shown = await ShowCoreAsync(sp, me, cs, readNow, ct);
        if (cs.Status is ChangeSetStatus.Pending or ChangeSetStatus.Approved or ChangeSetStatus.Applied
            && (cs.AppliedDiff ?? cs.Diff).Effects.Any(e => e.Kind != "trigger") && Vetoable.Delivery.Off(sp))
            shown = shown with { DeliveryNote = Vetoable.Delivery.OffText };
        var names = new PeopleNames(sp);
        var asked = await QuestionCountsAsync(sp, cs, ct);
        var decisions = new List<DecisionView>();
        foreach (var d in shown.Decisions)
            decisions.Add(d with { ApproverName = await names.OfAsync(Principal.Human(d.ApproverId), ct), AskedQuestions = asked.GetValueOrDefault(d.ApproverId) });
        var gate = sp.GetService(typeof(Vetoable.Agent.QuestionGate)) as Vetoable.Agent.QuestionGate;
        var count = asked.Values.Sum();
        shown = shown with
        {
            AuthorName = await names.OfAsync(cs.Author.Subject, ct), Decisions = decisions, QuestionCount = count,
            // ADR 0023: a person of the staff (cards are for them), the feature mapped, waiting, under both limits.
            CanAsk = gate is { Mapped: true } && me.Kind == PrincipalKind.Human && me.Actor is null && cs.Status == ChangeSetStatus.Pending
                     && count < gate.Limits.MaxPerSuggestion && !gate.AtLimit(me.Id),
        };
        shown = await WithTwinsAsync(sp, me, cs, shown, ct);
        if (readNow) shown = shown with { ApproverNames = await ApproverNames.OfAsync(sp, cs, names, ct) };
        if (!readNow || cs.Author.ActingAgent is null) return shown;
        var runs = sp.GetService(typeof(Vetoable.Agent.IAgentConversationStore)) as Vetoable.Agent.IAgentConversationStore;
        var run = runs is not null && await runs.FindByChangeSetAsync(cs.Id, ct) is { } id ? await runs.GetAsync(id, ct) : null;
        if (run is null) return shown with { AgentWork = new AgentWork("mcp", null, null, [], [], false) }; // an agent whose run Vetoable does not hold
        // The run itself only for someone who may see it (its subject, or an operator); its origin, in names only, for anyone who sees the change.
        var steps = Vetoable.Agent.AgentRunSteps.Of(run);
        var auth = PackageAwareAuthorizer.Wrap((IVetoableAuthorizer)sp.GetService(typeof(IVetoableAuthorizer))!, (sp.GetService(typeof(IPackageEntityMap)) as IPackageEntityMap));
        var read = new List<string>();
        foreach (var entity in steps.Where(s => s.Kind == Vetoable.Agent.AgentRunStep.Call && s.Name is "describe_entity" or "query" or "get")
                     .Select(s => EntityOf(s.Arguments)).OfType<string>().Distinct(StringComparer.Ordinal))
            if (await auth.CanReadAsync(me, entity, ct)) read.Add(entity);
        var work = new AgentWork(run.Kind, run.CreatedAtUtc, steps.Count,
            steps.Where(s => s.Kind == Vetoable.Agent.AgentRunStep.Call).Select(s => s.Name!).Distinct(StringComparer.Ordinal).ToList(), read,
            steps.Any(s => s.Kind == Vetoable.Agent.AgentRunStep.Refused));
        var seesRun = AgentRunEndpoints.IsFor(run, me) || await AgentRunEndpoints.IsOperatorAsync(sp, me, ct);
        return shown with { RunId = seesRun ? run.Id : null, AgentWork = work };
    }

    private static async Task<IReadOnlyDictionary<string, int>> QuestionCountsAsync(IServiceProvider sp, ChangeSet cs, CancellationToken ct) =>
        sp.GetService(typeof(IQuestionStore)) is IQuestionStore questions ? (await questions.CountsAsync([cs.Id], ct))[cs.Id] : new Dictionary<string, int>();

    /// <summary>
    /// The pending changes of one request, read once for every card of a list: keyed by the request's services (every caller
    /// passes HttpContext.RequestServices), so it lives as long as the request.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IServiceProvider, Task<IReadOnlyList<ChangeSet>>> Pending = new();

    /// <summary>
    /// A pending change's twins - pending, the same author (person, kind and agent), the same diff fingerprint - that this
    /// person may see, with the warning (ADR 0020 §4). Read when the card is read, so a decided twin is gone at once.
    /// </summary>
    private static async Task<PersonChangeSet> WithTwinsAsync(IServiceProvider sp, Principal me, ChangeSet cs, PersonChangeSet shown, CancellationToken ct)
    {
        if (cs.Status != ChangeSetStatus.Pending || sp.GetService(typeof(IChangeSetStore)) is not IChangeSetStore store) return shown;
        var all = await Pending.GetValue(sp, _ => store.ListAsync([ChangeSetStatus.Pending], 1000, CancellationToken.None));
        var auth = (IVetoableAuthorizer)sp.GetService(typeof(IVetoableAuthorizer))!;
        var service = (ChangeSetService)sp.GetService(typeof(ChangeSetService))!;
        var twins = new List<SamePendingRef>();
        foreach (var t in all.Where(t => t.Id != cs.Id && t.Fingerprint == cs.Fingerprint && t.IsTrial == cs.IsTrial && SameAuthor(t.Author, cs.Author)).OrderBy(t => t.CreatedAtUtc))
            if (await MaySeeAsync(auth, me, t, ct, service)) twins.Add(new SamePendingRef(t.Id, t.CreatedAtUtc));
        return twins.Count == 0 ? shown : shown with { SamePending = twins, SamePendingText = TwinsText(twins, cs.Diff) };
    }

    private static bool SameAuthor(Principal a, Principal b) => a.Id == b.Id && a.Kind == b.Kind && a.Actor?.Id == b.Actor?.Id;

    /// <summary>
    /// "The same change is already waiting for a decision — card from 7 Dec." and what approving both does, by the rows it
    /// changes: new rows are made twice; an update or delete applies once and the other goes out of date (its "before" no
    /// longer matches); both kinds, part of it twice.
    /// </summary>
    internal static ServerText TwinsText(IReadOnlyList<SamePendingRef> twins, Diff diff)
    {
        var date = twins[0].CreatedAtUtc.UtcDateTime.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        var link = twins.Count == 1 ? $"card from {date}" : $"{twins.Count} cards, the oldest from {date}";
        var adds = diff.Changes.Any(c => c.Kind == ChangeKind.Added);
        var edits = diff.Changes.Any(c => c.Kind != ChangeKind.Added);
        var one = twins.Count == 1;
        var (kind, then) = (adds, edits) switch
        {
            (true, false) => ("inserts", one ? "Approving both applies it twice." : "Approving more than one applies it more than once."),
            (false, _) => ("updates", one ? "Only one of them can be applied; the other will go out of date." : "Only one of them can be applied; the others will go out of date."),
            _ => ("mixed", one ? "Approving both may apply part of it twice." : "Approving more than one may apply part of it more than once."),
        };
        return new ServerText("same-pending", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["count"] = twins.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), ["date"] = date, ["link"] = link, ["kind"] = kind,
        }, $"The same change is already waiting for a decision — {link}. {then}");
    }

    /// <summary>The entity a read tool was called with; nothing else of its arguments (keys, filters) ever leaves.</summary>
    private static string? EntityOf(string? arguments)
    {
        if (arguments is null) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(arguments);
            return doc.RootElement.TryGetProperty("entity", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// An effect in the sentence people read ("It already sent messages (tell the other services about the new price)"): the
    /// card's text for it, else a name made from its key ("eshop.publish-events" → "publish events"); never the key itself,
    /// which stays in the params and under More details.
    /// </summary>
    internal static string EffectWords(string kind, IReadOnlyList<PersonEffect> effects)
    {
        var words = effects.FirstOrDefault(e => e.Kind == kind)?.Text is { Length: > 0 } text && text != kind && !text.StartsWith('(')
            ? text
            : AnswerWords.EffectName(kind);
        return words.Length > 1 && char.IsUpper(words[0]) && char.IsLower(words[1]) ? char.ToLowerInvariant(words[0]) + words[1..] : words;
    }

    private static Task<PersonChangeSet> ShowCoreAsync(IServiceProvider sp, Principal me, ChangeSet cs, bool readNow, CancellationToken ct)
    {
        var service = (ChangeSetService)sp.GetService(typeof(ChangeSetService))!; // not optional: the buttons and the rows ask its rule
        var sources = new PersonCard.Sources(sp.GetService(typeof(ActionRegistry)) as ActionRegistry,
            sp.GetService(typeof(SemanticModel)) as SemanticModel, service.Options.Currency, sp.GetService(typeof(AgentProfiles)) as AgentProfiles,
            sp.GetService(typeof(Vetoable.EntityFrameworkCore.VolatileColumns)) as Vetoable.EntityFrameworkCore.VolatileColumns);
        sources = sources with { Packages = sp.GetService(typeof(IPackageEntityMap)) as IPackageEntityMap };
        // The rows of a package's own action's change are read by that action's right and the resource its call names (ADR 0026 point 19).
        return ShowAsync(PackageAwareAuthorizer.Wrap((IVetoableAuthorizer)sp.GetService(typeof(IVetoableAuthorizer))!, (sp.GetService(typeof(IPackageEntityMap)) as IPackageEntityMap), cs.Action), me, cs, ct, service, sources,
            sp.GetService(typeof(IChangeSetStore)) as IChangeSetStore,
            readNow ? sp.GetService(typeof(ICurrentValues)) as ICurrentValues : null, sp.GetService(typeof(IRowScopeCheck)) as IRowScopeCheck,
            sp.GetService(typeof(ISensitiveValues)) as ISensitiveValues, list: !readNow);
    }

    private static async Task<PersonChangeSet> ShowAsync(IVetoableAuthorizer auth, Principal me, ChangeSet cs, CancellationToken ct, ChangeSetService service,
        PersonCard.Sources? sources, IChangeSetStore? store, ICurrentValues? current, IRowScopeCheck? rows, ISensitiveValues? sensitive, bool list)
    {
        var diff = cs.AppliedDiff ?? cs.Diff;
        var readable = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var entity in diff.Changes.Select(c => c.Entity).Distinct())
            readable[entity] = await auth.CanReadAsync(me, entity, ct);
        var mayApprove = await service.MayApproveAsync(me, cs, ct);
        // The one rule of every decision (ADR 0006): a button is offered only for what the service would accept - the right AND every row.
        var mayDecide = mayApprove && await service.SeesItsRowsAsync(me, cs, ct); // the right was asked once, above
        // Rows outside the person's row scope read like entities they may not read: only counted (ADR 0006). Matters to the author,
        // whose scope may have moved since; anyone else who sees the change sees every row (MaySeeAsync).
        var rowHidden = new HashSet<EntityChange>(await service.HiddenRowsAsync(me, cs, ct));
        var hidden = readable.Values.Any(r => !r) || rowHidden.Count > 0;
        var author = IsAuthor(me, cs);
        var decided = cs.Approvals.Any(a => a.ApproverId == me.Id);
        var s = sources ?? new PersonCard.Sources(null, null, null);
        var fields = new PersonFieldPolicy(auth, me, s.Model); // the one rule for a field's value (ADR 0016 §15)
        var shownRows = diff.Changes.Where(c => readable[c.Entity] && !rowHidden.Contains(c)).ToList();

        // The data now (ADR 0016 §5): only on the change's own answer, only while it waits, only rows the person may see.
        bool? outOfDate = null;
        var now = new Dictionary<EntityChange, IReadOnlyDictionary<string, string?>?>();
        if (current is not null && cs.Status == ChangeSetStatus.Pending)
        {
            outOfDate = false;
            foreach (var c in shownRows.Where(c => c.Kind != ChangeKind.Added))
            {
                var record = new RecordRef(c.Entity, c.Key);
                if (rows is not null && !await rows.CanSeeRowAsync(me, record, ct)) continue;
                var values = await current.ReadAsync(record, ct);
                now[c] = values;
                if (values is null || c.Fields.Any(f => values.TryGetValue(f.Field, out var v) && PersonCard.Moved(f, v, PersonCard.IsStamp(c.Entity, f, s.Model)))) outOfDate = true; // moved, or deleted meanwhile
            }
        }
        // Free text people read never carries a sensitive value (ADR 0016 §14): masked on the change's own answer; a list,
        // which does not read the rows around each change, carries the effects' kinds and no summary, and reads them only to
        // mask a reason (the change's, or a person's typed with a decision).
        var reasons = cs.StatusReason is { Length: > 0 } || cs.Approvals.Any(a => a.Reason is { Length: > 0 });
        // The summary (the asker's reason) comes in lists too, masked like on the own answer (ADR 0016 §14).
        var summaryText = hidden ? null : PersonCard.Summary(cs, s);
        IReadOnlyCollection<string> secret = sensitive is not null && (!list || reasons || summaryText is not null) ? await sensitive.OfAsync(cs, ct) : [];
        string Mask(string text) => PersonCard.Mask(text, secret);
        var effects = new List<PersonEffect>();
        var reader = new PersonEffects(fields, me, diff, s.Model, current, rows);
        foreach (var e in diff.Effects) // the payload is for the handler only (ADR 0016 §13)
            effects.Add(new PersonEffect(e.Kind, hidden ? "(touches records you may not see)" : list ? e.Kind : await reader.TextAsync(e, secret, ct)));
        var original = cs.RevertOf is { } o && store is not null ? await store.GetAsync(o, ct) : null;
        // Take back: the right, and a way back - asked of the same planner a click would use (ADR 0016 §18).
        var canRevert = cs.Status == ChangeSetStatus.Applied && mayDecide;
        var blocked = !canRevert ? null : service.CannotTakeBack(cs);
        var sent = diff.Effects.Select(e => e.Kind).Where(k => k != "trigger").Distinct().ToList();
        var hiddenKeys = new HashSet<string>(StringComparer.Ordinal);
        var hiddenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in diff.Changes.Concat(original is null ? [] : (original.AppliedDiff ?? original.Diff).Changes).Select(c => c.Entity).Distinct())
        {
            if (!await fields.MayReadKeyAsync(entity, ct)) hiddenKeys.Add(entity);
            if (!await fields.MayReadNameAsync(entity, ct)) hiddenNames.Add(entity);
        }
        IReadOnlySet<EntityChange> originalHidden = original is null ? new HashSet<EntityChange>() : await service.HiddenRowsAsync(me, original, ct); // a take-back names the rows of the original
        var originalTitle = original is null ? null
            : PersonCard.Title(original, (original.AppliedDiff ?? original.Diff).Changes
                .Where(c => readable.GetValueOrDefault(c.Entity, true) && !originalHidden.Contains(c)).ToList(), s, null, hiddenKeys, hiddenNames);
        var changes = new List<PersonEntityChange>();
        foreach (var c in shownRows)
        {
            var shownRow = await fields.ShowAsync(PersonCard.Entity(c, s, now.GetValueOrDefault(c)), ct);
            // An event's payload (ADR 0021 §2): *** when its field is not for this person, else through the value safety net.
            if (shownRow.Payload is { } payload)
            {
                var field = c.Fields.First(f => f.After == payload).Field;
                shownRow = shownRow with { Payload = shownRow.Fields.Any(f => f.Field == field && f.Type == "masked") ? "***" : Mask(payload) };
            }
            changes.Add(shownRow);
        }
        var card = new PersonChangeSet(
            cs.Id, cs.Action.ActionName, cs.Status.ToString(), cs.Author.AuditId, cs.Initiator.ToString(), cs.RequiredApprovals, cs.ApproveCount,
            cs.Approvals.Select(a => new DecisionView(a.ApproverId, a.Decision.ToString(), a.AtUtc, a.Reason is null ? null : Mask(a.Reason)) { SelfApprovalInDevelopment = a.SelfApprovalInDevelopment }).ToList(),
            cs.StatusReason is null ? null : Mask(cs.StatusReason),
            changes,
            hidden,
            // Effects are written from the rows: someone who may not read every row sees only their kinds (like agents, E14).
            effects,
            cs.RevertOf, cs.CreatedAtUtc, cs.ExpiresAtUtc,
            CanApprove: cs.Status == ChangeSetStatus.Pending && mayDecide && !author && !decided && readable.Values.All(r => r), // row scope too (sprint 3 retro S3-9)
            CanWithdraw: cs.Status == ChangeSetStatus.Pending && author,
            CanApply: cs.Status == ChangeSetStatus.Approved && mayApprove && TrialRule.MayApply(cs) && await service.CannotApplyAsync(me, cs, ct) is null, // ADR 0029 §8
            CanRevert: canRevert,
            cs.Version)
        {
            ActionLabel = PersonCard.ActionLabel(cs.Action.ActionName, s),
            AuthorName = cs.Author.Subject.Id,
            AuthorAgent = cs.Author.ActingAgent is { } agent ? AuditNames.AgentName(s.Agents, agent.Id) : null, // its display name (ADR 0016 §18)
            AuthorAgentId = cs.Author.ActingAgent?.Id,
            Title = Mask(PersonCard.Title(cs, shownRows, s, originalTitle, hiddenKeys, hiddenNames)),
            Summary = summaryText is null ? null : Mask(summaryText),
            WhyYou = PersonCard.WhyYou(cs, s.Registry),
            OutOfDate = outOfDate,
            CanTakeBack = canRevert && blocked is null,
            IsTrial = cs.IsTrial,
            Instructions = cs.Origin.Instructions.Select(i => new InstructionRefView(i.Source, i.Id, i.Version)).ToList(),
            TrialNote = cs.IsTrial ? new ServerText("trial-no-apply", new Dictionary<string, string>(), TrialRule.NoApplyText) : null,
            // ADR 0021 §4: what moved is written for this person from the data kept on the change; other reasons through the safety net.
            StatusReason = StatusReasons.Of(cs) is { } system
                ? new ServerText(system.Code, new Dictionary<string, string>(), system.Code == "data-changed" && cs.Moved is { } moved
                    ? await StaleWords.ForAsync(moved, fields, Mask, s.Volatile, ct, cs.Diff)
                    : Mask(system.Text))
                : null,
            NoTakeBack = canRevert && blocked is not null
                ? new ServerText(blocked, new Dictionary<string, string>(StringComparer.Ordinal) { ["kinds"] = string.Join(", ", sent) },
                    TakeBackCodes.Text(blocked, sent.Contains("email") ? sent : sent.Select(k => EffectWords(k, effects))))
                : null,
        };
        // "Approving applies it now" (ADR 0022): this approval is the last one needed and the service applies on it.
        return card with { AppliesOnApprove = card.CanApprove && cs.ApproveCount + 1 >= cs.RequiredApprovals && service.Options.AutoApplyOnFinalApproval && TrialRule.MayApply(cs) };
    }
}
