using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>An audited entity as the Clean Architecture template and ABP have them (ADR 0028): time, user and a version the app stamps on every save.</summary>
public sealed class Ledger
{
    public Ledger() { CreatedAt = DateTimeOffset.UtcNow; } // a constructor that takes the clock, as eShopOnWeb's Order does
    public int Id { get; set; }
    public string Title { get; set; } = "";
    [Stamped(StampKind.Time)] public DateTimeOffset CreatedAt { get; set; }
    [Stamped(StampKind.Time)] public DateTimeOffset? LastModified { get; set; }
    [Stamped(StampKind.Person)] public string? LastModifiedBy { get; set; }
    /// <summary>Declared stamped on purpose, with no deleted flag: "deleted" means this is set, so the change from empty to set must show.</summary>
    [Stamped(StampKind.Time)] public DateTimeOffset? DeletedAt { get; set; }
    /// <summary>What a host must NOT declare stamped (it carries state), declared here to show that even then the row is in the approval.</summary>
    [Stamped(StampKind.Time)] public DateTimeOffset? ExpiresAt { get; set; }
    [Stamped(StampKind.Token)] public Guid Version { get; set; } = Guid.NewGuid();
}

/// <summary>A soft delete with its own flag: the flag is an ordinary, approved field; the time and the person of the deletion may be stamped.</summary>
public sealed class Contact
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsDeleted { get; set; }
    [Stamped(StampKind.Time)] public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>The app's own SaveChanges interceptor: the current user is set by the test (the HTTP user: the asker, then the approver).</summary>
public sealed class AuditStamps : SaveChangesInterceptor
{
    public string? User { get; set; }

    /// <summary>"mallory" and a date in two days: an action smuggling values into the stamped fields.</summary>
    public bool Smuggle { get; set; }

    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> r) { Stamp(e.Context!); return r; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> r, CancellationToken ct = default)
    {
        Stamp(e.Context!);
        return ValueTask.FromResult(r);
    }

    private void Stamp(DbContext db)
    {
        foreach (var x in db.ChangeTracker.Entries<Ledger>().Where(x => x.State is EntityState.Added or EntityState.Modified))
        {
            x.Entity.LastModified = Smuggle ? DateTimeOffset.UtcNow.AddDays(2) : DateTimeOffset.UtcNow;
            x.Entity.LastModifiedBy = Smuggle ? "mallory" : User;
            x.Entity.Version = Guid.NewGuid();
        }
    }
}

public sealed class LedgerService(ShopDb db, IVetoableValues values, VetoableExecutionContext run)
{
    [AgentAction("ledgers.open")]
    public async Task Open(int id, string title, CancellationToken ct = default)
    {
        db.Add(new Ledger { Id = id, Title = title });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("ledgers.rename")]
    public async Task Rename(int id, string title, CancellationToken ct = default)
    {
        (await db.Set<Ledger>().SingleAsync(l => l.Id == id, ct)).Title = title;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Renames one ledger and, as an aggregate's code often does, stamps another: that row's only change is a stamped field.</summary>
    [AgentAction("ledgers.rename_and_touch_other")]
    public async Task RenameAndTouchOther(int id, string title, int otherId, CancellationToken ct = default)
    {
        (await db.Set<Ledger>().SingleAsync(l => l.Id == id, ct)).Title = title;
        (await db.Set<Ledger>().SingleAsync(l => l.Id == otherId, ct)).LastModified = values.UtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The recipe without an interceptor: the time from the tape and the person from VetoableExecutionContext.ActingAs.</summary>
    [AgentAction("ledgers.touch")]
    public async Task Touch(int id, CancellationToken ct = default)
    {
        var l = await db.Set<Ledger>().SingleAsync(x => x.Id == id, ct);
        l.LastModified = values.UtcNow();
        l.LastModifiedBy = run.ActingAs?.Subject.Id;
        l.Title += "!";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("ledgers.rename_and_extend_other")]
    public async Task RenameAndExtendOther(int id, string title, int otherId, CancellationToken ct = default)
    {
        (await db.Set<Ledger>().SingleAsync(l => l.Id == id, ct)).Title = title;
        (await db.Set<Ledger>().SingleAsync(l => l.Id == otherId, ct)).ExpiresAt = values.UtcNow(); // set to set: a state change, in a stamped field
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("ledgers.rename_and_delete_other")]
    public async Task RenameAndDeleteOther(int id, string title, int otherId, CancellationToken ct = default)
    {
        (await db.Set<Ledger>().SingleAsync(l => l.Id == id, ct)).Title = title;
        (await db.Set<Ledger>().SingleAsync(l => l.Id == otherId, ct)).DeletedAt = values.UtcNow(); // "deleted" is this being set
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("ledgers.rename_and_restore_other")]
    public async Task RenameAndRestoreOther(int id, string title, int otherId, CancellationToken ct = default)
    {
        (await db.Set<Ledger>().SingleAsync(l => l.Id == id, ct)).Title = title;
        (await db.Set<Ledger>().SingleAsync(l => l.Id == otherId, ct)).DeletedAt = null;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("contacts.delete")]
    public async Task DeleteContact(int id, CancellationToken ct = default)
    {
        var c = await db.Set<Contact>().SingleAsync(x => x.Id == id, ct);
        c.IsDeleted = true;
        c.DeletedAt = values.UtcNow();
        await db.SaveChangesAsync(ct);
    }
}
