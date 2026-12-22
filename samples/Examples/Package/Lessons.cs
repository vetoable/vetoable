using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.Agent;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

// A package, as it would be in a library of its own: it knows nothing of the app (no ShopContext, no Product) and uses only
// Vetoable's public extension points. People with the right "lessons.manage" add short lessons for an action; the built-in
// assistant gets them with its instructions. docs/extending.md quotes this file, and Examples.Tests runs the app.

// snippet: package
public sealed partial class LessonsPackage : IVetoablePackage
{
    public string PackageId => "lessons";            // 2 to 24 lower-case letters and digits, starting with a letter
    public string Name => "Lessons";
    public string Version => "1.0.0";
    public IReadOnlyList<string> Features => ["lessons"];
    public IReadOnlyList<string> Rights => ["lessons.manage"];
    public IReadOnlyList<Type> ActionServices => [typeof(LessonActions)];   // its actions, registered with it
}
// end snippet

// snippet: entity
[Label("Lesson")]
public sealed class Lesson
{
    public int Id { get; set; }
    /// <summary>The action the lesson is about: the resource of the right.</summary>
    [Label("About")]
    public string Action { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Off { get; set; }
    /// <summary>Counts the edits of the row: the ETag of the package's endpoints and the version of the instruction.</summary>
    [Technical]
    public int Edition { get; set; } = 1;
    /// <summary>The suggestion that made the row. Known only at apply, so it is declared as varying.</summary>
    [VariesPerRun]
    public Guid MadeUnder { get; set; }
    /// <summary>Added by the step from schema version 1 to 2.</summary>
    public string? Tag { get; set; }
}
// end snippet

// snippet: schema
public sealed partial class LessonsPackage : IVetoablePackageSchema
{
    public int SchemaVersion => 2;

    public void Map(ModelBuilder b) => b.Entity<Lesson>(e =>
    {
        e.ToTable("lessons_Lessons", "vetoable");   // <PackageId>_<Name>, in the vetoable schema
        e.HasKey(x => x.Id);
        e.Property(x => x.Action).HasMaxLength(100);
        e.Property(x => x.Text).HasMaxLength(500);
        e.Property(x => x.Tag).HasMaxLength(50);
    });

    // A database stamped 1 gets the column that version 2 added; a fresh one gets the tables of Map and the stamp 2.
    public IReadOnlyList<PackageStep> Steps =>
    [
        new PackageStep(1, s => [$"ALTER TABLE {s.Table(typeof(Lesson))} {s.AddColumn} {s.Name("Tag")} {s.Text(50)} NULL"]),
    ];
}
// end snippet

// snippet: actions
public sealed class LessonActions(IVetoableDb db, VetoableExecutionContext exec)
{
    [AgentAction("lessons.add", Label = "Add a lesson", Description = "Add a lesson the assistant gets with its instructions for one action")]
    [ActionRight("lessons.manage", ResourceArgument = "action")]   // the right is asked for the action the lesson is about
    public async Task Add(string action, string text, CancellationToken ct)
    {
        db.Context.Set<Lesson>().Add(new Lesson { Action = action, Text = text, MadeUnder = exec.ChangeSetId ?? Guid.Empty });
        await db.Context.SaveChangesAsync(ct);
    }
}
// end snippet

// snippet: contributor
public sealed class LessonsContributor(IServiceScopeFactory scopes) : IAgentInstructionsContributor
{
    public async ValueTask<IReadOnlyList<InstructionPart>> ContributeAsync(InstructionsRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
        var lessons = await db.Set<Lesson>().AsNoTracking()
            .Where(l => !l.Off && request.ActionNames.Contains(l.Action)).OrderBy(l => l.Id).ToListAsync(ct);
        // source, id, version, the action it is for (null: every action), the text
        return lessons.Select(l => new InstructionPart("lessons", $"lesson-{l.Id}", l.Edition, l.Action, l.Text)).ToList();
    }
}
// end snippet

// snippet: audit
public static class LessonSwitch
{
    /// <summary>The row and the entry about it, written together or not at all.</summary>
    public static async Task OffAsync(DbContext db, IVetoableAuditLog auditLog, Lesson lesson, Principal person, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        lesson.Off = true;
        lesson.Edition++;
        await db.SaveChangesAsync(ct);   // the package's row first
        // The subject is the suggestion that made the lesson, so the entry joins that suggestion's history.
        await auditLog.AppendAsync(db, new PackageAuditDraft(lesson.MadeUnder, "lessons.LessonSwitchedOff", person.Id,
            JsonSerializer.Serialize(new { lesson = lesson.Id })), ct);
        await transaction.CommitAsync(ct);
    }
}
// end snippet

// snippet: endpoints
public sealed class LessonEndpoints : IVetoableEndpoints
{
    public string PackageId => "lessons";

    public void Map(RouteGroupBuilder group)   // under /vetoable/lessons/, inside the core's guards
    {
        group.MapGet("list", async (HttpContext http, IVetoableDb db, IVetoableAuthorizer authorizer, CancellationToken ct) =>
        {
            var person = VetoablePackageHttp.Person(http)!;   // the group lets nobody else in
            if (!await authorizer.CanAsync(person, "lessons.manage", resource: null, ct))   // false until the host says who
                throw new VetoableForbiddenException("Lessons are for the people who manage them.");
            var lessons = await db.Context.Set<Lesson>().AsNoTracking().OrderBy(l => l.Id).ToListAsync(ct);
            return Results.Json(lessons.Select(l => new { l.Id, l.Action, l.Text, l.Off, l.Edition }));
        });

        group.MapPost("{id:int}/off", async (int id, HttpContext http, IVetoableDb db, IVetoableAuthorizer authorizer, IVetoableAuditLog auditLog, CancellationToken ct) =>
        {
            var person = VetoablePackageHttp.Person(http)!;
            var lesson = await db.Context.Set<Lesson>().SingleOrDefaultAsync(l => l.Id == id, ct)
                ?? throw new VetoableNotFoundException("There is no such lesson.");                    // 404, in Vetoable's problem JSON
            if (!await authorizer.CanAsync(person, "lessons.manage", resource: lesson.Action, ct))    // the right, for the action this lesson is about
                throw new VetoableForbiddenException("Lessons are for the people who manage them.");   // 403
            VetoablePackageHttp.IfMatch(http, lesson.Edition);   // If-Match: "v1", the row as the caller saw it; 412 when it moved on

            await LessonSwitch.OffAsync(db.Context, auditLog, lesson, person, ct);

            VetoablePackageHttp.ETag(http, lesson.Edition);      // ETag: "v2"
            return Results.Json(new { lesson.Id, lesson.Off, lesson.Edition });
        });
    }
}
// end snippet

// snippet: words
/// <summary>The package's audit entries in people's words, for the history of a suggestion and the audit log.</summary>
public sealed class LessonWords : IAuditWords
{
    public string? Sentence(string auditEvent, string payloadJson) =>
        auditEvent == "lessons.LessonSwitchedOff" ? "The lesson this suggestion added was switched off." : null;
}
// end snippet

// snippet: section
public sealed class LessonsSection : IVetoableConsoleExtension
{
    public string Id => "lessons";
    public string Title => "Lessons";
    public string Group => "admin";                       // under the line; "main" is beside the Inbox
    public Assembly? ScriptAssembly => typeof(LessonsSection).Assembly;
    public string? ScriptResource => "lessons.js";        // an embedded resource; the core serves it
    public string Element => "lessons-page";              // the custom element the module defines
    public string? Right => "lessons.manage";             // who sees the section
    public string? CardSource => "lessons";               // a card whose run used an instruction of this source ...
    public string? CardElement => "lessons-used";         // ... shows this element
}
// end snippet

public static class LessonsRegistration
{
    // snippet: register
    public static IServiceCollection AddLessons(this IServiceCollection services)
    {
        VetoableSeam.Require("lessons", breaking: 1, additive: 3);   // stops the app with a plain message on a core that cannot serve it
        services.AddVetoablePackage(new LessonsPackage());           // the package, its tables and its actions
        services.AddSingleton<IAgentInstructionsContributor, LessonsContributor>();
        services.AddSingleton<IAuditWords, LessonWords>();
        services.AddVetoableEndpoints(new LessonEndpoints());
        services.AddVetoableConsoleExtension(new LessonsSection());
        return services;
    }
    // end snippet
}
