using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable;
using Vetoable.EntityFrameworkCore;

// In the namespace every app already imports: the one line needs no using (ADR 0011 §1).
namespace Microsoft.Extensions.DependencyInjection;

public static class VetoableServiceCollectionExtensions
{
    /// <summary>The names of the SaveChanges interceptors the context was configured with.</summary>
    private static List<string> SaveChangesInterceptors(DbContext ctx) =>
        ((Microsoft.EntityFrameworkCore.Infrastructure.IInfrastructure<IServiceProvider>)ctx).Instance
            .GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>()?.FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.Interceptors
            ?.OfType<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>().Select(i => i.GetType().Name).Distinct().Order().ToList() ?? [];

    /// <summary>
    /// <c>services.AddVetoable&lt;AppDbContext&gt;(v =&gt; v.AddActions&lt;OrderService&gt;());</c>
    /// That is all (ADR 0011): tables, a safe default authorizer (<c>Vetoable:Approvers</c>) and a default agent profile come
    /// with it. A host's own IVetoableAuthorizer or profiles replace the defaults.
    /// </summary>
    public static IServiceCollection AddVetoable<TContext>(this IServiceCollection services, Action<VetoableBuilder>? configure = null)
        where TContext : DbContext
    {
        // `vetoable upgrade --script`: first among Vetoable's hosted services, so the script is written before anything else of its starts.
        if (VetoableUpgrade.ScriptRequested) services.AddHostedService<VetoableUpgradeScriptService<TContext>>();
        var b = new VetoableBuilder();
        b.AddActions<RevertActions<TContext>>();
        configure?.Invoke(b);
        // vetoable.json next to the app: the working directory, else the app's own folder (dotnet run, tests, published apps).
        // vetoable.json next to the app first, then the working directory; which one (or none) is said at startup (retro S4-9).
        string? jsonPath = null;
        if (b.Json is null)
            foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "vetoable.json"), Path.Combine(Directory.GetCurrentDirectory(), "vetoable.json") })
                if (File.Exists(candidate)) { b.Json = VetoableJson.Load(candidate); jsonPath = candidate; break; }
        // ADR 0019 §4: the field edit exists only when the app marks a field directEdit.
        if (DirectEdits.Declared(typeof(TContext), b.Json)) b.ActionServices.Insert(0, typeof(BuiltInActions<TContext>));
        var jsonNote = b.Json is null ? "No vetoable.json: only attributes and code configure Vetoable."
            : jsonPath is null ? "vetoable.json given in code." : $"vetoable.json loaded from {jsonPath}.";
        foreach (var host in b.Json?.HttpRead ?? []) b.Database.HttpReadHosts.Add(host);
        foreach (var (id, agent) in b.Json?.Agents ?? []) // profiles from vetoable.json; the same agent in code too stops startup
            b.AgentProfiles.Add(id, agent.Actions, agent.Entities, agent.Name);
        // The app's own actions are checked now (a mistake stops AddVetoable); the full registry, with the actions registered packages declare, is
        // built when first needed, so a package's own AddXxx works before or after AddVetoable.
        var registry = new ActionRegistry(b.ActionServices, b.Json, b.PackageActionServices);

        // ADR 0011 §2: Vetoable's tables join the model without the app's OnModelCreating or migrations.
        // A host that replaced IModelCustomizer itself keeps its own: it says modelBuilder.AddVetoable() (checked at startup below).
        services.ConfigureDbContext<TContext>(o =>
        {
            if (o.Options.FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.ReplacedServices is { } replaced
                && replaced.TryGetValue((typeof(Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer), null), out var own)
                && own != typeof(VetoableModelCustomizer)) return;
            o.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, VetoableModelCustomizer>();
            if (o.Options.FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.ReplacedServices?.ContainsKey((typeof(Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory), null)) != true)
                o.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, VetoableModelCacheKeyFactory>();
        });
        // ADR 0011 §3: no profiles said - every agent may use every action but undo, for a person. Only with the default
        // authorizer (an agent alone gets nothing there); a host's own authorizer keeps "no profile, no rights".
        var defaultProfile = b.AgentProfiles.IsEmpty
            ? new AgentProfile("*", registry.Actions.Select(a => a.Name).Where(n => n != RevertAction.Name && !registry.IsPackageAction(n)).ToHashSet(StringComparer.Ordinal))
            : null;
        // The default profile comes on only with the default authorizer (retro S4-1): it is switched on when that authorizer is
        // made. The profiles stay one registered instance, so MCP can list declared profiles at registration.
        var defaultAuthorizer = ServiceDescriptor.Singleton<IVetoableAuthorizer>(sp =>
        {
            if (defaultProfile is not null) b.AgentProfiles.Default = defaultProfile;
            return new DefaultVetoableAuthorizer(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>(), sp.GetService<VetoableHealth>());
        });
        services.TryAdd(defaultAuthorizer);
        // Registration-time readers (MCP's tool list) need to know whether the default profile will apply (recheck R1).
        services.AddSingleton(new VetoableDefaults(defaultProfile, defaultAuthorizer));
        if (Environment.GetEnvironmentVariable(VetoableInit.Variable) is { Length: > 0 }) // `vetoable init` started the app (T9.8)
            services.AddHostedService<VetoableInitService<TContext>>();
        services.AddSingleton(registry); // the app's own actions, for readers at registration time (MCP's tool list); a package's actions are never tools
        // The last registration wins: the full registry, with the actions registered packages declare.
        services.AddSingleton(sp => new ActionRegistry(b.ActionServices, b.Json,
            b.PackageActionServices.Concat(sp.GetServices<IVetoablePackage>().SelectMany(p => p.ActionServices.Select(t => (t, p.PackageId)))).Distinct()));
        services.AddSingleton<IPackageEntityMap, PackageEntityMap<TContext>>(); // ADR 0026 point 6: who reads a package's own rows
        services.AddSingleton(b.AgentProfiles);
        services.AddSingleton(b.Database);
        services.AddSingleton(b.RowScopes);
        services.AddSingleton(new DisplayFields(b.Json));
        services.AddSingleton(sp => new VetoableSetup(b, jsonPath, () => // ADR 0030 §6: what was declared and where, for reading only
        {
            using var scope = sp.CreateScope();
            return VetoableSetup.Read(scope.ServiceProvider.GetRequiredService<TContext>().Model, b.Json, b.RowScopes, sp.GetRequiredService<StampedColumns>());
        }));
        services.AddSingleton<IRowScopeCheck, EfRowScopeCheck<TContext>>();
        services.AddSingleton<ICurrentValues, EfCurrentValues<TContext>>();
        services.AddSingleton<ISensitiveValues, EfSensitiveValues<TContext>>();
        // The page gets the file's name; where it lies on this machine stays in the log (ADR 0030 §4).
        services.AddSingleton(_ => new VetoableHealth().Also(h => h.Note(jsonNote, jsonPath is null ? null : $"{Path.GetFileName(jsonPath)} loaded.")));
        services.AddHostedService<VetoableModelCheck>(); // ADR 0019 §2: the model at a real start, before the log says what it found
        services.AddHostedService<VetoableStartupLog>();
        services.AddHostedService<VetoableSchemaCheck<TContext>>();
        services.AddScoped<BuiltInActions<TContext>>();
        services.AddScoped<IVetoableDb>(sp => new VetoableDb<TContext>(sp.GetRequiredService<TContext>())); // ADR 0026 §5.8
        services.TryAddSingleton<IVetoableAuditLog, EfAuditLog>();
        services.AddScoped<RevertActions<TContext>>();
        services.AddSingleton<IVetoableQuery, EfQuery<TContext>>();
        services.AddSingleton<IActionCatalog>(sp => sp.GetRequiredService<ActionRegistry>());
        services.AddScoped(sp => new VetoableExecutionContext(() => sp.GetRequiredService<TContext>()));
        services.AddScoped<IVetoableValues, VetoableValues>();
        services.AddScoped<IVetoableOutbox>(sp => sp.GetRequiredService<VetoableExecutionContext>());
        services.AddSingleton<EfActionRunner<TContext>>();
        services.AddSingleton<IDryRunner>(sp => sp.GetRequiredService<EfActionRunner<TContext>>());
        services.AddSingleton<IApplier>(sp => sp.GetRequiredService<EfActionRunner<TContext>>());
        services.AddSingleton<IChangeSetStore, EfChangeSetStore<TContext>>();
        // Questions live beside the change sets (ADR 0023): in memory with the memory store, else in the app's database.
        services.TryAddSingleton<IQuestionStore>(sp => sp.GetRequiredService<IChangeSetStore>() is InMemoryChangeSetStore memory
            ? new InMemoryQuestionStore(memory)
            : ActivatorUtilities.CreateInstance<EfQuestionStore<TContext>>(sp));
        services.TryAddSingleton<IApprovalPolicy, DefaultApprovalPolicy>();
        services.TryAddSingleton<IVetoableClock, VetoableSystemClock>();
        // Self-approval is for Development only (ADR 0029 §7): the host's own environment decides, whatever the options say.
        services.AddSingleton(sp => sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>() is { } host ? b.Options with { EnvironmentName = host.EnvironmentName } : b.Options);
        services.AddSingleton<IRevertPlanner>(sp => new RevertPlanner(sp.GetRequiredService<ActionRegistry>(), () =>
        {
            using var scope = sp.CreateScope(); // the model is the same for every context of the type: read once
            return scope.ServiceProvider.GetRequiredService<TContext>().Model;
        }));
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<ChangeSetService>(sp).Also(s =>
        {
            s.OutsideRun = RunBoundary.OutsideAsync; // set here, internally: not a service (ADR 0029 §8)
            // ADR 0033: what is read-only for assistants, read once from the app's model (the same for every context of the type).
            var readOnly = new Lazy<IReadOnlyDictionary<string, ReadOnlyDeclaration>>(() =>
            {
                using var scope = sp.CreateScope();
                return ReadOnlyEntities.Build(scope.ServiceProvider.GetRequiredService<TContext>().Model, b.Json);
            });
            s.ReadOnlyForAssistants = () => readOnly.Value;
        }));
        services.AddSingleton(sp => // ADR 0021: checked at startup with the semantic model
        {
            using var scope = sp.CreateScope();
            return VolatileColumns.Build(scope.ServiceProvider.GetRequiredService<TContext>().Model, b.Json);
        });
        services.AddSingleton(sp => // ADR 0028: declared stamped fields, checked at startup with the model
        {
            using var scope = sp.CreateScope();
            var stamped = StampedColumns.Build(scope.ServiceProvider.GetRequiredService<TContext>().Model, b.Json);
            stamped.RefuseScopeColumns(scope.ServiceProvider.GetRequiredService<TContext>().Model, b.RowScopes);
            stamped.RefuseFilterColumns(scope.ServiceProvider.GetRequiredService<TContext>().Model);
            return stamped;
        });
        services.AddSingleton(sp => new DirectEditWatch(sp.GetRequiredService<SemanticModel>, sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        services.AddSingleton(sp =>
        {
            using var scope = sp.CreateScope();
            var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
            if (ctx.Model.FindEntityType(typeof(ChangeSetRow)) is null) // ADR 0011 written limit: the host replaced IModelCustomizer
                throw new InvalidOperationException($"Vetoable's tables are not in {typeof(TContext).Name}'s model: the app replaced EF's IModelCustomizer. Call modelBuilder.AddVetoable() in OnModelCreating.");
            ModelValidation.ThrowIfUnsupported(ctx.Model); // ADR 0003: refuse at startup what a change could not show
            PackageTables.ThrowIfShortNameClash(ctx.Model); // ADR 0026: also an entity added after Vetoable's customizer (a host that replaced it)
            foreach (var shape in ModelValidation.Unshowable(ctx.Model)) // ADR 0027 §5: the app starts; a write to it is refused in the run
                sp.GetRequiredService<VetoableHealth>().Note($"{shape}: Vetoable cannot show changes to this shape. An action that writes it is refused in the run (nothing is proposed); reading it is not affected.");
            foreach (var field in ModelValidation.NotShown(ctx.Model)) // ADR 0019 §1: one line per field
                sp.GetRequiredService<VetoableHealth>().Note($"{field}: Vetoable does not show this type. Agents do not see the field; people see \"(not shown: type ...)\" when it changes.");
            // SQLite has no schemas: an app table with the name of one of Vetoable's would be the same table (retro S4-15).
            if (ctx.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
            {
                var ours = new[] { typeof(ChangeSetRow), typeof(AuditRow), typeof(OutboxRow), typeof(VetoableSchemaRow), typeof(ChangeSetRecordRow), typeof(PackageRow), typeof(AuditHeadRow), typeof(ChangeSetInstructionRow) }.Select(t => ctx.Model.FindEntityType(t)!.GetTableName()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (ctx.Model.GetEntityTypes().Where(t => !VetoableModelBuilderExtensions.IsVetoableEntity(t.ClrType)).Select(t => t.GetTableName())
                        .FirstOrDefault(n => n is not null && ours.Contains(n)) is { } clash)
                    throw new InvalidOperationException($"The app's table '{clash}' has the name of one of Vetoable's tables, and SQLite has no schemas to keep them apart. Rename the app's table.");
            }
            if (b.RowScopes.Required && ctx.Model.GetEntityTypes()
                    .Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t))
                    .Where(t => !b.RowScopes.IsDeclared(t.ClrType)).Select(t => t.ClrType.Name).ToList() is { Count: > 0 } open)
                throw new InvalidOperationException("Row scope is required but not declared for: " + string.Join(", ", open) + ". Use AddRowScope or AllRows.");
            // A row scope belongs to the root of a hierarchy: a stub of the base type could otherwise change a derived row outside
            // the derived type's scope (final review 5, TPH). Declare it on the root (it can test the type) or refuse at startup.
            // Entities without a class of their own share one CLR type: a scope on that type would be every join table's at once, and
            // would stand in for "both ends". Such an entity is named instead.
            if (ctx.Model.GetEntityTypes().Where(t => t.HasSharedClrType && !t.IsOwned() && b.RowScopes.DeclaredOn(t.ClrType))
                    .Select(t => t.Name).ToList() is { Count: > 0 } shared)
                throw new InvalidOperationException($"A row scope is declared on {ctx.Model.GetEntityTypes().First(t => t.HasSharedClrType && !t.IsOwned()).ClrType.Name}, the type " +
                    "every entity without a class of its own shares (" + string.Join(", ", shared) + "). Declare it for one of them by name: AddRowScope(\"" + shared[0] + "\", ...) or AllRows(\"" + shared[0] + "\").");
            if (b.RowScopes.Named.Where(n => ctx.Model.GetEntityTypes().All(t => !(t.HasSharedClrType && t.Name == n))).ToList() is { Count: > 0 } unknown)
                throw new InvalidOperationException("A row scope is declared by name for " + string.Join(", ", unknown) + ", which the model does not have as an entity without a class of its own. " +
                    "An entity with a class is declared by its type: AddRowScope<T>(...).");
            if (ctx.Model.GetEntityTypes().Where(t => t.HasSharedClrType && t.ClrType != typeof(Dictionary<string, object>) && b.RowScopes.Named.Contains(t.Name))
                    .Select(t => t.Name).ToList() is { Count: > 0 } otherShape)
                throw new InvalidOperationException("A row scope by name is a rule over Dictionary<string, object>; " + string.Join(", ", otherShape) + " is kept as another type. Use AllRows(\"" + otherShape[0] + "\"), or map it as a property bag.");
            if (ctx.Model.GetEntityTypes().Where(t => t.BaseType is not null && b.RowScopes.DeclaredOn(t.ClrType))
                    .Select(t => t.ClrType.Name).ToList() is { Count: > 0 } derived)
                throw new InvalidOperationException("Row scope must be declared on the root of an inheritance hierarchy, not on: "
                                                    + string.Join(", ", derived) + ". A scope on the root can test the type (o is Derived d && ...).");
            // ADR 0004 §6: a SaveChanges interceptor that stamps time or user makes every approved change Stale. Vetoable cannot
            // read what an interceptor does, so it names the ones it sees and says what to do if one of them stamps rows.
            if (SaveChangesInterceptors(ctx) is { Count: > 0 } interceptors)
                sp.GetRequiredService<VetoableHealth>().Advise($"{typeof(TContext).Name} has SaveChanges interceptors: {string.Join(", ", interceptors)}. " +
                    "If one sets a time, a user or a token on the rows it saves (LastModified, LastModifiedBy, ConcurrencyStamp), the dry run and the apply write different values " +
                    "and every approved change ends Stale. Declare those fields stamped: [Stamped(StampKind.Time)] on the property, or \"stamped\": \"time\" (\"person\", \"token\") in vetoable.json; " +
                    "vetoable init suggests the usual names. Or take the time from IVetoableValues.UtcNow() and the person from VetoableExecutionContext.ActingAs (ADR 0028, docs/limits.md).");
            var autoHidden = new List<string>();
            var full = sp.GetRequiredService<ActionRegistry>();
            var model = SemanticModelBuilder.Build(ctx.Model, full, b.Json, autoHidden, sp.GetRequiredService<StampedColumns>());
            if (LogTables.Note(autoHidden) is { } hiddenNote) sp.GetRequiredService<VetoableHealth>().Note(hiddenNote); // ADR 0019 §6
            DirectEdits.Check(model, full, sp.GetRequiredService<VetoableHealth>(), b.AgentProfiles);
            _ = sp.GetRequiredService<VolatileColumns>(); // ADR 0021: a wrong "volatile" stops the start with the model
            _ = sp.GetRequiredService<StampedColumns>(); // ADR 0028: so does a wrong "stamped"
            return model;
        });
        return services;
    }
}
