using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Vetoable.Analyzers;

/// <summary>
/// VET011 (ADR 0019 §5): the app opens its own transaction - <c>Database.BeginTransaction(Async)</c>, a connection's
/// <c>BeginTransaction</c>, a <c>TransactionScope</c> - in an action class or a class it takes in its constructor. Inside a run
/// the run owns the transaction and EF refuses a second one. A guard on <c>CurrentTransaction</c> (open one only when there is
/// none) is the pattern that works in and outside Vetoable, so it is left alone. A hint, not the protection.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OwnTransactionAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "VET011";

    private static readonly DiagnosticDescriptor Rule = new(Id,
        "An action must not open its own transaction",
        "{0} opens a transaction in {1}, which runs during dry runs, where Vetoable's run owns the transaction. Remove it or open one only when Database.CurrentTransaction == null; send messages after commit through the outbox.",
        "Vetoable", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        helpLinkUri: "https://github.com/vetoable/vetoable/blob/main/docs/adr/0019-what-the-eshop-trial-changed.md");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    /// <summary>Types whose BeginTransaction(Async) opens one (by full metadata name; a connection counts for its subclasses).</summary>
    private static readonly ImmutableHashSet<string> Openers = ImmutableHashSet.Create(
        "Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade", "Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions",
        "System.Data.Common.DbConnection", "System.Data.IDbConnection");

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var action = start.Compilation.GetTypeByMetadataName("Vetoable.AgentActionAttribute");
            if (action is null) return; // not a Vetoable app
            var scope = new ConcurrentDictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
            foreach (var type in start.Compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type).OfType<INamedTypeSymbol>())
            {
                if (!type.GetMembers().OfType<IMethodSymbol>().Any(m => m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, action)))) continue;
                scope[type] = type.Name;
                foreach (var p in type.Constructors.SelectMany(c => c.Parameters))
                    if (p.Type is INamedTypeSymbol dep && dep.Locations.Any(l => l.IsInSource)) scope.TryAdd(dep, $"{dep.Name}, used by the action class {type.Name}");
            }
            if (scope.IsEmpty) return;
            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol.ContainingType is not { } owner || !scope.TryGetValue(owner, out var where)) return;
                block.RegisterOperationAction(op =>
                {
                    var opener = op.Operation switch
                    {
                        IInvocationOperation i when i.TargetMethod.Name is "BeginTransaction" or "BeginTransactionAsync" && Opens(i.TargetMethod.ContainingType)
                            => i.TargetMethod.ContainingType.Name.Replace("RelationalDatabaseFacadeExtensions", "DatabaseFacade") + "." + i.TargetMethod.Name,
                        IObjectCreationOperation c when c.Type?.ToDisplayString() == "System.Transactions.TransactionScope" => "TransactionScope",
                        _ => null,
                    };
                    if (opener is not null && !GuardedByCurrentTransaction(op.Operation.Syntax))
                        op.ReportDiagnostic(Diagnostic.Create(Rule, op.Operation.Syntax.GetLocation(), opener, where));
                }, OperationKind.Invocation, OperationKind.ObjectCreation);
            });
        });
    }

    private static bool Opens(INamedTypeSymbol type)
    {
        foreach (var t in new[] { type }.Concat(type.AllInterfaces).Concat(Bases(type)))
            if (Openers.Contains((t.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : "") + t.MetadataName)) return true;
        return false;
    }

    private static System.Collections.Generic.IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType) yield return b;
    }

    /// <summary>Inside <c>if (... CurrentTransaction ...)</c> or <c>CurrentTransaction == null ? ... : ...</c>: the pattern that works.</summary>
    private static bool GuardedByCurrentTransaction(SyntaxNode node) =>
        node.Ancestors().Any(a => a switch
        {
            IfStatementSyntax s => s.Condition.ToString().Contains("CurrentTransaction"),
            ConditionalExpressionSyntax c => c.Condition.ToString().Contains("CurrentTransaction"),
            BinaryExpressionSyntax b => b.ToString().Contains("CurrentTransaction"), // CurrentTransaction ?? BeginTransaction()
            _ => false,
        });
}
