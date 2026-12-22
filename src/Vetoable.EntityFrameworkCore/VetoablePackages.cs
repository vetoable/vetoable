using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore
{
    /// <summary>The database a component's steps run on.</summary>
    public enum PackageSqlProvider { Sqlite, Postgres, SqlServer }

    /// <summary>
    /// What a component's upgrade step may use to write SQL for the provider in use (ADR 0026 §5.7): quoted names and column types, so
    /// one step serves the three providers. It runs nothing itself.
    /// </summary>
    public sealed class PackageSql
    {
        private readonly SqlDialect _dialect;

        internal PackageSql(SqlDialect dialect) => _dialect = dialect;

        public PackageSqlProvider Provider => _dialect.Kind switch { SqlKind.Sqlite => PackageSqlProvider.Sqlite, SqlKind.Postgres => PackageSqlProvider.Postgres, _ => PackageSqlProvider.SqlServer };

        /// <summary>A table of the app's model by its row class, quoted as the provider wants it (with its schema).</summary>
        public string Table(Type row) => _dialect.Table(row);

        /// <summary>A column or index name, quoted.</summary>
        public string Name(string identifier) => _dialect.Name(identifier);

        /// <summary>A text column of at most <paramref name="length"/> characters.</summary>
        public string Text(int length) => _dialect.Text(length);

        public string Int => _dialect.Int;

        /// <summary>
        /// A column for a Guid as EF stores it (ADR 0026 point 30): <c>uuid</c> on PostgreSQL, <c>uniqueidentifier</c> on SQL Server and
        /// <c>TEXT</c> on SQLite, where EF writes a Guid as text.
        /// </summary>
        public string Guid => _dialect.Guid;

        /// <summary>"ADD COLUMN" or, for SQL Server, "ADD".</summary>
        public string AddColumn => _dialect.AddColumn;
    }

    /// <summary>One step of a component's schema: N to N+1, additive only like the core's (ADR 0025 §1). The stamp is moved by the runner.</summary>
    public sealed record PackageStep(int From, Func<PackageSql, IReadOnlyList<string>> Statements)
    {
        public int To => From + 1;
    }

    /// <summary>
    /// A package that keeps its own tables in Vetoable's schema (ADR 0026 §5.7), with its own stamp row and its own ordered steps. The
    /// core's stamp and steps are never touched. Implement it on the same class as <see cref="IVetoablePackage"/>.
    /// </summary>
    public interface IVetoablePackageSchema : IVetoablePackage
    {
        /// <summary>The schema version of its tables, from 1; <see cref="Steps"/> has one step per version after the first.</summary>
        int SchemaVersion { get; }

        /// <summary>
        /// Its entities. Every table is named <c>&lt;PackageId&gt;_&lt;Name&gt;</c> (in the schema "vetoable" or none). A fresh database gets
        /// the tables created from this model, at <see cref="SchemaVersion"/>. They are not in the semantic model: no agent tool can
        /// describe, query or edit them; a package action that writes them still shows its change in a normal card.
        /// </summary>
        void Map(ModelBuilder builder);

        /// <summary>Step N (from version N to N+1) for every N from 1 to <see cref="SchemaVersion"/> - 1, in order.</summary>
        IReadOnlyList<PackageStep> Steps { get; }
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class VetoablePackageServiceCollectionExtensions
    {
        /// <summary>
        /// Registers a package (ADR 0026): its id and rights are checked now, its tables are created or upgraded at the next start, and
        /// <c>/meta</c> lists it. Call it once per package, from the package's own <c>AddX</c>.
        /// </summary>
        public static IServiceCollection AddVetoablePackage(this IServiceCollection services, IVetoablePackage package)
        {
            VetoablePackageRules.Check(package);
            if (services.Any(d => d.ServiceType == typeof(IVetoablePackage) && d.ImplementationInstance is IVetoablePackage other && other.PackageId == package.PackageId))
                throw new InvalidOperationException($"Package '{package.PackageId}' is registered twice.");
            if (package is IVetoablePackageSchema tables)
            {
                if (tables.SchemaVersion < 1 || tables.Steps.Count != tables.SchemaVersion - 1 || tables.Steps.Select((s, i) => s.From == i + 1).Contains(false))
                    throw new InvalidOperationException($"Package '{package.PackageId}': SchemaVersion {tables.SchemaVersion} needs exactly the steps 1 to {tables.SchemaVersion - 1}, in order.");
                services.AddSingleton(tables);
            }
            services.AddSingleton(package);
            return services;
        }
    }
}
