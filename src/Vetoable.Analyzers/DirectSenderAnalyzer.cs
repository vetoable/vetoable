using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Vetoable.Analyzers;

/// <summary>
/// VET010 (ADR 0018 §8): a direct sender - SMTP, sockets, a queue or bus client, an HTTP write - in an action class or in a
/// class an action class takes in its constructor. During a dry run the runtime guard refuses it; the outbox is the way out.
/// A hint, not the protection.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DirectSenderAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "VET010";

    private static readonly DiagnosticDescriptor Rule = new(Id,
        "Send through the outbox, not directly, from an action",
        "{0} sends to another system from {1}, which runs during dry runs; Vetoable refuses it there. Use IVetoableOutbox.Enqueue(...), which delivers only after approval.",
        "Vetoable", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        helpLinkUri: "https://github.com/vetoable/vetoable/blob/main/docs/adr/0018-nothing-leaves-a-run.md");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    /// <summary>Types whose creation or use sends (by their full metadata name; an interface counts for its implementations).</summary>
    private static readonly ImmutableHashSet<string> Senders = ImmutableHashSet.Create(
        "System.Net.Mail.SmtpClient", "MailKit.Net.Smtp.SmtpClient", "MailKit.Net.Smtp.ISmtpClient",
        "System.Net.Sockets.TcpClient", "System.Net.Sockets.UdpClient", "System.Net.Sockets.Socket", "System.Net.WebClient",
        "RabbitMQ.Client.IModel", "RabbitMQ.Client.IChannel", "RabbitMQ.Client.ConnectionFactory",
        "Azure.Messaging.ServiceBus.ServiceBusSender", "Azure.Messaging.ServiceBus.ServiceBusClient",
        "Confluent.Kafka.IProducer`2", "StackExchange.Redis.ISubscriber", "StackExchange.Redis.ConnectionMultiplexer",
        "Grpc.Net.Client.GrpcChannel");

    /// <summary>HttpClient methods that write; reads (GetAsync, GetStringAsync, ...) are declared reads (AllowHttpRead).</summary>
    private static readonly ImmutableHashSet<string> HttpWrites = ImmutableHashSet.Create("PostAsync", "PutAsync", "PatchAsync", "DeleteAsync", "PostAsJsonAsync", "PutAsJsonAsync", "PatchAsJsonAsync");

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var action = start.Compilation.GetTypeByMetadataName("Vetoable.AgentActionAttribute");
            if (action is null) return; // not a Vetoable app
            // The action classes and the classes they take in their constructors, from the source, before any operation.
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
                if (block.OwningSymbol.ContainingType is not { } owner) return;
                block.RegisterOperationAction(op =>
                {
                    if (!scope.TryGetValue(owner, out var where)) return;
                    var sender = op.Operation switch
                    {
                        IObjectCreationOperation c => Sender(c.Type),
                        IInvocationOperation i when IsHttpWrite(i.TargetMethod) => "HttpClient." + i.TargetMethod.Name,
                        IInvocationOperation i => i.Instance is null or IObjectCreationOperation ? null : Sender(i.TargetMethod.ContainingType), // a new one is said once
                        _ => null,
                    };
                    if (sender is not null) op.ReportDiagnostic(Diagnostic.Create(Rule, op.Operation.Syntax.GetLocation(), sender, where));
                }, OperationKind.ObjectCreation, OperationKind.Invocation);
            });
        });
    }

    private static bool IsHttpWrite(IMethodSymbol m) =>
        HttpWrites.Contains(m.Name) && (m.ContainingType.ToDisplayString() is "System.Net.Http.HttpClient" or "System.Net.Http.Json.HttpClientJsonExtensions");

    private static string? Sender(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol t) return null;
        foreach (var candidate in new[] { t }.Concat(t.AllInterfaces).Concat(Bases(t)))
            if (Senders.Contains(MetadataName(candidate.OriginalDefinition))) return candidate.Name;
        return null;
    }

    private static System.Collections.Generic.IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType) yield return b;
    }

    private static string MetadataName(INamedTypeSymbol t) =>
        (t.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : "") + t.MetadataName;
}
