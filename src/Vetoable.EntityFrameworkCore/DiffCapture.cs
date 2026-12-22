using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Collects what the action changed, across several SaveChanges calls: per ROW the first "before" and the last "after".
/// A row is its entity and real key (ADR 0004 §1, final review 4): objects only point at rows. One object may name several rows
/// over a run (a reused stub), several objects one row (after Clear), and a row deleted and inserted again is a change of that row.
/// ADR 0002/0003: new rows with generated keys are named "+n" and every foreign key to them is a typed reference to "+n" (also after
/// an intermediate save, also through inheritance); values are the provider values in one closed set of types; a delete that the
/// database would cascade to rows the diff does not show is refused.
/// </summary>
internal sealed partial class DiffCapture
{
    private sealed class Item
    {
        public required object Entity; // the instance seen in the latest save: used only right after that save
        public required IEntityType Type;
        public required string Name;
        public required string Key;     // as shown: "+n" for new rows with generated keys
        public required ChangeKind Kind;
        public bool Placeholder;
        public bool Removed;
        public string? RealKey;          // the row's key in the database, kept when it is known; never read from the object later
        public object?[]? KeyValues;     // the same as CLR values, for row-scope checks
        public string? Display;          // its name for people (ADR 0019 §7)
        public readonly Dictionary<string, (string? Before, string? After, string? Ref)> Fields = new(StringComparer.Ordinal);
    }

    private readonly List<Item> _all = new();
    private readonly Dictionary<(string Name, string Key), Item> _rows = new(); // the truth: a row by its real key
    private readonly List<Item> _thisSave = new();

    /// <summary>Each row once.</summary>
    private IEnumerable<Item> Rows => _all;

    private Item New(EntityEntry entry, string key, ChangeKind kind, bool placeholder = false)
    {
        var item = new Item { Entity = entry.Entity, Type = entry.Metadata, Name = Name(entry), Key = key, Kind = kind, Placeholder = placeholder };
        _all.Add(item);
        return item;
    }
    private readonly Dictionary<(Type Root, string Key), Item> _generated = new(); // any key value a new row had → that row

    private int _added;
    private DbContext? _ctx;

    public void Bind(DbContext ctx) => _ctx = ctx;

    /// <summary>Values new on every run on inserted rows (ADR 0021): masked in the diff, kept for the applied diff.</summary>
    public VolatileColumns? Volatile { get; set; }

    /// <summary>Fields the app stamps on every save (ADR 0028): not part of the approval; shown and fingerprinted as "(set when applied)".</summary>
    public StampedColumns Stamped { get; set; } = StampedColumns.None;

    /// <summary>Row scope for the before-image of an existing row (ADR 0006); false means "not found".</summary>
    public Func<EntityEntry, bool>? BeforeImageAllowed { get; set; }

    /// <summary>
    /// Rows the change creates or changes, by the key they were written with (for the after-image row-scope check). Never read
    /// from the objects: the action may Clear, Detach or re-key them after saving (final reviews 3 and 4, M1b, R1).
    /// </summary>
    public IEnumerable<(IEntityType Type, object?[] Key)> AfterImages() =>
        Rows.Where(i => !i.Removed && i.Kind != ChangeKind.Deleted)
            .Select(i => (NestedFields.Root(i.Type), i.KeyValues ?? throw new VetoablePeopleOnlyException($"{i.Name} {i.Key} was changed but never saved.")));

    /// <summary>
    /// Called at the first SaveChanges command (ADR 0004 §1): DetectChanges and interceptors have run, nothing is in the
    /// database yet. "Before" of Modified and Deleted rows is read from the database, never from EF's memory (D6).
    /// </summary>
    public void Snapshot(ChangeTracker tracker)
    {
        var auto = tracker.AutoDetectChangesEnabled;
        tracker.AutoDetectChangesEnabled = false;
        try { SnapshotCore(tracker); }
        finally { tracker.AutoDetectChangesEnabled = auto; }
    }

    private void SnapshotCore(ChangeTracker tracker)
    {
        var changed = tracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        // Only the store writes ChangeSets, audit and outbox (ADR 0004 §3, A7): an action that touches them is refused.
        if (changed.FirstOrDefault(e => VetoableModelBuilderExtensions.IsVetoableEntity(e.Metadata.ClrType)) is { } own)
            throw new VetoableException($"Actions may not write Vetoable's own tables ({own.Metadata.ClrType.Name}). Use IVetoableOutbox for effects.");
        // A shape a change cannot show (owned JSON, a collection of owned rows, a complex collection): never applied unseen (ADR 0027 §5).
        foreach (var e in changed)
            if (NestedFields.Unshowable(e.Metadata) is { } why)
                throw new VetoablePeopleOnlyException($"Actions may not write {why}: Vetoable cannot show changes to it, so nothing is proposed. " +
                                                      "Change it outside Vetoable, or map it as columns of its owner.");
        var entries = changed;
        CountRowWrites(entries);
        // Every delete, also of a row created in this run: an earlier save may have moved existing rows under it (final review 5, R6).
        RequireVisibleCascades(entries.Where(e => e.State == EntityState.Deleted).ToList());

        // Name every new row with a generated key first, so foreign keys in this snapshot can point at "+n".
        var placeholders = new Dictionary<object, Item>(ReferenceEqualityComparer.Instance);
        foreach (var entry in entries.Where(e => e.State == EntityState.Added && HasGeneratedKey(e)))
        {
            var item = New(entry, $"+{++_added}", ChangeKind.Added, placeholder: true);
            placeholders[entry.Entity] = item;
            Register(entry, item);
        }

        foreach (var entry in entries)
        {
            // The row this entry writes: new rows with generated keys are named above; every other row by its key.
            Item? item;
            bool known;
            if (placeholders.TryGetValue(entry.Entity, out item)) known = true;
            else known = _rows.TryGetValue((Name(entry), KeyOf(entry, current: entry.State == EntityState.Added)), out item);

            if (!known)
            {
                var kind = entry.State switch { EntityState.Added => ChangeKind.Added, EntityState.Deleted => ChangeKind.Deleted, _ => ChangeKind.Modified };
                item = New(entry, RowKey(entry, current: entry.State == EntityState.Added), kind);
                if (entry.State != EntityState.Added)
                {
                    item.RealKey = KeyOf(entry, current: false);
                    item.KeyValues = KeyValues(entry, current: false);
                    _rows[(item.Name, item.RealKey)] = item;
                }
            }
            else if (!item!.Placeholder || !placeholders.ContainsKey(entry.Entity))
            {
                switch (entry.State)
                {
                    case EntityState.Deleted when item.Kind == ChangeKind.Added:
                        item.Removed = true; // created and deleted in one run: nothing happened
                        _thisSave.Add(item);
                        continue;
                    case EntityState.Deleted:
                        item.Kind = ChangeKind.Deleted;
                        break;
                    case EntityState.Added when item.Removed: // created, deleted, created again: a new row again
                        item.Removed = false;
                        item.Fields.Clear();
                        break;
                    case EntityState.Added when item.Kind == ChangeKind.Deleted: // deleted and inserted again: that row changed (R3)
                        item.Kind = ChangeKind.Modified;
                        break;
                }
            }
            item!.Entity = entry.Entity;
            _thisSave.Add(item);
            foreach (var t in _refs.Where(t => ReferenceEquals(t.Pending, entry.Entity))) { t.Row = item; t.Pending = null; }

            // The database's own values for an existing row (detached updates and stubs have no true originals in EF).
            // "Before" of a column is the database's value when the column first appears in the change, in any save; never EF's
            // memory (a stub's initializer, a hand-set original); for a delete every column is shown, so every one counts (D6;
            // final reviews 5 and 6, R7, F2-del).
            var firstSeen = !item!.Fields.Any();
            var newColumn = entry.State is EntityState.Modified or EntityState.Deleted
                            && Properties(entry).Any(x => (entry.State == EntityState.Deleted || x.Entry.IsModified) && !item.Fields.ContainsKey(x.Name));
            var database = entry.State is EntityState.Modified or EntityState.Deleted && (firstSeen || newColumn) && item.Kind != ChangeKind.Added
                ? entry.GetDatabaseValues() ?? throw NotFound(entry, item)
                : null;
            if (database is not null && firstSeen && BeforeImageAllowed?.Invoke(entry) == false)
                throw NotFound(entry, item); // outside the row scope looks like missing (F11)
            NameRow(item, entry, database);

            foreach (var (name, p, prop) in Properties(entry))
            {
                if (prop.IsPrimaryKey() && entry.State == EntityState.Added && prop.ValueGenerated != ValueGenerated.Never) continue;
                if (!(entry.State is EntityState.Added or EntityState.Deleted || p.IsModified)) continue;
                // Store-generated: a temporary value, or a column with a database default whose value is the sentinel - EF does not
                // send it and the database decides (final review S2). Shown as such, never compared.
                if (entry.State == EntityState.Added && !prop.IsKey()
                    && (p.IsTemporary || prop.ValueGenerated != ValueGenerated.Never && Equals(p.CurrentValue, prop.Sentinel)))
                {
                    item!.Fields[name] = (null, "(set by the database)", null); // store-generated: not ours to compare
                    continue;
                }

                var original = database is not null && TryDatabaseValue(database, prop, out var fromDb) ? fromDb : p.OriginalValue;
                var before = entry.State == EntityState.Added || item.Kind == ChangeKind.Added ? (Text: null, Ref: null) : Value(prop, original);
                var after = entry.State == EntityState.Deleted ? (Text: null, Ref: null) : Value(prop, p.CurrentValue);
                // An opaque value that really changed on an existing row: shown as changed, never what it became (ADR 0019 §1).
                if (after.Text is not null && before.Text is not null && IsOpaque(prop) && !prop.GetValueComparer().Equals(original, p.CurrentValue))
                    after = (ChangedNotShown(prop), null);
                if (after.Text?.Contains("@@vetoable.ref.", StringComparison.Ordinal) == true) // Ref is for effects (sprint 2 recheck B4)
                    throw new VetoableException($"{item!.Name}.{name} holds an IVetoableOutbox.Ref. Ref is for effects; a column refers to a row through its foreign key.");
                item!.Fields[name] = item.Fields.TryGetValue(name, out var existing)
                    ? (existing.Before, after.Text, after.Ref)
                    : (before.Text, after.Text, after.Ref);
            }
        }
    }

    /// <summary>
    /// A row the action wrote is missing (or outside the subject's scope). The action chose the row, not the agent, so it may be
    /// one the agent cannot see: people read the name, an agent gets the generic text (final review 2, E10).
    /// </summary>
    private static VetoablePeopleOnlyException NotFound(EntityEntry entry, Item item) => new($"{Name(entry)} {item.Key} was not found.");

    /// <summary>Rows EF is about to write in this save: one per (table, row), summed over saves (ADR 0004 §3 fact check).</summary>
    public int ExpectedRowWrites { get; private set; }

    private void CountRowWrites(IEnumerable<EntityEntry> entries)
    {
        var rows = new HashSet<(string Table, string Key)>();
        foreach (var e in entries)
        {
            var key = KeyOf(e, current: true);
            // The row's own tables only (TPC, final review 7): the mappings of the entry's own type, whose column mappings name the
            // property whatever type declares it. Not GetTableColumnMappings(IProperty): EF Core 11 changed its parameter to
            // IPropertyBase, a binary break (MissingMethodException) for a library built against EF Core 10.
            var own = e.Metadata.GetTableMappings().ToList();
            IEnumerable<Microsoft.EntityFrameworkCore.Metadata.ITableBase> tables = e.State == EntityState.Modified
                ? e.Properties.Where(p => p.IsModified).SelectMany(p => own.Where(m => m.ColumnMappings.Any(c => c.Property == p.Metadata)).Select(m => m.Table))
                    .Concat(e.ComplexProperties.SelectMany(c => c.Properties).Where(p => p.IsModified) // a complex type's own mappings, kept to the row's tables
                        .SelectMany(p => p.Metadata.DeclaringType.GetTableMappings().Where(m => m.ColumnMappings.Any(c => c.Property == p.Metadata)).Select(m => m.Table))
                        .Where(t => own.Any(o => o.Table == t)))
                : own.Select(m => m.Table);
            foreach (var t in tables) rows.Add((t.Name, key));
        }
        ExpectedRowWrites += rows.Count;
        foreach (var (table, _) in rows) RowWritesByTable[table] = RowWritesByTable.GetValueOrDefault(table) + 1;
    }

    public Dictionary<string, long> RowWritesByTable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// After every SaveChanges: new rows now have their real keys, so later foreign keys with those values still mean "+n" (N4);
    /// and what the database actually stored is compared with what was shown (D5): a value the column could not keep is refused.
    /// </summary>
    public void AfterSave()
    {
        // Only rows of this save, read right after it: the objects still hold what was written (later they may be reused).
        var saved = _thisSave.Distinct().ToList();
        _thisSave.Clear();
        foreach (var item in saved.Where(i => !i.Removed && i.Kind == ChangeKind.Added))
        {
            var entry = _ctx!.Entry(item.Entity);
            if (item.Placeholder) Register(entry, item);
            item.RealKey = KeyOf(entry, current: true);
            item.KeyValues = KeyValues(entry, current: true);
            _rows[(item.Name, item.RealKey)] = item; // later saves of the same row, through any object, are this row (M2)
        }

        foreach (var item in saved.Where(i => !i.Removed && i.Kind != ChangeKind.Deleted))
        {
            var entry = _ctx!.Entry(item.Entity);
            if (entry.State == EntityState.Detached) continue;
            var stored = entry.GetDatabaseValues();
            if (stored is null) continue;
            foreach (var (name, _, prop) in Properties(entry))
            {
                if (prop.IsKey() || prop.IsForeignKey() || IsOpaque(prop)) continue; // keys and refs through placeholders; opaque: not shown
                if (!item.Fields.TryGetValue(name, out var shown) || shown.Ref is not null || shown.After == "(set by the database)") continue;
                if (!TryDatabaseValue(stored, prop, out var value)) continue;
                var storedText = Format(Provider(prop, value));
                if (storedText == shown.After) continue;
                // A DateTime column that keeps no kind (SQLite, SQL Server, PostgreSQL's timestamp without time zone): DateTime.UtcNow or
                // DateTime.Now is stored as the same clock time without "Z" or an offset. That is what the database holds and what
                // every later read gives, so it is what people are shown, what is fingerprinted and what a take-back compares with.
                var written = WithoutKind(Provider(prop, value), shown.After);
                if (storedText == written) { item.Fields[name] = shown with { After = storedText }; continue; }
                // A time the column keeps less precisely (PostgreSQL µs, SQL Server datetime ~3 ms): people are shown what is stored.
                // Anything else that does not fit is refused (D5).
                if (CoarserTime(Provider(prop, value), written)) { item.Fields[name] = shown with { After = storedText }; continue; }
                // A value new on every run (ADR 0021) is never compared: what was stored is what the applied diff keeps.
                if (item.Kind == ChangeKind.Added && Volatile?.Of(item.Name)?.Fields.Contains(name) == true) { item.Fields[name] = shown with { After = storedText }; continue; }
                throw new VetoablePeopleOnlyException($"The value for {item.Name}.{name} does not fit its column: the database stored something else than was shown.");
            }
        }
    }

    /// <summary>
    /// The shown text of a DateTime of Kind Utc or Local ("...T03:04:05.0000000Z", "...T03:04:05.0000000+02:00") without its kind,
    /// when the database gave the value back with no kind: the clock time as it was written, digit for digit. The text is cut, never
    /// parsed and shifted: a provider that converted the time to another zone stored another clock time, and that is still refused.
    /// </summary>
    private static string? WithoutKind(object? stored, string? shown) =>
        stored is DateTime { Kind: DateTimeKind.Unspecified } && shown is { Length: > ClockLength } && (shown[ClockLength] is 'Z' or '+' or '-')
        && DateTime.TryParseExact(shown[..ClockLength], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)
            ? shown[..ClockLength] : shown;

    private const int ClockLength = 27; // "yyyy-MM-ddTHH:mm:ss.fffffff", the round-trip text of a DateTime without a kind

    /// <summary>The stored time is the shown one cut to a coarser precision (less than a second away, no finer ticks).</summary>
    private static bool CoarserTime(object? stored, string? shown)
    {
        if (shown is null) return false;
        var c = CultureInfo.InvariantCulture;
        (long Stored, long Shown)? ticks = stored switch
        {
            DateTime s when DateTime.TryParse(shown, c, DateTimeStyles.RoundtripKind, out var w) && s.Kind == w.Kind => (s.Ticks, w.Ticks),
            DateTimeOffset s when DateTimeOffset.TryParse(shown, c, DateTimeStyles.RoundtripKind, out var w) && s.Offset == w.Offset => (s.Ticks, w.Ticks),
            TimeOnly s when TimeOnly.TryParse(shown, c, out var w) => (s.Ticks, w.Ticks),
            TimeSpan s when TimeSpan.TryParse(shown, c, out var w) => (s.Ticks, w.Ticks),
            _ => null,
        };
        if (ticks is not { } t) return false;
        static int Digits(long x) { var n = 7; while (n > 0 && x % 10 == 0) { x /= 10; n--; } return n; } // sub-second digits used
        var digits = Digits(t.Stored % TimeSpan.TicksPerSecond);
        var step = (long)Math.Pow(10, 7 - digits); // the stored value's precision, in ticks
        return digits < Digits(t.Shown % TimeSpan.TicksPerSecond) && Math.Abs(t.Stored - t.Shown) < Math.Min(2 * step, TimeSpan.TicksPerSecond);
    }

    private static bool TryDatabaseValue(PropertyValues values, IProperty prop, out object? value)
    {
        try { value = values[prop]; return true; }
        catch (InvalidOperationException) { value = null; return false; } // e.g. a complex-type property in an older EF shape
    }

    private void Register(EntityEntry entry, Item item) =>
        _generated[(entry.Metadata.GetRootType().ClrType, KeyOf(entry, current: true))] = item;

    /// <summary>A key the database generates, or one made only of values new on every run (ADR 0021 §1): shown as "+n".</summary>
    private bool HasGeneratedKey(EntityEntry e) =>
        e.Metadata.FindPrimaryKey() is { } pk && (pk.Properties.All(p => p.ValueGenerated != ValueGenerated.Never)
                                                   || Volatile?.Of(Name(e)) is { } v && pk.Properties.All(p => v.Fields.Contains(p.Name)));

    /// <summary>An owned type has the name of its path ("Order.ShipToAddress", one row with its owner's key), folded into its owner in the diff (ADR 0027).</summary>
    private static string Name(EntityEntry e) =>
        NestedFields.IsNested(e.Metadata) ? $"{NestedFields.Root(e.Metadata).ClrType.Name}.{NestedFields.PathOf(e.Metadata)}"
        : e.Metadata.HasSharedClrType ? e.Metadata.Name : e.Metadata.ClrType.Name;

}
