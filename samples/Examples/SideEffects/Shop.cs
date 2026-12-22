using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.EntityFrameworkCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>The action: it changes the price and plans three things for after the change is applied.</summary>
public sealed class CatalogService(ShopContext db, IVetoableOutbox outbox, VetoableExecutionContext run)
{
    [AgentAction("catalog.price", Label = "Price", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;

        // Planned, not done: people read these three lines on the card, and the handlers below run only after the apply commits.
        var payload = JsonSerializer.Serialize(new { productId, price });
        outbox.Enqueue("email", $"Email the shop team: {product.Name} now costs {price}", payload);
        outbox.Enqueue("pricing-service", "Tell the pricing service about the new price", payload);
        outbox.Enqueue("job", "Rebuild the search index for this product", payload);
        await db.SaveChangesAsync(ct);

        // snippet: mode
        // Last resort, for something the guards do not see and that cannot wait for a handler: skip it in the dry run.
        // At apply this line runs before the commit, so it also happens when the suggestion ends out of date.
        if (run.Mode != ExecutionMode.DryRun)
            await File.AppendAllTextAsync("price-changes.txt", $"{product.Name}: {price}{Environment.NewLine}", ct);
        // end snippet
    }
}

/// <summary>An email. Put your SMTP client or mail API where the log line is.</summary>
public sealed class SendEmail(ILogger<SendEmail> log) : IVetoableEffectHandler
{
    public string Kind => "email";

    public Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        log.LogInformation("EMAIL {Id}: {Text}", message.Id, message.Description);   // message.Id is the same on a second delivery
        return Task.CompletedTask;
    }
}

/// <summary>A call to another service. An exception here means "not delivered": Vetoable tries again later.</summary>
public sealed class CallPricingService(IHttpClientFactory http, IConfiguration config) : IVetoableEffectHandler
{
    public string Kind => "pricing-service";

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, config["PricingService:Url"])
        {
            Content = new StringContent(message.PayloadJson, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", message.Id);   // lets the other service drop a second delivery
        using var response = await http.CreateClient().SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>A background job: the handler hands it to the app's own queue, after the change is in the database.</summary>
public sealed class EnqueueJob(JobQueue jobs) : IVetoableEffectHandler
{
    public string Kind => "job";

    public Task HandleAsync(OutboxMessage message, CancellationToken ct) =>
        jobs.Channel.Writer.WriteAsync(message.PayloadJson, ct).AsTask();
}

/// <summary>The app's own job queue and its worker (yours may be a job library).</summary>
public sealed class JobQueue
{
    public Channel<string> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<string>();
}

public sealed class JobWorker(JobQueue jobs, ILogger<JobWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Channel.Reader.ReadAllAsync(stoppingToken))
            log.LogInformation("JOB rebuild search index: {Job}", job);
    }
}
