namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0022: one form, /vetoable/agents/*; the old paths and the per-change event stream are gone.</summary>
public class OldPathsTests
{
    [Theory]
    [InlineData("GET", "/vetoable/agent/runs")]
    [InlineData("GET", "/vetoable/agent/runs/r1")]
    [InlineData("POST", "/vetoable/agent/chat/conversations")]
    [InlineData("GET", "/vetoable/agent/chat/conversations/c1/messages")]
    [InlineData("GET", "/vetoable/changesets/7b1e0f5e-0000-0000-0000-000000000001/events")]
    public async Task An_old_path_answers_404(string method, string path)
    {
        await using var shop = new WebShop();
        Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(new HttpMethod(method), path, method == "POST" ? new { } : null)).Status);
    }

    [Theory]
    [InlineData("GET", "/vetoable/agents/runs")]
    [InlineData("POST", "/vetoable/agents/chat/conversations")]
    public async Task The_new_path_answers(string method, string path)
    {
        await using var shop = new WebShop();
        Assert.NotEqual(404, (await shop.Http(shop.Token("priya")).Send(new HttpMethod(method), path, method == "POST" ? new { } : null)).Status);
    }
}
