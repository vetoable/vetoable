using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Vetoable.Agent;

/// <summary>A conversation of the built-in agent in the app's database (ADR 0008).</summary>
public sealed class AgentConversationRow
{
    public string Id { get; set; } = "";
    public long Version { get; set; }
    public string Json { get; set; } = "";

    /// <summary>For the list of runs (ADR 0016 §6): whom it acts for (empty when the agent acts alone), which agent, what started it, when.</summary>
    public string SubjectId { get; set; } = "";
    public string SubjectKind { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string Kind { get; set; } = "";
    public long CreatedAtTicks { get; set; }
    public long UpdatedAtTicks { get; set; }

    internal void Fill(AgentConversation c)
    {
        var p = c.Principal;
        (SubjectId, SubjectKind) = p.Actor is null ? ("", "") : (p.Subject.Id, p.Subject.Kind.ToString());
        AgentId = p.ActingAgent?.Id ?? "";
        Kind = c.Kind;
        CreatedAtTicks = c.CreatedAtUtc.UtcTicks;
        UpdatedAtTicks = c.UpdatedAtUtc.UtcTicks;
    }
}

/// <summary>"This ChangeSet was proposed in this conversation": written as soon as the tool returns (retro A2, B2).</summary>
public sealed class AgentChangeSetLink
{
    public Guid ChangeSetId { get; set; }
    public string ConversationId { get; set; } = "";
}

public static class AgentModelBuilderExtensions
{
    /// <summary>Maps the agent's tables; call it in OnModelCreating next to <c>modelBuilder.AddVetoable()</c>.</summary>
    public static ModelBuilder AddVetoableAgent(this ModelBuilder b)
    {
        b.Entity<AgentConversationRow>(e =>
        {
            e.ToTable("VetoableAgentConversations");
            e.HasAnnotation(Vetoable.EntityFrameworkCore.VetoableModelBuilderExtensions.InternalAnnotation, true); // never an entity agents read (sprint 4 retro)
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.SubjectId).HasMaxLength(256);
            e.Property(x => x.SubjectKind).HasMaxLength(16);
            e.Property(x => x.AgentId).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.HasIndex(x => x.CreatedAtTicks); // the runs, newest started first (ADR 0016 §6)
            e.HasIndex(x => new { x.SubjectId, x.CreatedAtTicks }); // a person's runs
        });
        b.Entity<AgentChangeSetLink>(e =>
        {
            e.ToTable("VetoableAgentChangeSetLinks");
            e.HasAnnotation(Vetoable.EntityFrameworkCore.VetoableModelBuilderExtensions.InternalAnnotation, true);
            e.HasKey(x => x.ChangeSetId);
            e.Property(x => x.ConversationId).HasMaxLength(200);
        });
        return b;
    }

    /// <summary>Keeps conversations in <typeparamref name="TContext"/> instead of memory.</summary>
    public static IServiceCollection AddVetoableAgentStore<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        services.RemoveAll<IAgentConversationStore>();
        services.AddSingleton<IAgentConversationStore, EfAgentConversationStore<TContext>>();
        return services;
    }
}

/// <summary>
/// Conversations in the app's database. Saves are compare-and-swap on the row's version, in one statement, so two runs on one
/// conversation never both win (ADR 0008 §3). Each call uses its own short-lived context.
/// </summary>
public sealed class EfAgentConversationStore<TContext>(IServiceScopeFactory scopes) : IAgentConversationStore where TContext : DbContext
{
    public async Task<AgentConversation?> GetAsync(string id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await Db(scope).Set<AgentConversationRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (row is null) return null;
        var conversation = AgentChat.Deserialize(row.Json)!;
        conversation.Version = row.Version;
        return conversation;
    }

    public async Task<string?> FindByChangeSetAsync(Guid changeSetId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Db(scope).Set<AgentChangeSetLink>().AsNoTracking()
            .Where(l => l.ChangeSetId == changeSetId).Select(l => l.ConversationId).SingleOrDefaultAsync(ct);
    }

    public async Task LinkAsync(Guid changeSetId, string conversationId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        if (await db.Set<AgentChangeSetLink>().SingleOrDefaultAsync(l => l.ChangeSetId == changeSetId, ct) is { } link)
            link.ConversationId = conversationId;
        else db.Set<AgentChangeSetLink>().Add(new AgentChangeSetLink { ChangeSetId = changeSetId, ConversationId = conversationId });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (await FindByChangeSetAsync(changeSetId, ct) != conversationId) throw; // a parallel link with the same answer is fine
        }
    }

    public async Task<bool> TrySaveAsync(AgentConversation conversation, long expectedVersion, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        var next = expectedVersion + 1;
        var saved = conversation.Version;
        conversation.Version = next;
        var json = AgentChat.Serialize(conversation);
        bool ok;
        if (expectedVersion == 0)
        {
            db.Set<AgentConversationRow>().Add(new AgentConversationRow { Id = conversation.Id, Version = next, Json = json }.Also(r => r.Fill(conversation)));
            try { await db.SaveChangesAsync(ct); ok = true; }
            catch (DbUpdateException) { ok = false; } // someone created it first
        }
        else
        {
            var row = new AgentConversationRow();
            row.Fill(conversation);
            // The trial mark never changes (ADR 0026 point 5): a save whose mark differs from the stored one is refused.
            if (await db.Set<AgentConversationRow>().AsNoTracking().Where(r => r.Id == conversation.Id).Select(r => r.Json).SingleOrDefaultAsync(ct) is { } stored
                && AgentChat.IsTrialJson(stored) != conversation.IsTrial)
            {
                conversation.Version = saved;
                return false;
            }
            ok = await db.Set<AgentConversationRow>().Where(r => r.Id == conversation.Id && r.Version == expectedVersion)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Version, next).SetProperty(r => r.Json, json)
                    .SetProperty(r => r.UpdatedAtTicks, row.UpdatedAtTicks).SetProperty(r => r.Kind, row.Kind), ct) == 1;
        }
        if (!ok) { conversation.Version = saved; return false; }
        // Only links that are missing: most were written at the Proposed step already (sprint 3 retro).
        var proposed = conversation.Proposed.ToList();
        var linked = await db.Set<AgentChangeSetLink>().AsNoTracking().Where(l => proposed.Contains(l.ChangeSetId) && l.ConversationId == conversation.Id)
            .Select(l => l.ChangeSetId).ToListAsync(ct);
        foreach (var id in proposed.Except(linked)) await LinkAsync(id, conversation.Id, ct);
        return true;
    }

    public async Task<IReadOnlyList<AgentConversation>> ListAsync(AgentRunQuery q, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        var rows = db.Set<AgentConversationRow>().AsNoTracking();
        if (q.Subject?.Subject is { } s)
        {
            var kind = s.Kind.ToString();
            rows = rows.Where(r => r.SubjectId == s.Id && r.SubjectKind == kind);
        }
        if (q.AgentId is { } agent) rows = rows.Where(r => r.AgentId == agent);
        if (q.Kind is { } started) rows = rows.Where(r => r.Kind == started);
        if (q.ChangeSetId is { } cs) rows = rows.Where(r => db.Set<AgentChangeSetLink>().Any(l => l.ChangeSetId == cs && l.ConversationId == r.Id));
        if (q.After is { } after)
        {
            var (t, id) = (after.StartedAtUtc.UtcTicks, after.Id);
            rows = rows.Where(r => r.CreatedAtTicks < t || r.CreatedAtTicks == t && string.Compare(r.Id, id) > 0);
        }
        var page = await rows.OrderByDescending(r => r.CreatedAtTicks).ThenBy(r => r.Id).Take(q.Limit).ToListAsync(ct);
        return page.Select(r => { var c = AgentChat.Deserialize(r.Json)!; c.Version = r.Version; return c; }).ToList();
    }

    private static TContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<TContext>();
}

internal static class AgentRowExtensions
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
