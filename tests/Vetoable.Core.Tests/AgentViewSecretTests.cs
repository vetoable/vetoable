namespace Vetoable.Core.Tests;

/// <summary>ADR 0004 §8 in AgentView: final review X13, X14/X15, F5, E14, F7/E10 as regression tests.</summary>
public class AgentViewSecretTests
{
    private sealed class All : IVetoableAuthorizer
    {
        public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(entity != "Patient");
        public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }

    private static AgentView View()
    {
        var contact = new SemanticEntity("Contact", null, false,
            [new SemanticField("Phone", SemanticType.String, null, true, IsKey: true, ReadOnly: true, Sensitive: true),
             new SemanticField("Name", SemanticType.String, null, true, false, false, false)], []);
        // Visit.PatientId points at Patient (unreadable) with no navigation: the builder now emits it as a relationship.
        var visit = new SemanticEntity("Visit", null, false,
            [new SemanticField("Id", SemanticType.Integer, null, true, true, true, false),
             new SemanticField("PatientId", SemanticType.Integer, null, true, false, false, false)],
            [new SemanticRelationship("PatientId", "Patient", RelationshipKind.One, ["PatientId"])]);
        var patient = new SemanticEntity("Patient", null, false, [new SemanticField("Id", SemanticType.Integer, null, true, true, true, false)], []);
        var model = SemanticModelText.Create([contact, visit, patient], []);
        return new AgentView(model, new PermissionGate(new All(), new AgentProfiles().Add("agent:x", [])), Principal.Human("jordan").Via(Principal.Agent("agent:x")));
    }

    [Fact]
    public async Task Secret_key_is_masked_whatever_it_looks_like_X13()
    {
        var diff = new Diff([new EntityChange("Contact", "+380671234567", ChangeKind.Modified, [new FieldChange("Name", "a", "b")])], []);
        Assert.Equal(IVetoableQuery.Masked, (await View().DiffAsync(diff, default)).Changes.Single().Key);
    }

    [Fact]
    public async Task Only_that_there_are_hidden_changes_never_how_many_F5()
    {
        var diff = new Diff([
            new EntityChange("Patient", "1", ChangeKind.Modified, [new FieldChange("Id", "1", "1")]),
            new EntityChange("Patient", "2", ChangeKind.Modified, [new FieldChange("Id", "2", "2")])], []);
        Assert.True((await View().DiffAsync(diff, default)).HasChangesYouCannotSee);
    }

    [Fact]
    public async Task Foreign_key_to_an_unreadable_entity_is_masked_and_not_filterable_X14_X15()
    {
        var view = View();
        var rows = await view.RowsAsync("Visit", [new Dictionary<string, object?> { ["Id"] = 1, ["PatientId"] = 42 }], default);
        Assert.Equal(IVetoableQuery.Masked, rows.Single()["PatientId"]);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => view.CheckQueryAsync(
            new QueryRequest("Visit", [new QueryFilter("PatientId", "eq", System.Text.Json.JsonDocument.Parse("42").RootElement)]), default));
    }

    [Fact]
    public async Task Reference_to_a_new_row_the_agent_cannot_see_is_masked_E14()
    {
        var diff = new Diff([new EntityChange("Visit", "+2", ChangeKind.Added, [new FieldChange("Name", null, "+1") { Ref = "Patient" }])], []);
        var visit = new Diff([new EntityChange("Contact", "x", ChangeKind.Modified, [new FieldChange("Name", null, "+1") { Ref = "Patient" }])], []);
        Assert.All((await View().DiffAsync(visit, default)).Changes.Single().Fields, f => Assert.Equal(IVetoableQuery.Masked, f.After));
    }

    [Fact]
    public void Refusals_that_describe_the_database_reach_agents_as_one_generic_text_F7_E10()
    {
        Assert.Equal(AgentView.GenericError, AgentView.SafeError(new VetoablePeopleOnlyException("orders.hold changed 2 rows of OrderAudit")));
        Assert.Equal("Order 1049 was not found.", AgentView.SafeError(new VetoableException("Order 1049 was not found.")));
    }

    [Fact]
    public async Task Approver_must_read_every_changed_entity_E11()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Auth.Hidden.Add("priya:Order");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(cs.Id, Harness.Priya));
        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApproveAsync(cs.Id, Harness.Jordan)).Status);
    }
}
