using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Mcp.Tests;

/// <summary>ADR 0026 point 6: an action of a package is never a tool of MCP or of the built-in agent, whatever a profile says.</summary>
public class PackageActionToolTests
{
    [Fact]
    public async Task A_package_action_is_no_tool_even_when_an_agents_profile_names_it()
    {
        await using var shop = new Shop(extra: s => { s.AddVetoablePackage(new FakePackage(1)); s.AddMcpServer().WithVetoableTools(); },
            configureVetoable: v => { v.AddPackageActions<FakeActions>("fake"); v.AddAgentProfile("agent:notes", ["fake.notes.add", "orders.hold"]); });
        var toolset = shop.Services.GetRequiredService<VetoableToolset>();
        var names = toolset.CreateTools(Principal.Human("jordan").Via(Principal.Agent("agent:notes"))).Select(t => t.Name).ToList();
        Assert.Contains("orders_hold", names); // the app's own actions are tools as before
        Assert.DoesNotContain("fake_notes_add", names);
        Assert.DoesNotContain("fake.notes.add", shop.Services.GetRequiredService<SemanticModel>().Actions.Select(a => a.Name));
    }
}
