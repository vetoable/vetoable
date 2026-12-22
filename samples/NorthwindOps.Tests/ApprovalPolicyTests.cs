using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NorthwindOps;
using Vetoable;
using Vetoable.EntityFrameworkCore;

namespace NorthwindOps.Tests;

/// <summary>Design v2 §1: refunds up to $500 need one approval, above $500 two; everything else keeps Vetoable's defaults.</summary>
public sealed class ApprovalPolicyTests
{
    private static ActionCall Refund(decimal amount) =>
        new("refunds.issue", "sig", System.Text.Json.JsonSerializer.Serialize(new { orderId = 10249, amount, reason = "x" }), ActionCategory.Money);

    [Theory]
    [InlineData("49.90", 1)]
    [InlineData("500.00", 1)]
    [InlineData("500.01", 2)]
    [InlineData("5000", 2)]
    public void Refunds_need_one_approval_up_to_500_dollars_and_two_above(string amount, int required) =>
        Assert.Equal(required, new RefundApprovalPolicy().For(Refund(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)), Diff.Empty).RequiredApprovals);

    [Fact]
    public void Other_actions_keep_the_defaults() =>
        Assert.Equal(new DefaultApprovalPolicy().For(new ActionCall("credit.raise", "sig", "{}", ActionCategory.Ordinary), Diff.Empty),
            new RefundApprovalPolicy().For(new ActionCall("credit.raise", "sig", "{}", ActionCategory.Ordinary), Diff.Empty));

    /// <summary>The shop's registration, end to end: a $49.90 refund waits for one approval, a $600 one for two, a credit raise for two (vetoable.json).</summary>
    [Fact]
    public async Task Through_the_shops_registration_the_numbers_reach_the_change()
    {
        await using var shop = await Shop.StartAsync((s, db) => s.AddNorthwindOps(o => o.UseSqlite(db)));
        Assert.Equal(1, await shop.RequiredForAsync("refunds.issue", new { orderId = 10249, amount = 49.90m, reason = "Vase broken" }));
        Assert.Equal(2, await shop.RequiredForAsync("refunds.issue", new { orderId = 10250, amount = 600m, reason = "Plates" }));
        Assert.Equal(2, await shop.RequiredForAsync("credit.raise", new { customerId = 3, newLimit = 9000m }));
    }

    /// <summary>
    /// The registration-order trap: AddVetoable adds its default policy with TryAdd, so a policy registered before it is the one
    /// used. Registered with TryAdd after it, the shop's policy is silently ignored and a $49.90 refund needs two approvals.
    /// </summary>
    [Fact]
    public async Task Registered_after_AddVetoable_with_TryAdd_the_policy_is_ignored()
    {
        await using var shop = await Shop.StartAsync((s, db) =>
        {
            s.AddDbContext<OpsContext>(o => o.UseSqlite(db));
            s.AddScoped<RefundService>();
            s.AddVetoable<OpsContext>();
            Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IApprovalPolicy, RefundApprovalPolicy>(s);
        });
        Assert.Equal(2, await shop.RequiredForAsync("refunds.issue", new { orderId = 10249, amount = 49.90m, reason = "Vase broken" }));
    }

    /// <summary>
    /// What the trap is not: AddSingleton after AddVetoable still wins (the last registration is the one resolved). Only TryAdd
    /// after it, or a library that resolves the first registration, loses the shop's rule - so the shop registers it first.
    /// </summary>
    [Fact]
    public async Task Registered_after_AddVetoable_with_AddSingleton_the_last_registration_wins()
    {
        await using var shop = await Shop.StartAsync((s, db) =>
        {
            s.AddDbContext<OpsContext>(o => o.UseSqlite(db));
            s.AddScoped<RefundService>();
            s.AddVetoable<OpsContext>();
            s.AddSingleton<IApprovalPolicy, RefundApprovalPolicy>();
        });
        Assert.Equal(1, await shop.RequiredForAsync("refunds.issue", new { orderId = 10249, amount = 49.90m, reason = "Vase broken" }));
    }

    /// <summary>ADR 0016 §5: the shop says its labels and money in vetoable.json, not in its classes.</summary>
    [Fact]
    public async Task The_shops_vetoable_json_names_the_actions_and_marks_its_money()
    {
        await using var shop = await Shop.StartAsync((s, db) => s.AddNorthwindOps(o => o.UseSqlite(db)));
        var model = shop.Get<SemanticModel>();
        var refund = shop.Get<ActionRegistry>().Actions.Single(a => a.Name == "refunds.issue");
        Assert.Equal("Refund", refund.Attribute.Label);
        Assert.Equal((true, "USD"), model.Action("refunds.issue")!.Parameters.Single(p => p.Name == "amount") is var amount ? (amount.Money, amount.Currency) : default);
        Assert.All(new[] { ("Order", "Total"), ("Order", "RefundedOnOrder"), ("OrderLine", "Amount"), ("OrderLine", "Refunded"), ("Refund", "Amount"), ("Customer", "CreditLimit") },
            f => Assert.Equal((true, "USD"), model.Entity(f.Item1)!.Fields.Single(x => x.Name == f.Item2) is var field ? (field.Money, field.Currency) : default));
        Assert.False(typeof(Order).GetProperty(nameof(Order.RefundedOnOrder))!.IsDefined(typeof(MoneyAttribute), false)); // said in one place: the file
    }

    private sealed class Shop : IAsyncDisposable
    {
        private readonly SqliteConnection _keep;
        private readonly ServiceProvider _services;
        private Shop(SqliteConnection keep, ServiceProvider services) { _keep = keep; _services = services; }

        public static async Task<Shop> StartAsync(Action<IServiceCollection, string> register)
        {
            var keep = new SqliteConnection($"Data Source=policy{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
            await keep.OpenAsync();
            var s = new ServiceCollection();
            s.AddLogging();
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers:0", "nora"), new("Vetoable:Approvers:1", "marcus")]).Build());
            register(s, keep.ConnectionString);
            var services = s.BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
                await db.Database.EnsureCreatedAsync();
                OpsContext.Seed(db);
            }
            return new Shop(keep, services);
        }

        public async Task<int> RequiredForAsync(string action, object args)
        {
            var call = _services.GetRequiredService<ActionRegistry>().Call(action, args);
            var cs = await _services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("priya"), InitiatorKind.Human, default);
            return cs.RequiredApprovals;
        }

        public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

        public async ValueTask DisposeAsync() { await _services.DisposeAsync(); await _keep.DisposeAsync(); }
    }
}
