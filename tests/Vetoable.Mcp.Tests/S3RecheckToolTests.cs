using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Server;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Mcp.Tests;

/// <summary>Cancels a token right after a ChangeSet is committed: "the run's time ended just after propose" (B7).</summary>
public sealed class S3rCancelAfterInsert(IChangeSetStore inner) : IChangeSetStore
{
    public CancellationTokenSource? Cancel { get; set; }
    public async Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) { await inner.InsertAsync(c, a, e, ct); Cancel?.Cancel(); }
    public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) =>
        inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
    public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
}

/// <summary>Allows everything but honours the token, like a real authorizer that calls a directory.</summary>
public sealed class S3rTokenAuthorizer : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(true); }
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(true); }
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(true); }
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(true); }
}

public class S3RecheckToolTests
{
    [Fact]
    public async Task The_revert_is_never_a_tool_even_when_a_profile_lists_it()
    {
        await using var shop = new Shop(extra: s => s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:undo"),
            configureVetoable: v => v.AddAgentProfile("agent:undo", [RevertAction.Name, "refunds.issue"], ["Order", "Refund"]));
        var listed = shop.Services.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();
        Assert.Contains("refunds_issue", listed);
        Assert.DoesNotContain("vetoable_revert", listed);
        Assert.DoesNotContain(shop.Services.GetRequiredService<VetoableToolset>().CreateTools(Principal.Agent("agent:undo")), t => t.Name == "vetoable_revert");
    }

    [Fact]
    public async Task A_proposal_whose_time_ends_right_after_the_commit_still_answers_with_its_id()
    {
        await using var shop = new Shop(extra: s =>
        {
            s.AddMcpServer().WithVetoableTools();
            s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(new S3rTokenAuthorizer()));
            s.Replace(ServiceDescriptor.Singleton<IChangeSetStore>(sp => new S3rCancelAfterInsert(new EfChangeSetStore<ShopDb>(sp.GetRequiredService<IServiceScopeFactory>()))));
        });
        using var cts = new CancellationTokenSource();
        ((S3rCancelAfterInsert)shop.Services.GetRequiredService<IChangeSetStore>()).Cancel = cts;
        var tool = shop.Services.GetRequiredService<VetoableToolset>().CreateTools().Single(t => t.Name == "refunds_issue");
        var args = new AIFunctionArguments(new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 5m, ["reason"] = "damaged" });
        object? result = null;
        var ex = await Record.ExceptionAsync(async () => result = await tool.InvokeAsync(args, cts.Token));
        Assert.True(ex is null, $"{ex?.GetType().Name}: {ex?.Message}");
        var json = JsonSerializer.SerializeToElement(result);
        Assert.True(json.TryGetProperty("changeSetId", out _) || json.TryGetProperty("ChangeSetId", out _), json.ToString());
    }
}
