using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace Vetoable.Matrix.Tests;
using Vetoable.Mcp;

public sealed class S4rTicket { public int Id { get; set; } [DirectEdit] public string Status { get; set; } = "Open"; }
public sealed class S4rDb(DbContextOptions<S4rDb> o) : DbContext(o) { public DbSet<S4rTicket> Tickets => Set<S4rTicket>(); }
public sealed class S4rPlainDb(DbContextOptions<S4rPlainDb> o) : DbContext(o) { public DbSet<Place> Places => Set<Place>(); }

/// <summary>Sprint 4 recheck: the one line + an MCP server, no profile declared (ADR 0011 §3: the default profile).</summary>
public class S4RecheckMcpTests
{
    [Fact]
    public async Task Holds_one_line_and_WithVetoableTools_lists_the_default_profiles_action_tools()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddLogging();
        s.AddDbContext<S4rDb>(o => o.UseSqlite(connection));
        s.AddVetoable<S4rDb>();
        s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:assistant");
        await using var sp = s.BuildServiceProvider();
        var listed = sp.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();
        var made = sp.GetRequiredService<VetoableToolset>().CreateTools(Principal.Human("jordan").Via(Principal.Agent("agent:assistant"))).Select(t => t.Name).ToList();
        Assert.Contains("vetoable_update_fields", made);   // the toolset sees the default profile
        Assert.Contains("vetoable_update_fields", listed); // and so does what the MCP server lists
    }

    [Fact]
    public async Task Without_a_direct_edit_field_MCP_lists_no_field_edit_ADR_0019()
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddLogging();
        s.AddDbContext<S4rPlainDb>(o => o.UseNpgsql("Host=nowhere"));
        s.AddVetoable<S4rPlainDb>();
        s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:assistant");
        await using var sp = s.BuildServiceProvider();
        var listed = sp.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();
        Assert.DoesNotContain("vetoable_update_fields", listed);
        Assert.Contains("query", listed);
    }

    [Fact]
    public async Task Holds_with_the_hosts_authorizer_and_no_profile_MCP_lists_read_tools_only_and_starts()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddLogging();
        s.AddDbContext<S4rDb>(o => o.UseSqlite(connection));
        s.AddVetoable<S4rDb>();
        s.AddSingleton<IVetoableAuthorizer, S4OpenAuthorizer>();
        s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:assistant");
        await using var sp = s.BuildServiceProvider();
        var listed = sp.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();
        Assert.DoesNotContain("vetoable_update_fields", listed);
        Assert.Contains("query", listed);
    }
}
