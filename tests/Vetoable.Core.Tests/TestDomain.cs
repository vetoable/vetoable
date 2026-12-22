using System.Text.Json;

namespace Vetoable.Core.Tests;

/// <summary>
/// A tiny order-to-cash "database" with a refund action. Dry-run computes the diff without mutating (R6);
/// apply recomputes under a lock and mutates only after the ChangeSet was recorded (R3, R4).
/// </summary>
public sealed class TestDomain : IDryRunner, IApplier, IActionCatalog
{
    public const string RefundAction = "refunds.issue";        // Money: 2 approvals by policy
    public const string SmallRefundAction = "refunds.small";   // Ordinary: 1 approval
    private readonly SemaphoreSlim _tx = new(1, 1);
    private readonly Dictionary<int, Order> _orders = new();
    public string RefundSignature { get; set; } = "sig-v1";
    public int AppliedMutations { get; private set; }

    /// <summary>Apply attempts that fail with a transient error (a deadlock) before one succeeds.</summary>
    public int TransientFailuresLeft { get; set; }

    /// <summary>How many times the action's "method" was run at apply, whatever became of the run (ADR 0032).</summary>
    public int ApplyRuns;

    /// <summary>Runs inside the method at apply: a pause or a gate of the test.</summary>
    public Func<int, CancellationToken, Task> InsideApply { get; set; } = (_, _) => Task.CompletedTask;

    public sealed record Order(int Id, string Status, decimal Paid, decimal Refunded);

    public TestDomain(int orders = 5)
    {
        for (var i = 1; i <= orders; i++) _orders[i] = new Order(i, "Delivered", 100m, 0m);
    }

    public Order Get(int id) { lock (_orders) return _orders[id]; }

    /// <summary>A change made outside Vetoable (e.g. a clerk in the old UI) — used to provoke Stale.</summary>
    public void TouchDirectly(int id, decimal refunded) { lock (_orders) _orders[id] = _orders[id] with { Refunded = refunded }; }

    /// <summary>Extra approvals declared in code for refunds.small (like [RequiresApproval(n)]).</summary>
    public int? SmallRefundRequiredApprovals { get; set; }

    /// <summary>The category only picks which action to call; the catalog decides the real category.</summary>
    public ActionCall Refund(int orderId, decimal amount, ActionCategory category = ActionCategory.Money) =>
        new(category == ActionCategory.Money ? RefundAction : SmallRefundAction, RefundSignature, JsonSerializer.Serialize(new { orderId, amount }), category);

    public ActionDefinition? Find(string actionName) => actionName switch
    {
        RefundAction => new(RefundAction, RefundSignature, ActionCategory.Money),
        SmallRefundAction => new(SmallRefundAction, RefundSignature, ActionCategory.Ordinary, SmallRefundRequiredApprovals),
        _ => null,
    };

    public Task<Diff> DryRunAsync(ActionCall action, Principal actingAs, CancellationToken ct)
    {
        lock (_orders) return Task.FromResult(Compute(action));
    }

    public async Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct)
    {
        await InsideApply(Interlocked.Increment(ref ApplyRuns), ct);
        if (TransientFailuresLeft > 0) { TransientFailuresLeft--; throw new TimeoutException("deadlock victim"); }
        await _tx.WaitAsync(ct); // stands in for the DB transaction
        try
        {
            Diff diff;
            lock (_orders) diff = Compute(action);
            if (DiffFingerprint.Compute(diff) != expectedFingerprint) return ApplyOutcome.FingerprintMismatch;
            if (!await recordAppliedInSameTransaction(diff, ct)) return ApplyOutcome.Conflict; // rollback: nothing mutated
            lock (_orders)
            {
                var (orderId, amount) = Args(action);
                var o = _orders[orderId];
                _orders[orderId] = o with { Status = "Refunded", Refunded = o.Refunded + amount };
                AppliedMutations++;
            }
            return ApplyOutcome.Applied;
        }
        finally { _tx.Release(); }
    }

    private Diff Compute(ActionCall action)
    {
        var (orderId, amount) = Args(action);
        var o = _orders[orderId];
        if (amount <= 0 || o.Refunded + amount > o.Paid)
            throw new InvalidOperationException($"Refund {amount} exceeds what was paid for order {orderId}.");
        return new Diff(
            [new EntityChange("Order", orderId.ToString(), ChangeKind.Modified,
            [
                new FieldChange("Status", o.Status, "Refunded"),
                new FieldChange("Refunded", o.Refunded.ToString("0.00"), (o.Refunded + amount).ToString("0.00")),
            ])],
            [new PlannedEffect("email", $"Refund confirmation for order {orderId}")]);
    }

    private static (int orderId, decimal amount) Args(ActionCall a)
    {
        using var doc = JsonDocument.Parse(a.ArgumentsJson);
        return (doc.RootElement.GetProperty("orderId").GetInt32(), doc.RootElement.GetProperty("amount").GetDecimal());
    }
}

public sealed class TestAuthorizer : IVetoableAuthorizer
{
    public HashSet<string> Revoked { get; } = new();
    public HashSet<string> Hidden { get; } = new();
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(!Hidden.Contains($"{p.Id}:{entity}"));
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(!Revoked.Contains(p.Id));
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(!Revoked.Contains(p.Id));
}

public sealed class TestClock : IVetoableClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
}

public sealed class Harness
{
    public TestDomain Domain { get; } = new();
    public InMemoryChangeSetStore Store { get; }
    public TestAuthorizer Auth { get; } = new();
    public TestClock Clock { get; } = new();
    public AgentProfiles Profiles { get; } = new AgentProfiles().Add(Agent.Id, [TestDomain.RefundAction, TestDomain.SmallRefundAction]);
    public ChangeSetService Service { get; }

    public static readonly Principal Agent = Principal.Agent("agent:refunds");
    public static readonly Principal Jordan = Principal.Human("jordan");
    public static readonly Principal Priya = Principal.Human("priya");
    public static readonly Principal Marcus = Principal.Human("marcus");

    public Harness(bool autoApply = true, TimeSpan? writeDelay = null, IRevertPlanner? revertPlanner = null)
    {
        Store = new InMemoryChangeSetStore(writeDelay);
        Service = new ChangeSetService(Store, Domain, Domain, new DefaultApprovalPolicy(), Auth, Domain, Clock,
            new VetoableOptions { AutoApplyOnFinalApproval = autoApply }, Profiles, revertPlanner: revertPlanner);
    }
}
