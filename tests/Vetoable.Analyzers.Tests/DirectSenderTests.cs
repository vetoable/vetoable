using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Vetoable.Analyzers;
using Xunit;

namespace Vetoable.Analyzers.Tests;

/// <summary>VET010 (ADR 0018 §8): direct senders in action classes and their constructor dependencies; nothing else.</summary>
public class DirectSenderTests
{
    // Stand-ins for the libraries, by their real names: the analyzer matches metadata names, not assemblies.
    private const string Stubs = """
        namespace Vetoable { public sealed class AgentActionAttribute(string name) : System.Attribute; public interface IVetoableOutbox { void Enqueue(string k, string d, string p = "{}"); } }
        namespace MailKit.Net.Smtp { public interface ISmtpClient { void Send(object m); } public class SmtpClient : ISmtpClient { public void Send(object m) { } } }
        namespace RabbitMQ.Client { public interface IModel { void BasicPublish(string e, string k, byte[] b); } }
        namespace Azure.Messaging.ServiceBus { public class ServiceBusSender { public System.Threading.Tasks.Task SendMessageAsync(object m) => System.Threading.Tasks.Task.CompletedTask; } }
        namespace Confluent.Kafka { public interface IProducer<K, V> { void Produce(string t, object m); } }
        namespace StackExchange.Redis { public interface ISubscriber { long Publish(string c, string m); } }
        namespace Grpc.Net.Client { public class GrpcChannel { public static GrpcChannel ForAddress(string a) => new(); } }
        """;

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string code)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => MetadataReference.CreateFromFile(a.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Net.Mail.SmtpClient).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Net.Http.HttpClient).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(System.Net.Sockets.TcpClient).Assembly.Location));
        var compilation = CSharpCompilation.Create("App", [CSharpSyntaxTree.ParseText(Stubs), CSharpSyntaxTree.ParseText(code)], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return await compilation.WithAnalyzers([new DirectSenderAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    [Theory]
    [InlineData("new System.Net.Mail.SmtpClient(\"smtp.x\").Send(\"a\", \"b\", \"s\", \"b\");", "SmtpClient")]
    [InlineData("new MailKit.Net.Smtp.SmtpClient().Send(1);", "SmtpClient")]
    [InlineData("new System.Net.Sockets.TcpClient(\"x\", 25);", "TcpClient")]
    [InlineData("new System.Net.Sockets.UdpClient();", "UdpClient")]
    [InlineData("new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);", "Socket")]
    [InlineData("rabbit.BasicPublish(\"e\", \"k\", new byte[0]);", "IModel")]
    [InlineData("bus.SendMessageAsync(1);", "ServiceBusSender")]
    [InlineData("kafka.Produce(\"t\", 1);", "IProducer")]
    [InlineData("redis.Publish(\"c\", \"m\");", "ISubscriber")]
    [InlineData("http.PostAsync(\"https://x\", null);", "HttpClient.PostAsync")]
    [InlineData("http.DeleteAsync(\"https://x\");", "HttpClient.DeleteAsync")]
    public async Task A_sender_in_an_action_class_is_flagged(string statement, string sender)
    {
        var d = Assert.Single(await Analyze($$"""
            public class Refunds(RabbitMQ.Client.IModel rabbit, Azure.Messaging.ServiceBus.ServiceBusSender bus, Confluent.Kafka.IProducer<string, string> kafka,
                StackExchange.Redis.ISubscriber redis, System.Net.Http.HttpClient http)
            {
                [Vetoable.AgentAction("refunds.issue")]
                public void Issue() { {{statement}} }
            }
            """));
        Assert.Equal(("VET010", DiagnosticSeverity.Warning), (d.Id, d.Severity));
        Assert.Contains(sender, d.GetMessage());
        Assert.Contains("IVetoableOutbox.Enqueue", d.GetMessage());
    }

    [Fact]
    public async Task A_dependency_an_action_class_takes_is_flagged_too()
    {
        var d = Assert.Single(await Analyze("""
            public class Mailer { public void Tell() => new System.Net.Mail.SmtpClient("smtp.x").Send("a", "b", "s", "b"); }
            public class Refunds(Mailer mailer) { [Vetoable.AgentAction("refunds.issue")] public void Issue() => mailer.Tell(); }
            """));
        Assert.Contains("Mailer, used by the action class Refunds", d.GetMessage());
    }

    [Fact]
    public async Task Reads_the_outbox_and_classes_that_are_not_actions_are_left_alone()
    {
        Assert.Empty(await Analyze("""
            public class Refunds(System.Net.Http.HttpClient http, Vetoable.IVetoableOutbox outbox)
            {
                [Vetoable.AgentAction("refunds.issue")]
                public async System.Threading.Tasks.Task Issue()
                {
                    await http.GetAsync("https://rates.x");
                    await http.GetStringAsync("https://rates.x");
                    outbox.Enqueue("email", "Tell the customer");
                }
            }
            public class Newsletter { public void Send() => new System.Net.Mail.SmtpClient("smtp.x").Send("a", "b", "s", "b"); } // not an action: the app's own
            """));
    }
}
