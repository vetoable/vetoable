using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Vetoable.Analyzers;
using Xunit;

namespace Vetoable.Analyzers.Tests;

/// <summary>VET011 (ADR 0019 §5): the app's own transaction in action classes and their constructor dependencies; nothing else.</summary>
public class OwnTransactionTests
{
    // Stand-ins for EF Core, by their real names: the analyzer matches metadata names, not assemblies.
    private const string Stubs = """
        namespace Vetoable { public sealed class AgentActionAttribute(string name) : System.Attribute; }
        namespace Microsoft.EntityFrameworkCore.Storage { public interface IDbContextTransaction : System.IDisposable { } }
        namespace Microsoft.EntityFrameworkCore.Infrastructure
        {
            public class DatabaseFacade
            {
                public Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? CurrentTransaction => null;
                public Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction BeginTransaction() => null!;
                public System.Threading.Tasks.Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync() => null!;
            }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext { public Infrastructure.DatabaseFacade Database { get; } = new(); }
            public static class RelationalDatabaseFacadeExtensions
            {
                public static Storage.IDbContextTransaction BeginTransaction(this Infrastructure.DatabaseFacade d, System.Data.IsolationLevel l) => null!;
            }
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string code)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => MetadataReference.CreateFromFile(a.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Transactions.TransactionScope).Assembly.Location));
        var compilation = CSharpCompilation.Create("App", [CSharpSyntaxTree.ParseText(Stubs), CSharpSyntaxTree.ParseText(code)], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return await compilation.WithAnalyzers([new OwnTransactionAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    [Theory]
    [InlineData("db.Database.BeginTransaction();", "DatabaseFacade.BeginTransaction")]
    [InlineData("await db.Database.BeginTransactionAsync();", "DatabaseFacade.BeginTransactionAsync")]
    [InlineData("Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.BeginTransaction(db.Database, System.Data.IsolationLevel.Serializable);", "DatabaseFacade.BeginTransaction")]
    [InlineData("connection.BeginTransaction();", "DbConnection.BeginTransaction")]
    [InlineData("using var scope = new System.Transactions.TransactionScope();", "TransactionScope")]
    public async Task A_transaction_in_an_action_class_is_flagged(string statement, string opener)
    {
        var d = Assert.Single(await Analyze($$"""
            public class Catalog(Microsoft.EntityFrameworkCore.DbContext db, System.Data.Common.DbConnection connection)
            {
                [Vetoable.AgentAction("price.change")]
                public async System.Threading.Tasks.Task ChangePrice() { await System.Threading.Tasks.Task.Yield(); {{statement}} }
            }
            """));
        Assert.Equal(("VET011", DiagnosticSeverity.Warning), (d.Id, d.Severity));
        Assert.Contains(opener, d.GetMessage());
        Assert.Contains("CurrentTransaction == null", d.GetMessage());
    }

    [Fact]
    public async Task A_dependency_an_action_class_takes_is_flagged_too()
    {
        // eShop: CatalogIntegrationEventService opens one through ResilientTransaction, called from the action's path.
        var d = Assert.Single(await Analyze("""
            public class Events(Microsoft.EntityFrameworkCore.DbContext db) { public void Save() { using var t = db.Database.BeginTransaction(); } }
            public class Catalog(Events events) { [Vetoable.AgentAction("price.change")] public void ChangePrice() => events.Save(); }
            """));
        Assert.Contains("Events, used by the action class Catalog", d.GetMessage());
    }

    [Fact]
    public async Task A_guard_on_CurrentTransaction_and_classes_that_are_not_actions_are_left_alone()
    {
        Assert.Empty(await Analyze("""
            public class Catalog(Microsoft.EntityFrameworkCore.DbContext db)
            {
                [Vetoable.AgentAction("price.change")]
                public void ChangePrice()
                {
                    if (db.Database.CurrentTransaction == null) { using var t = db.Database.BeginTransaction(); }
                    var u = db.Database.CurrentTransaction ?? db.Database.BeginTransaction();
                }
            }
            public class Nightly(Microsoft.EntityFrameworkCore.DbContext db) { public void Run() { using var t = db.Database.BeginTransaction(); } } // the app's own
            """));
    }
}
