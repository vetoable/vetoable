using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>What a startup check found (ADR 0030 §3): a <c>warning</c>, an <c>advice</c> or a <c>note</c>, in the server's words.</summary>
internal sealed record SettingsAttention(string Kind, string Text)
{
    public const string Warning = "warning", Advice = "advice", Note = "note";
}

/// <summary>
/// One setting in force (ADR 0030 §3). Read-only in this version; a later one may add <c>editable</c> and <c>changedBy</c>.
/// </summary>
/// <param name="Id">Stable: names the setting.</param>
/// <param name="Label">In plain words.</param>
/// <param name="Value">The value in plain words; for a list, what the list is.</param>
/// <param name="Source">Where it comes from: one of <see cref="SettingsSource"/>.</param>
/// <param name="Protects">Changing it could let something be applied with less approval or be seen more widely.</param>
internal sealed record SettingsItem(string Id, string Label, string Value, string Source, bool Protects)
{
    /// <summary>The entries of a list, at most <see cref="SettingsEndpoints.MaxListed"/>; null when the value is not a list.</summary>
    public IReadOnlyList<string>? Values { get; init; }

    /// <summary>How many entries were left out of <see cref="Values"/>.</summary>
    public int More { get; init; }
}

/// <summary>Where a setting's value comes from.</summary>
internal static class SettingsSource
{
    public const string Code = "code", Attribute = "attribute", Json = "vetoable.json", AppSettings = "appsettings", Policy = "policy", Default = "default", Fixed = "fixed";
    public static readonly string[] All = [Code, Attribute, Json, AppSettings, Policy, Default, Fixed];
}

/// <summary>The settings of one thing inside a group: an action, an entity, an agent profile, a console.</summary>
internal sealed record SettingsSection(string Id, string Title, IReadOnlyList<SettingsItem> Items);

/// <summary>A group for people ("Who approves"): its own settings and its sections.</summary>
internal sealed record SettingsGroup(string Id, string Title, string About, IReadOnlyList<SettingsItem> Items, IReadOnlyList<SettingsSection> Sections)
{
    public const string Approvals = "approvals", Visibility = "visibility", Agents = "agents", Cards = "cards", Guards = "guards", Background = "background",
        Console = "console", Versions = "versions";
    public static readonly string[] Order = [Approvals, Visibility, Agents, Cards, Guards, Background, Console, Versions];
}

/// <summary>Every setting in force in this process (ADR 0030): what needs attention first, then the groups.</summary>
internal sealed record SettingsView(bool Degraded, IReadOnlyList<SettingsAttention> Attention, IReadOnlyList<SettingsGroup> Groups);

/// <summary>
/// The settings page's one read (ADR 0030 step 1): <c>GET /vetoable/settings</c>, for a person who holds
/// <see cref="IVetoableAuthorizer.CanViewSettingsAsync"/>. It shows; nothing here changes a setting.
/// </summary>
public static class SettingsEndpoints
{
    public const string DefaultPattern = "/vetoable/settings";

    /// <summary>A list shows at most this many entries; the rest is a count ("and 7 more").</summary>
    internal const int MaxListed = 20;

    public static RouteHandlerBuilder MapVetoableSettings(this IEndpointRouteBuilder app, string pattern = DefaultPattern, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        VetoableStaff.WarnIfOpen(app);
        // HttpContext alone would bind as a RequestDelegate and lose the metadata: the token makes it a handler.
        return app.MapGet(pattern, (HttpContext http, CancellationToken _) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (!await MayViewAsync(sp, me, ct)) return VetoableEndpoint.Problem(http, StatusCodes.Status403Forbidden, "Only someone who may view the settings sees them.");
            return VetoableHttp.Json(await SettingsReport.ReadAsync(sp, ct));
        })).WithMetadata(new VetoableFeature(VetoableFeature.Settings)).Answers<SettingsView>(200, 401, 403);
    }

    /// <summary>A person acting alone who holds the settings right; never an agent, a person through an agent, or a customer.</summary>
    internal static Task<bool> MayViewAsync(IServiceProvider sp, Principal me, CancellationToken ct) =>
        me.Kind == PrincipalKind.Human && me.Actor is null ? sp.GetRequiredService<IVetoableAuthorizer>().CanViewSettingsAsync(me, ct) : Task.FromResult(false);
}
