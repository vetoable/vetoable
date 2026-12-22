using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0022: a list masks each change's summary with the sensitive values around it; when the model puts no sensitive field in
/// reach of its rows, that costs no query at all - 50 rows of a list, 0 reads.
/// </summary>
public class SensitiveReachTests
{
    private sealed class Reads : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Count);
            return base.ReaderExecutingAsync(command, eventData, result, ct);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref Count);
            return base.ReaderExecuting(command, eventData, result);
        }
    }

    private static ChangeSet Change(params EntityChange[] rows)
    {
        var at = DateTimeOffset.UtcNow;
        return new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("sam"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("x", "s", "{}"), Diff = new Diff(rows, []), Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(1),
        };
    }

    [Fact]
    public async Task Fifty_changes_with_nothing_sensitive_in_reach_read_nothing()
    {
        var reads = new Reads();
        await using var shop = new Shop(interceptor: reads);
        var sensitive = shop.Services.GetRequiredService<ISensitiveValues>();
        reads.Count = 0;
        for (var i = 0; i < 50; i++)
            Assert.Empty(await sensitive.OfAsync(Change(new EntityChange("TaxRate", "1", ChangeKind.Modified, [new FieldChange("Rate", "0.1", "0.2")])), default));
        Assert.Equal(0, reads.Count);
    }

    [Fact]
    public async Task A_row_with_a_sensitive_field_in_reach_is_still_read()
    {
        var reads = new Reads();
        await using var shop = new Shop(interceptor: reads);
        var sensitive = shop.Services.GetRequiredService<ISensitiveValues>();
        const string customer = "Sam"; // order 1048's, a sensitive field
        int refund;
        using (var scope = shop.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            var r = new Refund { OrderId = 1048, Amount = 1m, Reason = "seed" };
            db.Refunds.Add(r);
            await db.SaveChangesAsync();
            refund = r.Id;
        }
        reads.Count = 0;
        // An existing Refund has nothing sensitive itself; its Order, one step away, does.
        Assert.Contains(customer, await sensitive.OfAsync(Change(new EntityChange("Refund", refund.ToString(System.Globalization.CultureInfo.InvariantCulture), ChangeKind.Modified, [new FieldChange("Reason", "seed", "x")])), default));
        Assert.Contains(customer, await sensitive.OfAsync(Change(new EntityChange("Order", "1048", ChangeKind.Modified, [new FieldChange("Status", "a", "b")])), default));
        // An added Refund: the Order its OrderId names.
        Assert.Contains(customer, await sensitive.OfAsync(Change(new EntityChange("Refund", "+1", ChangeKind.Added, [new FieldChange("OrderId", null, "1048")])), default));
        Assert.True(reads.Count > 0);
    }
}
