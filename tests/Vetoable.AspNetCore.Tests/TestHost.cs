using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Vetoable.Agent;
using Vetoable.Mcp;

namespace Vetoable.AspNetCore.Tests;

/// <summary>The app's user store, by id. Roles can change between propose and apply.</summary>
public sealed class Users : IVetoableUserDirectory
{
    public Dictionary<string, HashSet<string>> Roles { get; } = new()
    {
        ["jordan"] = ["support"],
        ["priya"] = ["manager"],
        ["marcus"] = ["manager"],
        ["bob"] = [],
    };

    public Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct) =>
        Task.FromResult(Roles.TryGetValue(subject.Id, out var roles)
            ? new ClaimsPrincipal(new ClaimsIdentity(roles.Select(r => new Claim("role", r)).Append(new Claim("sub", subject.Id)), "store", "sub", "role"))
            : null);
}

/// <summary>"Support may refund up to 50": a requirement that reads the action's arguments.</summary>
public sealed class RefundLimit(decimal max) : IAuthorizationRequirement, IAuthorizationHandler
{
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        foreach (var r in context.PendingRequirements.OfType<RefundLimit>().ToList())
        {
            var ok = context.Resource switch
            {
                ActionCall call => JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal() <= r.Max(),
                _ => true, // listing tools: no arguments yet
            };
            if (ok) context.Succeed(r);
        }
        return Task.CompletedTask;
    }

    private decimal Max() => max;
}

/// <summary>A real ASP.NET Core app on TestServer: JWT from "the company's IdP" (a test key), MCP over Streamable HTTP.</summary>
public sealed class WebShop : IAsyncDisposable
{
    public const string Issuer = "https://idp.test";
    public const string Audience = "https://shop.test/mcp";
    private readonly SymmetricSecurityKey _key = new(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    // One in-memory database, a connection per context: the SSE poll and a request run at the same time (one shared
    // connection is not thread-safe). The open keep-alive connection keeps the database alive.
    private readonly string _cs = $"Data Source=file:shop{Guid.NewGuid():N}?mode=memory&cache=shared";
    private readonly SqliteConnection _db;
    public WebApplication App { get; }
    public Users Users { get; } = new();
    public StaffModel Model { get; } = new();
    public IServiceProvider Services => App.Services;

    /// <param name="configure">The host's own settings, before Vetoable's endpoints are mapped.</param>
    /// <param name="vetoable">More of Vetoable's registration (a test's own actions).</param>
    /// <param name="map">More endpoints of the host, mapped after Vetoable's (before it starts).</param>
    /// <param name="environment">The host's environment ("Development"); the host's default (Production) when null.</param>
    /// <param name="useDatabase">Another provider's fresh database (the matrix); the private in-memory SQLite one when null. It is dropped with the shop.</param>
    /// <param name="agentActions">What the profile of "agent:refunds" allows instead of refunds on orders (with <paramref name="agentEntities"/>).</param>
    public WebShop(Action<WebApplicationBuilder>? configure = null, Action<VetoableBuilder>? vetoable = null, Action<WebApplication>? map = null, string? environment = null,
        Action<DbContextOptionsBuilder>? useDatabase = null, string[]? agentActions = null, string[]? agentEntities = null)
    {
        _server = useDatabase is not null;
        _db = new SqliteConnection(_cs);
        _db.Open();
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        b.WebHost.UseTestServer();
        b.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = true; o.ValidateOnBuild = true; }); // B10: scoped deps behind singletons fail here
        b.Services.AddDbContext<ShopDb>(o => { if (useDatabase is null) o.UseSqlite(_cs); else useDatabase(o); });
        b.Services.AddScoped<OrderService>();
        b.Services.AddScoped<ParcelService>();
        b.Services.AddVetoable<ShopDb>(v =>
        {
            v.AddActions<OrderService>();
            v.AddActions<ParcelService>();
            v.AddAgentProfile("agent:refunds", agentActions ?? ["refunds.issue"], agentActions is null ? ["Order", "Refund"] : agentEntities);
            v.Options = new VetoableOptions { AutoApplyOnFinalApproval = false };
            vetoable?.Invoke(v);
        });
        b.Services.AddVetoableAuthorization(_ => Users);

        b.Services.AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                o.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = _key,
                    NameClaimType = "sub", RoleClaimType = "role",
                };
            })
            .AddMcp(o => o.ResourceMetadata = new ProtectedResourceMetadata
            {
                Resource = Audience,
                AuthorizationServers = { Issuer },
                ScopesSupported = ["vetoable"],
            });
        b.Services.AddAuthorization(o =>
        {
            o.AddPolicy(VetoablePolicies.Read, p => p.RequireRole("support", "manager"));
            o.AddPolicy(VetoablePolicies.ProposeAction("refunds.issue"), p => p.RequireRole("support").AddRequirements(new RefundLimit(50)));
            o.AddPolicy(VetoablePolicies.Approve, p => p.RequireRole("manager"));
            o.AddPolicy(VetoablePolicies.ProposeAction("vetoable.update_fields"), p => p.RequireRole("support"));
            foreach (var action in new[] { "parcels.ship", "parcels.move", "couriers.hire", "parcels.explode" }) o.AddPolicy(VetoablePolicies.ProposeAction(action), p => p.RequireRole("support"));
        });
        b.Services.AddSingleton<IAuthorizationHandler>(new RefundLimit(50));
        b.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true)
            .WithVetoableTools(o => { o.AgentId = "agent:refunds"; o.UseTokenIdentity(); });

        b.Services.AddSingleton<Vetoable.Agent.IAgentConversationStore, Vetoable.Agent.InMemoryAgentConversationStore>(); // the agent's runs
        b.Services.AddSingleton(Model);
        b.Services.AddSingleton<Microsoft.Extensions.AI.IChatClient>(Model);
        b.Services.AddVetoableAgent(o => o.StaffAgentId = "agent:refunds"); // the staff chat's agent, chosen by the server
        configure?.Invoke(b);
        App = b.Build();
        App.UseAuthentication();
        App.UseAuthorization();
        App.MapMcp("/mcp").RequireAuthorization();
        App.MapVetoableChangeSets();
        App.MapVetoableRecords();
        App.MapVetoableAudit();
        App.MapVetoableAgentRuns();
        App.MapVetoableAgents();
        App.MapVetoableReviewRecord();
        App.MapVetoableSettings();
        App.MapVetoableAgentChat();
        App.MapVetoableQuestions();
        App.MapVetoableMeta();
        App.MapVetoableEvents(options: EventsStreamTests.Defaults);
        App.MapVetoableEvents("/fast/events", options: EventsStreamTests.Fast);
        App.MapVetoableEvents("/tenant/events", options: EventsTenantTests.ByTenant);
        App.MapVetoableEvents("/constant/events", options: EventsTenantTests.OneKeyForAll);
        map?.Invoke(App);
        try
        {
            // A server's database must be there before the app starts (its startup reads Vetoable's tables); the in-memory one is made after, as always.
            if (_server) Query(db => db.Database.EnsureCreated());
            App.StartAsync().GetAwaiter().GetResult();
        }
        catch when (_server)
        {
            Drop().GetAwaiter().GetResult(); // an app that refuses to start leaves no database behind
            throw;
        }

        using var scope = App.Services.CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShopDb>();
        shop.Database.EnsureCreated();
        shop.Orders.Add(new Order { Id = 1048, Customer = "Sam", Paid = 100m });
        shop.SaveChanges();
    }

    public string Token(string? sub, string? actor = null, string? clientId = null, string audience = Audience, bool customer = false)
    {
        var claims = new Dictionary<string, object>();
        if (customer) claims[VetoableClaims.Kind] = VetoableClaims.Customer; // the host's sign-in marks a customer (ADR 0016 §9)
        if (sub is not null) claims["sub"] = sub;
        if (sub is not null && clientId is null) claims["scp"] = "vetoable"; // a signed-in user's delegated token
        if (actor is not null) claims["act"] = new Dictionary<string, object> { ["sub"] = actor };
        if (clientId is not null) claims["client_id"] = clientId;
        if (sub is not null && Users.Roles.TryGetValue(sub, out var roles)) claims["role"] = roles.ToArray();
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = audience, Claims = claims, Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256),
        });
    }

    public HttpClient Http(string? token)
    {
        var http = App.GetTestServer().CreateClient();
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    public Task<McpClient> Mcp(string token) => McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            Http(token), NullLoggerFactory.Instance, ownsHttpClient: true));

    public static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));

    public T Query<T>(Func<ShopDb, T> read)
    {
        using var scope = App.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    private readonly bool _server;

    /// <summary>As Shop does: SQL Server will not drop a database another session still uses, so those sessions are ended first.</summary>
    private async Task Drop()
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>().Database.ForCleanup();
        if (db.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer" && await db.CanConnectAsync())
            await db.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
        await db.EnsureDeletedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_server) await Drop();
        await App.DisposeAsync();
        await _db.DisposeAsync();
    }
}
