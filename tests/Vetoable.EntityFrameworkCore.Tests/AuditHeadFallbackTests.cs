using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// The count of a chain's entries (ADR 0029 §9) on a provider Vetoable has no SQL of its own for: made through EF, and never read by
/// one writer and written over another's. The count is a concurrency token (no column, no schema step), so the writer that lost the
/// race writes nothing and fails; on SQLite, PostgreSQL and SQL Server the count is made in SQL and this path is not taken.
/// </summary>
public class AuditHeadFallbackTests
{
    private static async Task<T> With<T>(Shop shop, Func<ShopDb, Task<T>> work)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    private static Task<long> Entries(Shop shop, Guid chain) =>
        With(shop, db => db.Set<AuditHeadRow>().AsNoTracking().Where(h => h.ChainId == chain).Select(h => h.Entries).SingleAsync());

    /// <summary>The fallback as the store runs it: the head ends at one more entry, counted through EF.</summary>
    private static Task End(ShopDb db, Guid chain, long seq) => EfChangeSetStore<ShopDb>.EndHeadAtAsync(db, chain, seq, counted: false, default);

    [Fact]
    public async Task The_count_is_a_concurrency_token_and_nothing_else_about_the_table_changed()
    {
        await using var shop = new Shop();
        using var scope = shop.Services.CreateScope();
        var head = scope.ServiceProvider.GetRequiredService<ShopDb>().Model.FindEntityType(typeof(AuditHeadRow))!;
        Assert.True(head.FindProperty(nameof(AuditHeadRow.Entries))!.IsConcurrencyToken);
        Assert.Equal(["ChainId", "Entries", "LastSeq"], head.GetProperties().Select(p => p.GetColumnName()).Order()); // no new column
    }

    [Fact]
    public async Task One_after_another_the_fallback_counts_every_entry()
    {
        await using var shop = new Shop();
        var chain = Guid.NewGuid();
        await With(shop, async db => { db.Set<AuditHeadRow>().Add(new AuditHeadRow { ChainId = chain, Entries = 0, LastSeq = 0 }); return await db.SaveChangesAsync(); });
        for (var seq = 1; seq <= 5; seq++)
            await With(shop, async db => { await End(db, chain, seq); return await db.SaveChangesAsync(); });
        Assert.Equal(5, await Entries(shop, chain));
        Assert.Equal(5, await With(shop, db => db.Set<AuditHeadRow>().Where(h => h.ChainId == chain).Select(h => h.LastSeq).SingleAsync()));
    }

    [Fact]
    public async Task Two_writers_that_read_the_same_count_do_not_both_write_it()
    {
        await using var shop = new Shop();
        var chain = Guid.NewGuid();
        await With(shop, async db => { db.Set<AuditHeadRow>().Add(new AuditHeadRow { ChainId = chain, Entries = 10, LastSeq = 100 }); return await db.SaveChangesAsync(); });

        await using var first = shop.Services.CreateAsyncScope();
        await using var second = shop.Services.CreateAsyncScope();
        var (a, b) = (first.ServiceProvider.GetRequiredService<ShopDb>(), second.ServiceProvider.GetRequiredService<ShopDb>());
        await End(a, chain, 101); // both read 10 ...
        await End(b, chain, 102);
        await b.SaveChangesAsync(); // ... one writes 11 ...
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => a.SaveChangesAsync()); // ... and the other does not write 11 over it
        Assert.Equal(11, await Entries(shop, chain));

        // The loser's whole write is tried again, as after any lost race, and reads the count as it is now.
        await With(shop, async db => { await End(db, chain, 101); return await db.SaveChangesAsync(); });
        Assert.Equal(12, await Entries(shop, chain));
    }

    [Fact]
    public async Task A_context_that_read_the_head_earlier_counts_from_what_the_database_has_now()
    {
        await using var shop = new Shop();
        var chain = Guid.NewGuid();
        await With(shop, async db => { db.Set<AuditHeadRow>().Add(new AuditHeadRow { ChainId = chain, Entries = 10, LastSeq = 100 }); return await db.SaveChangesAsync(); });
        await using var scope = shop.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        Assert.Equal(10, (await db.Set<AuditHeadRow>().FindAsync(chain))!.Entries); // read, and kept by this context
        await With(shop, async other => { await End(other, chain, 101); return await other.SaveChangesAsync(); }); // someone else appends
        await End(db, chain, 102);
        await db.SaveChangesAsync(); // not refused for a count it read long ago, and not 11 again
        Assert.Equal(12, await Entries(shop, chain));
    }
}
