using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Vetoable.AspNetCore;

namespace Vetoable.Blazor;

/// <summary>
/// The windows' one script tag, for <c>App.razor</c>'s &lt;head&gt; (static rendering): <c>&lt;script type="module" src="…"
/// integrity="sha384-…" crossorigin="anonymous"&gt;</c> - the bundle <c>app.MapVetoableUi()</c> serves, under the app's base
/// path. A file, never an inline script.
/// </summary>
public sealed class VetoableUiScript : ComponentBase
{
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    /// <summary>Where MapVetoableUi was mapped (default /vetoable/ui).</summary>
    [Parameter] public string Prefix { get; set; } = VetoableUi.DefaultPrefix;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        var pathBase = new Uri(Navigation.BaseUri).AbsolutePath.TrimEnd('/');
        builder.OpenElement(0, "script");
        builder.AddAttribute(1, "type", "module");
        builder.AddAttribute(2, "src", pathBase + VetoableUi.PathUnder(Prefix));
        builder.AddAttribute(3, "integrity", VetoableUi.Integrity);
        builder.AddAttribute(4, "crossorigin", "anonymous");
        builder.CloseElement();
    }
}
