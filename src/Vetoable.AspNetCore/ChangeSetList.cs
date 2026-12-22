using Microsoft.AspNetCore.DataProtection;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>A page of the changes list (ADR 0015 §6). <see cref="Next"/> is null at the end.</summary>
internal sealed record ChangeSetPage(IReadOnlyList<PersonChangeSet> Items, string? Next);

/// <summary>
/// The changes list for people (ADR 0015 §6): store pages by keyset, rights checked per change here, at most
/// <see cref="MaxPasses"/> store pages per request - never an unbounded read. Filtering by rights may leave a page short of
/// <c>limit</c>; it still has a <c>next</c> until the store has nothing more.
/// </summary>
internal static class ChangeSetList
{
    public const int DefaultLimit = 50, MaxLimit = 100, MaxPasses = 5;
    public const string All = "all", WaitingForMe = "waiting-for-me", Mine = "mine";

    internal static async Task<IResult> PageAsync(HttpContext http, Principal me, IServiceProvider sp,
        string? view, string? status, string? cursor, int? limit, string? record, Func<string, IResult> badRequest, CancellationToken ct)
    {
        view ??= All;
        if (view is not (All or WaitingForMe or Mine)) return badRequest($"view must be {All}, {WaitingForMe} or {Mine}.");
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaxLimit) return badRequest($"limit must be 1 to {MaxLimit}.");
        if (view == WaitingForMe && status is not null) return badRequest($"{WaitingForMe} lists Pending changes; leave status out.");
        var after = cursor is null ? null : Decode(cursor, sp);
        if (cursor is not null && after is null) return badRequest("cursor is not one this server gave.");
        RecordRef? on = null;
        if (record is not null && (on = RecordRef.Parse(record)) is null) return badRequest("record must be Entity:key.");
        ChangeSetStatus[] statuses = view == WaitingForMe ? [ChangeSetStatus.Pending]
            : status is null ? [ChangeSetStatus.Pending, ChangeSetStatus.Approved] : Statuses(status);
        // A record the person may not read is an empty page: its changes would say it exists (ADR 0016 §2).
        if (on is not null && !await RecordEndpoints.MayReadAsync(sp, me, on, ct)) return VetoableHttp.Json(new ChangeSetPage([], null));

        var (items, next) = await VisiblePageAsync(sp, me, new ChangeSetPageQuery(statuses, size, after, view == Mine ? me : null, on),
            shown => view != WaitingForMe || shown.CanApprove, ct);
        return VetoableHttp.Json(new ChangeSetPage(items.Select(i => i.Shown).ToList(), next is null ? null : Encode(next, sp)));
    }

    /// <summary>
    /// One page of the changes this person may see (and <paramref name="keep"/> keeps): store pages by keyset, rights per change,
    /// at most <see cref="MaxPasses"/> store pages. A cursor comes back while the store may have more.
    /// </summary>
    internal static async Task<(List<(ChangeSet Change, PersonChangeSet Shown)> Items, ChangeSetCursor? Next)> VisiblePageAsync(
        IServiceProvider sp, Principal me, ChangeSetPageQuery query, Func<PersonChangeSet, bool> keep, CancellationToken ct, int? storePage = null)
    {
        var read = storePage ?? query.Limit;
        var store = sp.GetRequiredService<IChangeSetStore>();
        var service = sp.GetRequiredService<ChangeSetService>();
        var auth = sp.GetRequiredService<IVetoableAuthorizer>();
        var items = new List<(ChangeSet, PersonChangeSet)>();
        var after = query.After;
        var lastWasHidden = false;
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var batch = await store.ListPageAsync(query with { After = after, Limit = read }, ct);
            for (var i = 0; i < batch.Count; i++)
            {
                after = ChangeSetCursor.Of(batch[i]);
                lastWasHidden = true;
                if (!await PeopleView.MaySeeAsync(auth, me, batch[i], ct, service)) continue;
                lastWasHidden = false;
                var shown = await PeopleView.ShowAsync(sp, me, batch[i], readNow: false, ct);
                if (!keep(shown)) continue;
                items.Add((batch[i], shown));
                if (items.Count == query.Limit) return (items, i < batch.Count - 1 || batch.Count == read ? after : null);
            }
            if (batch.Count < read) return (items, null);
        }
        // The passes ran out: the position is the last one looked at, and when that suggestion is not the reader's it must not
        // reach them in the clear (its id and time). Such a cursor is sealed (data protection), or the list ends where it is.
        return (items, lastWasHidden && after is not null ? after with { Hidden = true } : after);
    }

    /// <summary>"Pending,Approved" by name; numbers and unknown names are a bad request.</summary>
    internal static ChangeSetStatus[] Statuses(string csv) => csv.Split(',', StringSplitOptions.TrimEntries).Select(s =>
        !s.All(char.IsLetter) || !Enum.TryParse<ChangeSetStatus>(s, ignoreCase: true, out var v)
            ? throw new ArgumentException($"Unknown status '{s}'.")
            : v).ToArray();

    private const string SealedPrefix = "p.", Purpose = "Vetoable.ChangeSetList.Cursor";

    public const string NoDataProtectionWarning = "Row scopes are declared, but ASP.NET Core data protection is not registered: a list page that ends inside " +
        "suggestions its reader may not see cannot hand out a sealed cursor, so the list ends there and the reader can miss visible suggestions that lie beyond " +
        "them. Call services.AddDataProtection() (on a farm, with a key ring every instance shares).";

    /// <summary>At mapping: with row scopes and no data protection, the warning once (VetoableHealth, logged at startup).</summary>
    internal static void WarnIfCursorsCannotBeSealed(IServiceProvider sp)
    {
        if (sp.GetService<Vetoable.EntityFrameworkCore.RowScopes>() is { Any: true } && sp.GetService<IDataProtectionProvider>() is null)
            sp.GetService<Vetoable.VetoableHealth>()?.WarnOnce("vetoable:list-cursor", NoDataProtectionWarning);
    }

    /// <summary>
    /// Opaque to clients: the position, not a promise of its shape. A position that is a suggestion the reader may not see is
    /// sealed with data protection (the host's key ring, as for its cookies); with no data protection registered the list ends there
    /// (null), rather than hand out a hidden suggestion's id and time.
    /// </summary>
    internal static string? Encode(ChangeSetCursor c, IServiceProvider sp)
    {
        var plain = Base64Url.EncodeToString(Encoding.ASCII.GetBytes($"{c.CreatedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{c.Id:N}"));
        if (!c.Hidden) return plain;
        return sp.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>() is { } dp ? SealedPrefix + dp.CreateProtector(Purpose).Protect(plain) : null;
    }

    internal static ChangeSetCursor? Decode(string cursor, IServiceProvider sp)
    {
        if (cursor.StartsWith(SealedPrefix, StringComparison.Ordinal))
        {
            try
            {
                return sp.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>() is { } dp
                    ? Decode(dp.CreateProtector(Purpose).Unprotect(cursor[SealedPrefix.Length..]), sp) : null;
            }
            catch (System.Security.Cryptography.CryptographicException) { return null; }
        }
        try
        {
            var parts = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor)).Split('.');
            return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                   && ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(parts[1], "N", out var id)
                ? new ChangeSetCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id)
                : null;
        }
        catch (FormatException) { return null; }
    }
}
