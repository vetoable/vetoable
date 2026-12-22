using System.Text.Json;

namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0004 §8, N7, X13-X15, F5, A4, V2: what an agent may see of the model, a diff, rows and a change. Hidden by default; a
/// secret key, a sensitive value, a reference to a row it cannot read and a person's free text never reach it.
/// </summary>
public class AgentViewTests
{
    private sealed class Reader(params string[] unreadable) : IVetoableAuthorizer
    {
        public HashSet<string> NoAction { get; } = new();
        public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(!unreadable.Contains(entity));
        public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(!NoAction.Contains(action));
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }

    private static SemanticField F(string name, bool key = false, bool sensitive = false) => new(name, SemanticType.String, null, true, key, key, sensitive);

    private static readonly SemanticModel Model = SemanticModelText.Create(
    [
        new("Order", null, false, [F("Id", key: true), F("Status"), F("Card", sensitive: true), F("CustomerId"), F("NoteId")],
            [new("Customer", "Customer", RelationshipKind.One, ["CustomerId"]), new("Note", "Note", RelationshipKind.One, ["NoteId"]),
             new("Lines", "Line", RelationshipKind.Many, ["OrderId"])]),
        new("Customer", null, false, [F("Email", key: true, sensitive: true), F("Name")], []), // a sensitive key
        new("Note", null, false, [F("Id", key: true), F("Text")], []),                          // readable only to some
        new("Tag", null, false, [F("Label")], []),                                              // no key field shown
        new("Line", null, false, [F("Id", key: true)], []),
    ],
    [new("orders.hold", null, ActionCategory.Ordinary, null, [], "s"), new("orders.drop", null, ActionCategory.Ordinary, null, [], "s")]);

    private static AgentView View(Reader? reader = null, bool showRejectReasons = false) =>
        new(Model, new PermissionGate(reader ?? new Reader("Note"), new AgentProfiles().Add("agent:x", ["orders.hold", "orders.drop"])),
            Principal.Human("sam").Via(Principal.Agent("agent:x")), showRejectReasons);

    [Fact]
    public async Task The_model_has_only_readable_entities_usable_actions_and_relationships_between_them()
    {
        var reader = new Reader("Note");
        reader.NoAction.Add("orders.drop");
        var view = View(reader);
        var model = await view.ModelAsync(default);
        Assert.Equal(["Customer", "Line", "Order", "Tag"], model.Entities.Select(e => e.Name));
        Assert.Equal(["Customer", "Lines"], model.Entity("Order")!.Relationships.Select(r => r.Name));
        Assert.Equal(["orders.hold"], model.Actions.Select(a => a.Name));
        Assert.Same(model, await view.ModelAsync(default));
        Assert.Equal("Unknown entity 'Note'.", (await Assert.ThrowsAsync<VetoableException>(() => view.EntityAsync("Note", default))).Message);
    }

    [Fact]
    public async Task A_key_is_secret_when_sensitive_not_shown_unknown_or_of_an_unreadable_row()
    {
        var view = View();
        Assert.False(view.KeyIsSecret("Order"));
        Assert.True(view.KeyIsSecret("Customer"));
        Assert.True(view.KeyIsSecret("Tag"));
        Assert.True(view.KeyIsSecret("Nothing"));
        Assert.False(view.KeyIsSecret("Note")); // not known to be unreadable until the model was asked for
        await view.ModelAsync(default);
        Assert.True(view.KeyIsSecret("Note"));
        Assert.False(view.KeyIsSecret("Order"));
    }

    [Fact]
    public async Task A_diff_shows_visible_fields_masks_secrets_and_only_says_that_more_changed()
    {
        var diff = new Diff(
        [
            new EntityChange("Order", "7", ChangeKind.Modified,
                [new("Status", "Open", "Held"), new("Card", "4111", "4222"), new("CustomerId", "a@x", "b@x"), new("NoteId", "1", "2"),
                 new("Secret", "a", "b"), new("Status2", null, "+1") { Ref = "Line" }]),
            new EntityChange("Customer", "a@x", ChangeKind.Modified, [new("Name", "A", "B")]),
            new EntityChange("Note", "1", ChangeKind.Modified, [new("Text", "x", "y")]),
        ],
        [new PlannedEffect("email", "To a@x: your order is held")]);
        var seen = await View().DiffAsync(diff, default);

        Assert.True(seen.HasChangesYouCannotSee);
        Assert.Equal(["email"], seen.EffectKinds);
        Assert.Equal([("Order", "7"), ("Customer", IVetoableQuery.Masked)], seen.Changes.Select(c => (c.Entity, c.Key)));
        Assert.Equal(
            [("Status", "Open", "Held"), ("Card", "***", "***"), ("CustomerId", "***", "***"), ("NoteId", "***", "***")],
            seen.Changes[0].Fields.Select(f => (f.Field, f.Before, f.After)));
        Assert.False((await View().DiffAsync(new Diff([diff.Changes[0]], []), default)).HasChangesYouCannotSee);

        var toHidden = new Diff([new EntityChange("Order", "7", ChangeKind.Modified, [new("Status", null, "+1") { Ref = "Note" }])], []);
        Assert.Equal(IVetoableQuery.Masked, (await View().DiffAsync(toHidden, default)).Changes[0].Fields[0].After);
    }

    [Fact]
    public async Task Rows_show_every_visible_field_and_mask_sensitive_ones_and_references_to_secret_keys()
    {
        var rows = await View().RowsAsync("Order", [new Dictionary<string, object?> { ["Id"] = 7, ["Status"] = "Open", ["Card"] = "4111", ["CustomerId"] = "a@x", ["Hidden"] = "h" }], default);
        Assert.Equal(new Dictionary<string, object?> { ["Id"] = 7, ["Status"] = "Open", ["Card"] = "***", ["CustomerId"] = "***", ["NoteId"] = "***" }, rows.Single());
    }

    private static QueryRequest Q(string entity, string? orderBy, params string[] filters) =>
        new(entity, filters.Select(f => new QueryFilter(f, "eq", JsonDocument.Parse("1").RootElement)).ToList(), orderBy);

    [Fact]
    public async Task A_query_may_filter_and_sort_only_by_visible_fields_that_reveal_nothing()
    {
        var view = View();
        Assert.Equal("Order", (await view.CheckQueryAsync(Q("Order", "status", "ID"), default)).Name);
        Assert.Equal("'Order' has no visible field 'Secret'.", (await Assert.ThrowsAsync<VetoableException>(() => view.CheckQueryAsync(Q("Order", null, "Secret"), default))).Message);
        Assert.Equal("'Order.Card' is sensitive: it cannot be used to filter or sort.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => view.CheckQueryAsync(Q("Order", "Card"), default))).Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => view.CheckQueryAsync(Q("Order", null, "CustomerId"), default));
        await Assert.ThrowsAsync<VetoableException>(() => view.CheckQueryAsync(Q("Note", null), default));
    }

    private static ChangeSet Cs(ChangeSetStatus status, string? reason, bool peopleOnly = false) => new()
    {
        Id = Guid.NewGuid(), Version = 3, Status = status, Author = Principal.Human("sam"), Initiator = InitiatorKind.Agent,
        Action = new ActionCall("orders.hold", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 2,
        CreatedAtUtc = DateTimeOffset.UnixEpoch, ExpiresAtUtc = DateTimeOffset.UnixEpoch, StatusReason = reason, ReasonForPeopleOnly = peopleOnly,
        Approvals = [new Approval("priya", Decision.Approve, DateTimeOffset.UnixEpoch, null)],
    };

    public static TheoryData<ChangeSetStatus, string?, bool, bool, string?> Reasons => new()
    {
        { ChangeSetStatus.Failed, "Order 7 is closed.", false, false, "Order 7 is closed." },
        { ChangeSetStatus.Failed, "trigger on dbo.Orders", true, false, AgentView.GenericError },
        { ChangeSetStatus.Stale, StatusReasons.DataChanged, false, false, StatusReasons.DataChanged },
        { ChangeSetStatus.Expired, StatusReasons.Expired, false, false, StatusReasons.Expired },
        { ChangeSetStatus.Rejected, "Sam's card is stolen", false, false, AgentView.RejectedByAPerson },
        { ChangeSetStatus.Rejected, "Not this week", false, true, "Not this week" },
        { ChangeSetStatus.Rejected, "x", true, true, AgentView.GenericError },
        { ChangeSetStatus.Applied, "In force again.", false, false, null },
        { ChangeSetStatus.Pending, "x", false, false, null },
    };

    [Theory, MemberData(nameof(Reasons))]
    public async Task A_change_reaches_the_agent_with_only_a_reason_written_for_it(ChangeSetStatus status, string? reason, bool peopleOnly, bool show, string? seen)
    {
        var agent = await View(showRejectReasons: show).ChangeSetAsync(Cs(status, reason, peopleOnly), default);
        Assert.Equal((status.ToString(), 2, 1, seen), (agent.Status, agent.RequiredApprovals, agent.Approvals, agent.Reason));
        Assert.Equal(status == ChangeSetStatus.Pending ? "Waiting for human approval. You cannot approve it." : null, agent.Note);
    }

    [Fact]
    public void Exact_texts_the_agent_reads()
    {
        Assert.Equal("The action failed. People can see the details in the log.", AgentView.GenericError);
        Assert.Equal("A person rejected it. Ask the user before proposing it again.", AgentView.RejectedByAPerson);
        Assert.Equal("Order 7 is closed.", AgentView.SafeError(new BusinessRuleException("Order 7 is closed.")));
        Assert.Equal(AgentView.GenericError, AgentView.SafeError(new InvalidOperationException("connection string secret=1")));
    }
}
