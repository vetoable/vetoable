using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>A row of the fake package's own table. Test code only: it ships in no package.</summary>
[Label("Note")]
public sealed class FakeNote
{
    public int Id { get; set; }
    [Label("Words")]
    public string Text { get; set; } = "";
    /// <summary>A technical field: in the diff and the fingerprint, not on the card.</summary>
    [Technical]
    public int Epoch { get; set; }
    /// <summary>What the note is about (the resource of the right).</summary>
    public string? Topic { get; set; }
    /// <summary>The suggestion the note was made under: only known at apply, so declared as varying.</summary>
    [VariesPerRun]
    public Guid? MadeUnder { get; set; }
    /// <summary>Added by the package's step 1 to 2.</summary>
    public string? Tag { get; set; }
}

public enum FakeKind { Hold, Refund }

/// <summary>A counter row an apply updates to serialise a cap: technical, so a card may fold it.</summary>
[Technical]
public sealed class FakeGate
{
    public int Id { get; set; }
    public int Count { get; set; }
}

/// <summary>
/// A package written only with the public extension points (ADR 0026): its own tables and stamp, two schema versions, a named right,
/// an action that writes its table. It proves what a real package can do and, with the hostile variants, what it cannot.
/// </summary>
public sealed class FakePackage(int schemaVersion = 1, Func<PackageSql, IReadOnlyList<string>>? step = null, string table = "fake_Notes") : IVetoablePackage, IVetoablePackageSchema
{
    public string PackageId => "fake";
    public string Name => "Fake package";
    public string Version => "1.0.0";
    public IReadOnlyList<string> Features => ["notes"];
    public IReadOnlyList<string> Rights => ["lessons.manage"];
    public int SchemaVersion => schemaVersion;
    public IReadOnlyList<Type> ActionServices => [typeof(FakeActions)];

    public void Map(ModelBuilder b)
    {
        b.Entity<FakeGate>(e => { e.ToTable("fake_Gates", "vetoable"); e.HasKey(x => x.Id); e.Property(x => x.Id).ValueGeneratedNever(); });
        MapNote(b);
    }

    private void MapNote(ModelBuilder b) => b.Entity<FakeNote>(e =>
    {
        e.ToTable(table, "vetoable");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Text).HasMaxLength(200);
        e.Property(x => x.Topic).HasMaxLength(100);
        e.Property(x => x.MadeUnder);
        if (schemaVersion < 2) e.Ignore(x => x.Tag); else e.Property(x => x.Tag).HasMaxLength(50);
    });

    public IReadOnlyList<PackageStep> Steps => Enumerable.Range(1, schemaVersion - 1)
        .Select(n => new PackageStep(n, s => step?.Invoke(s) ?? [$"ALTER TABLE {s.Table(typeof(FakeNote))} {s.AddColumn} {s.Name("Tag")} {s.Text(50)} NULL"])).ToList();
}

/// <summary>An action of the package: an ordinary [AgentAction] that writes the package's table through the app's context.</summary>
public sealed class FakeActions(ShopDb db, VetoableExecutionContext exec, IVetoableAuditLog log)
{
    /// <summary>What each run of <see cref="Stamp"/> could read from its context: (note id, mode) → (change set id, approvers).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, ExecutionMode), (Guid? Id, string[] ApprovedBy)> Seen = new();

    [AgentAction("fake.notes.gated", Description = "Add a note and bump the cap counter", Label = "Add a gated note")]
    [ActionRight("lessons.manage")]
    public async Task Gated(int id, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = "g", Epoch = 1 });
        db.Set<FakeGate>().Add(new FakeGate { Id = id, Count = 1 });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("fake.notes.kind", Description = "Add a note about a kind", Label = "Add a note about a kind")]
    [ActionRight("lessons.manage", ResourceArgument = "kind")]
    public async Task Kind(int id, FakeKind kind, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = "k", Topic = kind.ToString(), Epoch = 1 });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("fake.notes.about", Description = "Add a note about a topic", Label = "Add a note about a topic")]
    [ActionRight("lessons.manage", ResourceArgument = "topic")]
    public async Task About(int id, string topic, string text, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = text, Topic = topic, Epoch = 1 });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Reads what the context knows about the suggestion and records its id in a field declared as varying.</summary>
    [AgentAction("fake.notes.stamp", Description = "Add a note and record who approved it", Label = "Add a stamped note")]
    [ActionRight("lessons.manage")]
    public async Task Stamp(int id, string text, CancellationToken ct)
    {
        Seen[(id, exec.Mode)] = (exec.ChangeSetId, exec.ApprovedBy.ToArray());
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = text, Epoch = 1, MadeUnder = exec.ChangeSetId ?? Guid.Empty });
        await db.SaveChangesAsync(ct);
    }

    public static Guid StampSubject(int noteId) => new(noteId, 0, 0, new byte[8]);

    /// <summary>Records who approved in the package's own audit entry, written inside the run (ADR 0029 §9): the entry is the store's, in the apply's transaction, never in the diff.</summary>
    [AgentAction("fake.notes.audited", Description = "Add a note and write an audit entry inside the run", Label = "Add an audited note")]
    [ActionRight("lessons.manage")]
    public async Task Audited(int id, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = "x", Epoch = 1 });
        await db.SaveChangesAsync(ct);
        await log.AppendAsync(db, new PackageAuditDraft(StampSubject(id), "fake.NoteAudited", "system",
            System.Text.Json.JsonSerializer.Serialize(new { changeSet = exec.ChangeSetId, approvedBy = exec.ApprovedBy })), ct);
        Counted[id] = VetoableRun.Current!.StoreRowsByTable.ToDictionary(t => t.Key, t => t.Value);
        db.Set<FakeNote>().Add(new FakeNote { Id = id + 1000, Text = "after", Epoch = 1 }); // the action's own write after the append is not the store's
        await db.SaveChangesAsync(ct);
        After[id] = VetoableRun.Current!.StoreRowsByTable.ToDictionary(t => t.Key, t => t.Value);
    }

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Dictionary<string, long>> Counted = new(), After = new();

    /// <summary>The wrong way: a value only known at apply, in a field that is not declared as varying. The dry run and the apply write different rows.</summary>
    [AgentAction("fake.notes.undeclared", Description = "Add a note that records its suggestion in an undeclared field", Label = "Add an undeclared note")]
    [ActionRight("lessons.manage")]
    public async Task Undeclared(int id, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = "x", Epoch = 1, Topic = exec.ChangeSetId?.ToString() ?? "(none)" });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("fake.notes.add", Description = "Add a note", Label = "Add a note")]
    [ActionRight("lessons.manage")]
    public async Task Add(int id, string text, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = text });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>An app that knows nothing of Vetoable (one line in), to start with a package on a database that has none of Vetoable's tables.</summary>
public sealed class BareThing { public int Id { get; set; } public string Name { get; set; } = ""; }

public sealed class BareDb(DbContextOptions<BareDb> o) : DbContext(o)
{
    public DbSet<BareThing> Things => Set<BareThing>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<BareThing>().Property(t => t.Id).ValueGeneratedNever();
}

/// <summary>The one-line app with a package: <c>EnsureCreated</c> makes only its own tables; <see cref="StartAsync"/> is what the host does at start.</summary>
public sealed class BareApp : IAsyncDisposable
{
    public ServiceProvider Services { get; }

    public BareApp(Action<DbContextOptionsBuilder> use, IVetoablePackage? package = null, Func<VetoableOptions, VetoableOptions>? options = null)
    {
        var s = new ServiceCollection();
        s.AddDbContext<BareDb>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        if (package is not null) s.AddVetoablePackage(package);
        s.AddVetoable<BareDb>(v => { if (options is not null) v.Options = options(v.Options); });
        Services = s.BuildServiceProvider();
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<BareDb>().Database.EnsureCreated();
    }

    /// <summary>The host's start: the hosted services that Vetoable registered.</summary>
    public Task StartAsync() =>
        Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Single(h => h.GetType().Name.StartsWith("VetoableSchemaCheck")).StartAsync(default);

    public T Query<T>(Func<BareDb, T> read)
    {
        using var scope = Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<BareDb>());
    }

    public int? CoreStamp
    {
        get
        {
            try { return Query(db => db.Set<VetoableSchemaRow>().Where(r => r.Id == 1).Select(r => (int?)r.Version).SingleOrDefault()); }
            catch (Exception ex) when (ex is System.Data.Common.DbException) { return null; }
        }
    }

    public int? PackageStamp
    {
        get
        {
            try { return Query(db => db.Set<PackageRow>().AsNoTracking().Where(r => r.Id == "fake").Select(r => (int?)r.Version).SingleOrDefault()); }
            catch (Exception ex) when (ex is System.Data.Common.DbException) { return null; } // no such table yet
        }
    }

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}

/// <summary>Runs a script as a DBA's client does: on one connection, a batch at a time (SQL Server's scripts have GO lines the server does not know).</summary>
public static class ScriptRig
{
    public static void Run(Microsoft.EntityFrameworkCore.DbContext db, string script)
    {
        var connection = db.Database.GetDbConnection();
        connection.Open();
        try
        {
            foreach (var batch in System.Text.RegularExpressions.Regex.Split(script, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                using var command = connection.CreateCommand();
                command.CommandText = batch;
                command.ExecuteNonQuery();
            }
        }
        finally { connection.Close(); }
    }
}

public sealed class GuidThing { public int Id { get; set; } public Guid? Ref { get; set; } }

/// <summary>A package whose version 2 adds a Guid column with <c>PackageSql.Guid</c> (ADR 0026 point 30).</summary>
public sealed class GuidPackage(int schemaVersion) : IVetoablePackage, IVetoablePackageSchema
{
    public string PackageId => "gp";
    public string Name => "Guid package";
    public string Version => "1";
    public IReadOnlyList<string> Features => [];
    public int SchemaVersion => schemaVersion;
    public void Map(ModelBuilder b) => b.Entity<GuidThing>(e =>
    {
        e.ToTable("gp_Things", "vetoable");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        if (schemaVersion < 2) e.Ignore(x => x.Ref);
    });
    public IReadOnlyList<PackageStep> Steps => Enumerable.Range(1, schemaVersion - 1)
        .Select(n => new PackageStep(n, s => [$"ALTER TABLE {s.Table(typeof(GuidThing))} {s.AddColumn} {s.Name("Ref")} {s.Guid} NULL"])).ToList();
}
