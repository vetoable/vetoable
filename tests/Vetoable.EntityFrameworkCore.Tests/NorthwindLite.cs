using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Ignored: [Describe] wins over XML docs.</summary>
[Describe("A customer's order; refunds reduce what was paid")]
public sealed class Order
{
    public int Id { get; set; }
    [Sensitive, Describe("Customer full name"), DirectEdit]
    public string Customer { get; set; } = "";
    [DirectEdit]
    public string Status { get; set; } = "Delivered";
    [DirectEdit]
    public string Region { get; set; } = "ON";
    [Money]
    public decimal Paid { get; set; }
    [Describe("Total refunded so far, never more than Paid"), Money]
    public decimal Refunded { get; set; }
    [AgentHidden]
    public string? InternalNote { get; set; }
    public List<Refund> Refunds { get; set; } = new();
    public List<Label> Labels { get; set; } = new();
}

/// <summary>A label many orders carry (many-to-many: the join table has no class of its own).</summary>
public sealed class Label
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Order> Orders { get; set; } = new();
}

/// <summary>Money returned to a customer for an <see cref="Order"/>.</summary>
public sealed class Refund
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    [Money]
    public decimal Amount { get; set; }
    [MaxLength(200)]
    public string Reason { get; set; } = "";
    public Order? Order { get; set; }
}

[AgentReadOnly, Describe("Tax rates by region")]
public sealed class TaxRate
{
    public int Id { get; set; }
    /// <summary>
    /// Province code,
    /// e.g. ON.
    /// </summary>
    public string Region { get; set; } = "";
    public decimal Rate { get; set; }
}

// ---- ADR 0002 test domain: generated Guid keys, time, natural keys, blobs, bulk operations ----
public sealed class Shipment
{
    public Guid Id { get; set; }
    public int OrderId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<ShipmentLine> Lines { get; set; } = new();
}

public sealed class ShipmentLine
{
    public Guid Id { get; set; }
    public Guid ShipmentId { get; set; }
    public string Sku { get; set; } = "";
}

public sealed class UserRole
{
    public string UserId { get; set; } = "";
    public string Role { get; set; } = "";
}

public sealed class Attachment
{
    public int Id { get; set; }
    public decimal? Price { get; set; }
    public byte[] Data { get; set; } = [];
    public List<string> Tags { get; set; } = new();
}

public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<TaxRate> TaxRates => Set<TaxRate>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Parcel> Parcels => Set<Parcel>();
    public DbSet<Courier> Couriers => Set<Courier>();
    public DbSet<Ledger> Ledgers => Set<Ledger>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Label> Labels => Set<Label>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Order>().Property(o => o.Id).ValueGeneratedNever(); // seeded with known ids on every provider
        b.Entity<Order>().ToTable(t => t.HasTrigger("audit")); // SQL Server: EF must not use OUTPUT on a table that may have a trigger
        b.Entity<TaxRate>().Property(t => t.Id).ValueGeneratedNever();
        b.Entity<Order>().Property(o => o.Paid).HasConversion<double>();
        b.Entity<Order>().Property(o => o.Refunded).HasConversion<double>();
        b.Entity<Refund>().Property(r => r.Amount).HasConversion<double>();
        b.Entity<TaxRate>().Property(r => r.Rate).HasConversion<double>();
        b.Entity<UserRole>().HasKey(r => new { r.UserId, r.Role });
        b.Entity<Attachment>().Property(a => a.Id).ValueGeneratedNever();
        b.Entity<Attachment>().Property(a => a.Price).HasPrecision(18, 2);
        b.Entity<Parcel>().Property(p => p.Id).ValueGeneratedNever();
        b.Entity<Parcel>().OwnsOne(p => p.Dest);
        b.Entity<Parcel>().OwnsOne(p => p.Pickup);
        b.Entity<Parcel>().OwnsOne(p => p.Sender, s => s.ToTable("ParcelSenders"));
        b.Entity<Courier>().OwnsOne(c => c.Home);
        b.Entity<Ledger>().Property(l => l.Id).ValueGeneratedNever();
        b.Entity<Contact>().Property(l => l.Id).ValueGeneratedNever();
        b.Entity<Label>().Property(l => l.Id).ValueGeneratedNever();
        b.Entity<Ledger>().Property(l => l.Version).IsConcurrencyToken();
        // A join table with a key of its own and a payload (the visibility grid, ADR 0006): its foreign keys are in neither its key nor a
        // change to the note, and one of them can be pointed at another order without the row changing its key.
        b.SharedTypeEntity<Dictionary<string, object>>("OrderPin", j =>
        {
            j.IndexerProperty<int>("Id").ValueGeneratedNever();
            j.IndexerProperty<int>("OrderId");
            j.IndexerProperty<int>("LabelId");
            j.IndexerProperty<string>("Note");
            j.HasKey("Id");
            j.HasOne<Order>().WithMany().HasForeignKey("OrderId");
            j.HasOne<Label>().WithMany().HasForeignKey("LabelId");
        });
        // A tenant the class does not show, as multi-tenant frameworks add one (the visibility grid): a scope over it cannot be run in memory.
        b.Entity<Shipment>().Property<string>("Tenant");
        // A table without a class of its own and without foreign keys (the visibility grid): nothing to judge its rows by but a scope
        // declared for it by name.
        b.SharedTypeEntity<Dictionary<string, object>>("Memo", j =>
        {
            j.IndexerProperty<int>("Id").ValueGeneratedNever();
            j.IndexerProperty<string>("Tenant");
            j.IndexerProperty<string>("Text");
            j.HasKey("Id");
        });
        b.AddVetoable();
    }
}

/// <summary>The app's own business logic: validation, data changes and an email through the outbox.</summary>
public sealed class OrderService(ShopDb db, IVetoableOutbox outbox)
{
    /// <param name="reason">Why the customer gets money back; shown to approvers.</param>
    [AgentAction("refunds.issue", Description = "Refund a customer for an order", Label = "Refund", Category = ActionCategory.Money)]
    [RequiresApproval(2)]
    public async Task IssueRefund(int orderId, [Describe("Amount to refund"), Money] decimal amount, string reason, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        if (amount <= 0 || order.Refunded + amount > order.Paid)
            throw new BusinessRuleException($"Refund {amount} exceeds what was paid for order {orderId}.");

        order.Refunded += amount;
        order.Status = order.Refunded == order.Paid ? "Refunded" : "PartiallyRefunded";
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = amount, Reason = reason });
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("email", $"Refund {amount} for order {orderId} to {order.Customer}");
    }
}

/// <summary>Actions used to prove what an agent must never see.</summary>
public sealed class HoldService(ShopDb db)
{
    /// <summary>Puts an order on hold. Also writes an internal note the agent must not see.</summary>
    [AgentAction("orders.hold", Description = "Put an order on hold")]
    public async Task Hold(int orderId, string note, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        order.Status = "OnHold";
        order.InternalNote = note;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("orders.broken", Description = "Fails with an internal error")]
    public Task Broken(int orderId, CancellationToken ct) =>
        throw new InvalidOperationException($"The instance of entity type 'Order' with the key value '{{Id: {orderId}}}' and connection secret=abc");
}

public sealed class ReplayService(ShopDb db, IVetoableValues values, IVetoableOutbox outbox)
{
    [AgentAction("shipments.create", Description = "Ship an order")]
    public async Task Ship(int orderId, string[] skus, CancellationToken ct)
    {
        var s = new Shipment { OrderId = orderId, CreatedAt = values.UtcNow(), Lines = skus.Select(k => new ShipmentLine { Sku = k }).ToList() };
        db.Shipments.Add(s);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("email", $"Shipped order {orderId}", $$"""{"to":"customer-{{orderId}}@example.test","lines":{{skus.Length}}}""");
    }

    [AgentAction("shipments.create_wall_clock", Description = "Ship using the wall clock (anti-pattern)")]
    public async Task ShipWallClock(int orderId, CancellationToken ct)
    {
        db.Shipments.Add(new Shipment { OrderId = orderId, CreatedAt = DateTimeOffset.UtcNow.AddTicks(Random.Shared.Next(1, 1000)) });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("shipments.draft_and_cancel", Description = "Create a shipment, change its mind, hold the order")]
    public async Task DraftAndCancel(int orderId, CancellationToken ct)
    {
        var s = new Shipment { OrderId = orderId, CreatedAt = values.UtcNow() };
        db.Shipments.Add(s);
        await db.SaveChangesAsync(ct);
        db.Shipments.Remove(s);
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "OnHold";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("roles.grant", Description = "Grant a role")]
    public async Task Grant(string userId, string role, CancellationToken ct)
    {
        db.UserRoles.Add(new UserRole { UserId = userId, Role = role });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("attachments.add", Description = "Attach a file")]
    public async Task Attach(int id, string base64, string[] tags, CancellationToken ct)
    {
        db.Attachments.Add(new Attachment { Id = id, Data = Convert.FromBase64String(base64), Tags = tags.ToList() });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("attachments.replace", Description = "Replace a file's bytes")]
    public async Task Replace(int id, string base64, CancellationToken ct)
    {
        (await db.Attachments.SingleAsync(a => a.Id == id, ct)).Data = Convert.FromBase64String(base64);
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("attachments.purge", Description = "Rename an order and bulk-delete attachments (not allowed)")]
    public async Task Purge(CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Archived";
        await db.SaveChangesAsync(ct);
        await db.Attachments.ExecuteDeleteAsync(ct);
    }

    [AgentAction("orders.raw_sql", Description = "Raw SQL (not allowed)")]
    public Task RawSql(CancellationToken ct) => db.Database.ExecuteSqlRawAsync("UPDATE Orders SET Status = 'X'", ct);

    [AgentAction("attachments.price", Description = "Price a file")]
    public async Task Price(int id, decimal price, CancellationToken ct)
    {
        (await db.Attachments.SingleAsync(a => a.Id == id, ct)).Price = price;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Repository style: map a DTO onto a new instance and Update it. Every column is written, the empty ones too.</summary>
    [AgentAction("orders.overwrite", Description = "Overwrite an order from a form")]
    public async Task Overwrite(int orderId, string status, CancellationToken ct)
    {
        db.Orders.Update(new Order { Id = orderId, Status = status });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("orders.delete_stub", Description = "Delete an order by id without loading it")]
    public async Task DeleteStub(int orderId, CancellationToken ct)
    {
        db.Orders.Remove(new Order { Id = orderId });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Reads an order the agent names and copies its customer into a file: the read must respect row scope.</summary>
    [AgentAction("orders.copy_customer", Description = "Copy an order's customer into a file")]
    public async Task CopyCustomer([RefersTo<Order>] int orderId, int fileId, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        db.Attachments.Add(new Attachment { Id = fileId, Data = [1], Tags = [order.Customer] });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("orders.delete", Description = "Delete an order")]
    public async Task DeleteOrder(int orderId, bool loadRefunds, CancellationToken ct)
    {
        IQueryable<Order> q = loadRefunds ? db.Orders.Include(o => o.Refunds) : db.Orders;
        db.Orders.Remove(await q.SingleAsync(o => o.Id == orderId, ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Ways an action could try to write past the run (ADR 0004 §3). Each must be refused.</summary>
public sealed class GuardService(ShopDb db, IServiceScopeFactory scopes, IServiceProvider services) : IAsyncDisposable
{
    private bool _writeOnDispose;

    /// <summary>A unit-of-work style service that saves when its scope ends: after the run's window.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_writeOnDispose) return;
        (await db.Orders.SingleAsync(o => o.Id == 1049)).Status = "Late";
        await db.SaveChangesAsync();
    }

    private static string Sql(string table, string column, string value) => $"UPDATE \"{table}\" SET \"{column}\" = '{value}'";

    private async Task TouchOrder(CancellationToken ct) { (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched"; await db.SaveChangesAsync(ct); }

    [AgentAction("guard.second_context")]
    public async Task SecondContext(CancellationToken ct)
    {
        await TouchOrder(ct);
        await using var scope = scopes.CreateAsyncScope();
        var other = scope.ServiceProvider.GetRequiredService<ShopDb>();
        (await other.Orders.SingleAsync(o => o.Id == 1049, ct)).Status = "Hacked";
        await other.SaveChangesAsync(ct);
    }

    [AgentAction("guard.raw_own_connection")]
    public async Task RawOwn(CancellationToken ct)
    {
        await TouchOrder(ct);
        var conn = db.Database.GetDbConnection();
        await using var c = conn.CreateCommand();
        c.Transaction = Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(db.Database.CurrentTransaction!);
        c.CommandText = Sql("Orders", "Status", "Hacked");
        await c.ExecuteNonQueryAsync(ct);
    }

    [AgentAction("guard.raw_other_connection")]
    public async Task RawOther(CancellationToken ct)
    {
        await TouchOrder(ct);
        var open = services.GetRequiredService<Func<System.Data.Common.DbConnection>>();
        await using var conn = open();
        await conn.OpenAsync(ct);
        await using var c = conn.CreateCommand();
        c.CommandText = Sql("Orders", "Status", "Hacked");
        await c.ExecuteNonQueryAsync(ct);
    }

    [AgentAction("guard.vetoable_table")]
    public async Task VetoableTable(CancellationToken ct)
    {
        await TouchOrder(ct);
        db.Set<OutboxRow>().Add(new OutboxRow { Id = "forged", ChangeSetId = Guid.NewGuid(), Kind = "email", Description = "x", PayloadJson = "{}" });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("guard.write_on_dispose")]
    public async Task WriteOnDispose(CancellationToken ct)
    {
        await TouchOrder(ct);
        _writeOnDispose = true;
    }

    [AgentAction("guard.catch_failure")]
    public async Task CatchFailure(CancellationToken ct)
    {
        db.Orders.Add(new Order { Id = 1048, Customer = "dup" }); // duplicate key
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { db.ChangeTracker.Clear(); }
        await TouchOrder(ct);
    }

    [AgentAction("guard.nested")]
    public async Task Nested(CancellationToken ct)
    {
        await TouchOrder(ct);
        var vetoable = services.GetRequiredService<ChangeSetService>();
        var registry = services.GetRequiredService<ActionRegistry>();
        await vetoable.ProposeAsync(registry.Call("roles.grant", new { userId = "x", role = "y" }), Principal.Human("jordan"), InitiatorKind.Human, ct);
    }
}

public sealed class AllowAll : IVetoableAuthorizer
{
    /// <summary>"user:Entity" pairs the user may not read; user ids that lost all rights.</summary>
    public HashSet<string> Hidden { get; } = new();
    public HashSet<string> Revoked { get; } = new();
    /// <summary>People who may propose but not approve (a maker who is no checker).</summary>
    public HashSet<string> NoApprove { get; } = new();
    /// <summary>Named rights (ADR 0026) every person has; an agent never does.</summary>
    public HashSet<string> Rights { get; } = new();
    /// <summary>A person listed here has the named right only for these resources (a policy that is about what the right covers); others have it for every resource.</summary>
    public Dictionary<string, HashSet<string>> RightResources { get; } = new();
    /// <summary>Every named-right question, as asked: person, right, resource.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Person, string Right, string? Resource)> AskedRights { get; } = new();
    public Task<bool> CanAsync(Principal p, string right, string? resource, CancellationToken ct)
    {
        AskedRights.Enqueue((p.Id, right, resource));
        return Task.FromResult(p.Kind == PrincipalKind.Human && p.Actor is null && Rights.Contains(right)
                               && (!RightResources.TryGetValue(p.Id, out var only) || resource is not null && only.Contains(resource)));
    }
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(!Hidden.Contains($"{p.Id}:{entity}") && !Revoked.Contains(p.Id));
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(!Revoked.Contains(p.Id));
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(!Revoked.Contains(p.Id));
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(!Revoked.Contains(p.Id) && !NoApprove.Contains(p.Id));
}

public sealed class Shop : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    public ServiceProvider Services { get; }
    public ChangeSetService Vetoable => Services.GetRequiredService<ChangeSetService>();
    public ActionRegistry Actions => Services.GetRequiredService<ActionRegistry>();
    public AllowAll Auth { get; } = new();

    public Shop(bool autoApply = true, Action<IServiceCollection>? extra = null, Action<VetoableBuilder>? configureVetoable = null,
        Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null, Action<DbContextOptionsBuilder>? useDatabase = null, bool seed = true)
    {
        _useServer = useDatabase is not null;
        if (useDatabase is null) _connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<ShopDb>(o => { if (useDatabase is null) o.UseSqlite(_connection); else useDatabase(o); if (interceptor is not null) o.AddInterceptors(interceptor); });
        services.AddScoped<OrderService>();
        services.AddScoped<HoldService>();
        services.AddScoped<ReplayService>();
        services.AddScoped<GuardService>();
        services.AddScoped<ParcelService>();
        services.AddScoped<LedgerService>();
        services.AddSingleton<IVetoableAuthorizer>(Auth);
        services.AddVetoable<ShopDb>(v =>
        {
            v.AddActions<OrderService>();
            v.AddActions<HoldService>();
            v.AddActions<ReplayService>();
            v.AddActions<GuardService>();
            v.AddActions<ParcelService>();
            v.AddActions<LedgerService>();
            v.AddAgentProfile("agent:refunds", ["refunds.issue"], ["Order", "Refund"]);
            v.AddAgentProfile("agent:mcp", ["refunds.issue", "orders.hold", "orders.broken", BuiltInActionNames.UpdateFields]);
            configureVetoable?.Invoke(v);
            v.Options = v.Options with { AutoApplyOnFinalApproval = autoApply };
        });
        extra?.Invoke(services);
        Services = services.BuildServiceProvider();

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        db.Database.EnsureCreated();
        if (!seed) return; // a restarted process on an existing database
        db.Orders.Add(new Order { Id = 1048, Customer = "Sam", Paid = 20m });
        db.Orders.Add(new Order { Id = 1049, Customer = "Bob", Paid = 100m, InternalNote = "VIP", Region = "QC" });
        db.TaxRates.Add(new TaxRate { Id = 1, Region = "ON", Rate = 0.13m });
        db.SaveChanges();
    }

    public T Query<T>(Func<ShopDb, T> read)
    {
        using var scope = Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    public async ValueTask DisposeAsync()
    {
        if (_dropOnDispose)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>().Database.ForCleanup(); // a long timeout: a loaded machine is slow to drop
            // SQL Server will not drop a database another session still uses (a pooled connection, a background write):
            // end those sessions first. EnsureDeleted then clears this process's pools and drops it.
            // Several shops can share one database (a restart test); the first to be disposed drops it, the others find it gone.
            if (db.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer" && await db.CanConnectAsync())
                await db.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
            await db.EnsureDeletedAsync();
        }
        await Services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private bool _dropOnDispose => _useServer;
    private bool _useServer;
}
