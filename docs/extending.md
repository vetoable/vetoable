# Extending Vetoable

Vetoable's core is under the MIT licence. A version released under MIT stays under MIT. Anyone can build a package on top of it: a team's own, an open one, or a commercial one. This page lists the public extension points. They are part of the core's public API, they are named for what they do, and none of them can weaken what the core promises: nothing is applied without its required approvals, an agent acts with the rights of the person it acts for, and every decision is in the audit chain.

A package runs in the app's process, like the app's own code. The extension points below are what the core gives it; they are built so that they cannot express "approve this", "widen this right" or "change this limit". See [ADR 0026](adr/0026-free-core-and-pro.md) for the reasons.

**The code on this page is one small package, Lessons,** in [`samples/Examples/Package`](../samples/Examples/Package): people who hold the right `lessons.manage` add a short lesson for an action, and the built-in assistant gets it with its instructions. It is written against the public API only (the sample sees no internals of Vetoable), CI builds it, and CI runs the commands of [A complete example](#a-complete-example) at the end of the page against it.

Which version of these contracts is this? Two numbers, also in `/meta` as `seam` and `seamLevel`: `VetoableSeam.Breaking`, raised when a contract changes in a way that breaks a package (it must match), and `VetoableSeam.Additive`, raised when a seam is added without breaking any (a package needs at least the level it was built with, so new seams do not break older packages). A package says the numbers it was built for with `VetoableSeam.Require(packageId, breaking, additive)`, the first line of the registration below; when they do not fit, the app stops at startup with a plain message. A package id may not be one of the core's route names (`audit`, `meta`, `events`, `records`, `agents`, `changesets`, `review-record`, `settings`, `ui` and the others in `VetoablePackageRules.ReservedIds`).

`Breaking` and `Additive` are `static readonly`, not `const`: reading them gives the running core's numbers, not a value copied into your build. Level 2 added: tables at host start, the resource of a named right, the change set id and approvers in the execution context (with `[VariesPerRun]`), labels for a package's entities, `IActionCatalog.List()`, `VetoablePackageHttp`, and a console script as an embedded resource. The settings right and read ([ADR 0030](adr/0030-settings-in-one-place.md): `IVetoableAuthorizer.CanViewSettingsAsync`, default no, so an authorizer of your own needs no change; `GET /vetoable/settings`; `can.viewSettings` in `/meta`) are for hosts and did not raise the level; `settings` joined the reserved package ids. Nor did [ADR 0031](adr/0031-packages-that-need-no-adapter.md): the types that say nothing about a data store (`ActionRegistry`, `VetoableJson`, `VetoableHealth`, `VetoableBackgroundOptions`, the default authorizer) now live in `Vetoable.Core`, in the namespace `Vetoable`; no extension point on this page changed. The Vetoable packages depend on each other at exactly one version: update them together.

## Register a package

A package says who it is, what it offers and which named rights it declares:

<!-- snippet: samples/Examples/Package/Lessons.cs#package -->
```csharp
public sealed partial class LessonsPackage : IVetoablePackage
{
    public string PackageId => "lessons";            // 2 to 24 lower-case letters and digits, starting with a letter
    public string Name => "Lessons";
    public string Version => "1.0.0";
    public IReadOnlyList<string> Features => ["lessons"];
    public IReadOnlyList<string> Rights => ["lessons.manage"];
    public IReadOnlyList<Type> ActionServices => [typeof(LessonActions)];   // its actions, registered with it
}
```

A package usually gives the host one call that registers everything it brings. The host writes `builder.Services.AddLessons();`,
before or after `AddVetoable`:

<!-- snippet: samples/Examples/Package/Lessons.cs#register -->
```csharp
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
```

`/meta` lists every installed package with its features, and, for the signed-in person, whether each named right is theirs (`can.rights`). A console uses it to show or hide what a package brings.

## Named rights

A package declares rights like `lessons.manage` and asks `IVetoableAuthorizer.CanAsync(person, "lessons.manage", resource, ct)`, as the endpoints of the example do ([below](#endpoints-and-console-sections)). For the package's actions the core asks for it.

- The answer is **false** until the host says who. The built-in authorizer reads the ids in `Vetoable:Rights:lessons.manage` (a list or one comma-separated value). With ASP.NET Core, a policy named `vetoable:lessons.manage` wins when the host defines it; the resource is passed to it.
- **The resource of a package action's right.** By default the resource is the action's name. An action can name the argument that holds what the right is about: `[ActionRight("lessons.manage", ResourceArgument = "action")]` on a method with a parameter `string action`. The core then asks `CanAsync(person, right, <that argument>, ct)` on propose, approve and apply, and when the card reads the package's rows of that change; a person with the right for `orders.hold` cannot approve a lesson about `orders.refund`. The argument is a string, Guid, integer or enum; a missing or empty one refuses the call. If an action finds its target from a row (an edit by id), take the target as an argument as well and check in the action that it matches the row. Reading a package's rows outside a change has no resource and asks with none.
- **One question for a package action.** For an action of a package the core asks only whether the person, acting alone, holds the action's named right for the resource its call names: at propose, approve and apply (the author again at apply, each approver again). The host's `CanProposeAsync` and `CanApproveAsync` are never asked about it, so a deny-by-default host needs only the policy `vetoable:<right>`. An agent is refused at every stage; an author who lost the right ends the change Failed.
- Only a person acting alone ever has a right: never an agent, never a person through an agent.
- A named right cannot open or close a right of the core: `CanApproveAsync` and the others are separate methods and a name is only a name.
- A host's own `IVetoableAuthorizer` needs no change: `CanAsync` is a default method that answers false.

The core's own named right is `trial.create` (see below).

## Tables of its own

A package that stores data implements `IVetoablePackageSchema` on the same class. Its tables live in the `vetoable` schema, are named `<PackageId>_<Name>`, are in the app's own model (so a package action can write them through the app's `DbContext`), are left out of the app's migrations and are not in the semantic model: no agent tool can describe, query or edit them.

<!-- snippet: samples/Examples/Package/Lessons.cs#schema -->
```csharp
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
```

The entity is an ordinary class. The attributes say how the card shows its rows (see "Describing its entities" below):

<!-- snippet: samples/Examples/Package/Lessons.cs#entity -->
```csharp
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
```

- `PackageSql` writes the provider's words: `Table`, `Name`, `Text(n)`, `Int`, `AddColumn`, and `Guid` (the column type for a Guid as EF stores it: `uuid`, `uniqueidentifier`, and `TEXT` on SQLite).
- **One stamp per package**, in `vetoable.Packages`. Vetoable's own stamp and steps are not touched.
- A fresh package gets its tables and its stamp in one transaction. An older stamp runs its steps in order, **each step in one transaction with its stamp's compare-and-set**, exactly as [ADR 0025](adr/0025-vetoable-upgrades-its-own-tables.md) says for the core's. Two instances starting at once run each step once.
- Steps only add (create a table, add a column, create an index, fill what they added). The core checks each statement before it runs, as a **seat belt against mistakes, not a security boundary**: a package runs in the app's process with the app's `DbContext` and is as trusted as the app's own code. A statement is refused, and nothing is changed, when it has a `;` (one statement per step), an SQL comment, any of the words `DROP`, `DELETE`, `TRUNCATE`, `EXEC`, `EXECUTE`, `DO`, `RENAME`, `SCHEMA`, `GRANT`, `REVOKE`, `PRAGMA`, `ATTACH`, `COPY`, `CALL`, `MERGE` or `ALTER COLUMN`; when it is not a create of a table or index, an alter of a table, an insert or an update; when its target table is not one of the package's own; or when it names a table of Vetoable's core. After each step the core also checks that its own stamp did not move.
- **Names.** A package's tables are named `<PackageId>_<Name>` (for a package `pro`: `pro_Lessons`). Because the check reads words, a package's table and column names must not be any of the words above, nor a table name of the core as a whole word (`ChangeSets`, `ChangeSetRecords`, `Audit`, `Outbox`, `Questions`, `Schema`, `Packages`): a column called `Schema` or `Audit` would be refused. Use `Kind`, `Note`, `Trail` and the like.
- **At host start.** The core's startup check creates the core's tables and every registered package's tables when the host starts (once per database, so it cannot run twice), so a package may read its own tables first: its page, a contributor in a run. `UpgradeTables` is honoured as below, and in script mode nothing is made. There is no separate "ensure tables" call.
- **The seat belt** also refuses PostgreSQL's `ALTER TABLE <t> ALTER "<col>" ...` (`COLUMN` is optional there), `OUTPUT` and a second `INTO` after the target (SQL Server's `UPDATE ... OUTPUT ... INTO <other>`). The script of a fresh package starts with a check that its stamp is absent, so running it twice stops with a plain message.
- **`UpgradeTables` off.** With it off, a package's tables are not made at the first start either: the app stops with a plain message, and `vetoable upgrade --script` prints the SQL that makes them (and their stamp), after the core's.
- A stamp **newer** than the package knows stops the app with a plain message and writes nothing. With `UpgradeTables` off, an older stamp stops the app and `vetoable upgrade --script` prints the package's steps after the core's.
- The package being absent leaves its tables and stamp alone.

## Audit entries of its own

A package writes its own entries into the same hash-chained log, in the caller's transaction:

`IVetoableAuditLog` comes from the services (`AddVetoable` registers it). Here a person switches a lesson off: the package
changes its row and appends the entry in one transaction.

<!-- snippet: samples/Examples/Package/Lessons.cs#audit -->
```csharp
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
```

And the sentence people read for it in a history, instead of the event's name:

<!-- snippet: samples/Examples/Package/Lessons.cs#words -->
```csharp
/// <summary>The package's audit entries in people's words, for the history of a suggestion and the audit log.</summary>
public sealed class LessonWords : IAuditWords
{
    public string? Sentence(string auditEvent, string payloadJson) =>
        auditEvent == "lessons.LessonSwitchedOff" ? "The lesson this suggestion added was switched off." : null;
}
```

- The event starts with the package id and a dot. Vetoable's own events never contain a dot, so an entry of a package can never be taken for a decision.
- The subject is a Guid, and never the empty one: a change set's id (the example's: the entry then shows in that suggestion's history, and the append itself locks the suggestion's row), or any id the package keeps. For a subject of its own the package writes the subject's row first (an insert, or an update that locks it) so two writers of one subject take turns.
- With no transaction of yours on the context, the append opens its own: the entry and its chain's head are written together or not at all.
- An action of the package may append from inside its own run. The entry is not a row of the change: it is rolled back with the dry run and written with the apply.
- Such an entry moves no version of a change set, is hashed like every other, is covered by the audit verification and the export, and shows in the history. A package can supply a sentence for people (`IAuditWords`, registered as a singleton); without the package the history shows the event name and still verifies.
- The payload is JSON of at most 4,000 characters. Names are letters and digits.
- `IVetoableDb` gives the app's `DbContext` without its type, so a package needs no generic argument.

## The trial mark

A suggestion can be marked **Trial** when it is made, never later: a demo, a rehearsal, a try-out. It lives in the core row (`ChangeSets.IsTrial`) and in `ChangeSet.Origin`, written once.

- In code: `ProposeAsync(..., options: new ProposeOptions { IsTrial = true })`. Over HTTP: `"trial": true` in the create request, which needs the named right `trial.create`.
- The review record leaves trial suggestions out; `IncludeTrial` (`?includeTrial=true`) counts them.
- Every window shows a **Trial** badge. **A trial suggestion is never applied**: approving or rejecting it records a verdict only, and the card says "Trial: nothing will be applied".
- A store refuses any write that changes `Origin`.

`ChangeSet.Origin` also carries the instructions that shaped an agent's run (`InstructionRef`: source, id, version, never the text), the run, a trigger and a cause. It is set only from the server's side, never from a tool's argument or an agent's request.

## Text for an agent's instructions

A package can add text to the instructions of a run of the built-in agent, for one action or for every action:

<!-- snippet: samples/Examples/Package/Lessons.cs#contributor -->
```csharp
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
```

It is registered as `services.AddSingleton<IAgentInstructionsContributor, LessonsContributor>()` (in `AddLessons` above), so it
opens a scope of its own to read the database.

- The core calls every contributor **once per run, before the first model call**, with the principal, the agent, how the run started, whether it is a trial run, and the actions this run really has as tools. A part for any other action is dropped.
- The text goes after the host's own instructions, in one block that says it adds to the rules and cannot change them, grouped by action.
- **The core owns the limits.** It strips control characters, keeps whole parts only, and stops at `AgentLimits.MaxInstructionChars` (12,000 characters over all contributors; a host can lower it). A part that does not fit is dropped whole and the drop is recorded. A contributor that throws or takes longer than `AgentLimits.ContributorTimeout` (2 seconds) gives no parts; the run goes on and records "instructions unavailable".
- A contributor returns **text only**. It gets no way to change tools, limits, rights or the principal.
- **What was used is recorded**: the source, id and version of each part (never the text) are in the run's first step and on every suggestion the run makes, in `ChangeSet.Origin.Instructions` and in its `Proposed` audit entry. The suggestion is the durable evidence: run steps live in the host's conversation store.
- `AgentRunRequest.IsTrial` marks every suggestion of a run as Trial. It is set by the server, never by the model or a tool argument.
- **Trial conversations.** `AgentChat.StartAsync(..., trial: true)` (over HTTP `{"trial": true}` on starting a conversation, which needs `trial.create`) marks the conversation. Everything it proposes is Trial: in a run, after a resume (a decision waking the agent), and in a trigger (`AgentTriggerRun.IsTrial`). The mark is set when the server starts it and never changes; the stores refuse a save that would.
- A trial suggestion and a real one are never twins: not when the agent treats an instant repeat as the suggestion it already made, not for the card's "already waiting" line.
- Text is cleaned by the core: control characters and line or paragraph separators become a space, and invisible format characters (zero-width, bidirectional marks and overrides, the byte order mark, the soft hyphen) are dropped.

## Actions of a package

<!-- snippet: samples/Examples/Package/Lessons.cs#actions -->
```csharp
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
```

`IVetoableDb` is the app's `DbContext` without its type, and `VetoableExecutionContext` says which run this is. The package
names the class in `ActionServices` (the first snippet of this page), so `AddVetoablePackage` registers the action.

They go through the normal path: suggestion, dry run, diff, approval, apply, audit, take back. But they are **people's only**:

- Never a tool of the built-in agent or MCP, and not in what `describe_model` says, whatever an agent's profile lists. They are in no default agent profile.
- Refused when the author is an agent or acts through one.
- Who may propose and approve is decided by the **named right** the action declares (`[ActionRight]`), not by the host's `CanProposeAsync` and `CanApproveAsync`. The host's approval policy can still raise the number of approvals; the strictest wins.
- Left out of the review record (only agents' suggestions are counted).
- Its name starts with the package id and a dot (`lessons.add`), and the right is required: both are checked at startup.
- **One call.** A package says its action services itself (`ActionServices`), so `services.AddVetoablePackage(new LessonsPackage())` registers everything, before or after `AddVetoable`. A host can say the same on the builder, `AddVetoable<AppDbContext>(v => v.AddPackageActions<LessonActions>("lessons"))`; saying both is one action, not a clash.
- **Short names.** A change names an entity by its short class name, so a package's entity class may not share its short name with an app entity or another package's (a package class called `Rule` or `Order` next to the app's own): the app stops at startup with a plain message and the way out (rename the class, for example `ProRule`). Otherwise the package's right would have decided who reads the app's entity.
- **Reading its rows.** The host's `CanReadAsync` has never heard of a package's own entities (`Lesson`), so for those entities only, holding the named right of one of the package's actions is the right to read them. The approver and the card use the same answer. It never widens what the host says about the app's own entities, and an agent never reads a package's rows.
- **Which run an action is in.** `VetoableExecutionContext.Mode` is `ExecutionMode.DryRun` while a suggestion or a preview is made, `ExecutionMode.Apply` at apply and `ExecutionMode.Normal` when the method is called outside Vetoable. It is supported public API, for an app's own actions as for a package's. Use it only to skip, in the dry run, something outside the database that the guards do not see: the two runs must write the same rows, or the change ends as stale. At apply the method runs before the commit, so what it does there directly has happened even when the change ends as stale. One runner applies a change at a time, so it happens once unless an attempt did not finish (a failure that passes, a cancelled request, a crash, a method slower than `ApplyLease`); then the method runs again and it happens again. The whole contract, with its tests: [`VetoableExecutionContext`](reference/execution-context.md).
- **What an action knows about its suggestion.** `VetoableExecutionContext.ChangeSetId` and `ApprovedBy` (the ids of the people whose approvals were counted) are set at apply and are null and empty in a dry run, where the suggestion does not exist yet. A value that exists only at apply must not reach a row of the diff, or the dry run and the apply write different rows and the change ends as stale (ADRs 0018 and 0021). To record the suggestion that approved a row, mark a Guid property of your entity `[VariesPerRun]` and write `exec.ChangeSetId ?? Guid.Empty`: on a row the change inserts it reads "(set when applied)" and stays out of the fingerprint, and the applied diff keeps the real id. Only a Guid that is not a key may vary. "Approved by" is that id plus the change set's own approvals, which the core keeps; do not store the people in a row. An action may also append its own audit entry inside its run (`IVetoableAuditLog.AppendAsync`); it is written in the apply's transaction and rolled back with a dry run, and the core counts only the rows the store itself sent. Put the change set id and `ApprovedBy` in its payload.
- **Describing its entities.** The card shows a package's rows by class and property names. `[Label("Lesson")]` on the entity class or on a property gives people's words; `[Technical]` on a property folds it on the card (sent flagged, openable, and in the diff and the fingerprint). A record's own name follows the usual rule (`DisplayName`, `Name` or `Title`).
- **A technical entity.** `[Technical]` on the entity class (a counter row an apply updates to serialise a cap) makes the card answer carry `isTechnical: true` on its rows, so a window may fold them; they stay in the diff and the fingerprint.
- **May this person see this suggestion?** `IVetoableVisibility.MaySeeAsync(person, changeSetId, ct)` (and `VisibleAsync` for many) is the core's one rule: the author, or someone who may approve it and sees every row it changes. Unknown ids are false, and so is any question about an assistant, also one acting for a person who sees the suggestion: the rule is about a person. Do not rebuild it from "author or may approve", which ignores row scope. `services.AddVetoableVisibility()` registers it (`AddVetoableEndpoints` does too).
- **Suggestions by instruction.** `new ChangeSetPageQuery(statuses, 50) with { InstructionSource = "lessons", InstructionId = "lesson-7" }` through `ChangeSetPages.ListPageAsync(store, query, ct)` lists the suggestions whose run used that instruction (any version), newest first. Source and id are ASCII letters, digits and `. _ : -` (at most 64 and 256), compared ignoring case; the agent drops a contributed part that is not. The built-in stores answer from an index table (`vetoable.ChangeSetInstructions`, filled at insert and by the upgrade); another store is paged and filtered in memory, slower and never wrong.
- **Listing actions.** `IActionCatalog.List()` returns `ActionListing` (name, label, description, category, whether it belongs to a package and which) for every registered action, for a package's own page. It is not a tool and not in `/meta`.
- If the package is removed, a waiting suggestion still shows and can be rejected, withdrawn or left to expire. Approving or applying it is refused in plain words: "no longer installed".

## Endpoints and console sections

<!-- snippet: samples/Examples/Package/Lessons.cs#endpoints -->
```csharp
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
```

A console section names a script and the custom element the script defines:

<!-- snippet: samples/Examples/Package/Lessons.cs#section -->
```csharp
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
```

Both are registered in `AddLessons` above (`AddVetoableEndpoints`, `AddVetoableConsoleExtension`).

- **Helpers for the endpoint.** `VetoablePackageHttp.Person(http)` is the signed-in person (null for an agent or a customer). Throw `VetoableNotFoundException` (404), `VetoableConflictException` (409), `VetoablePreconditionFailedException` (412), `VetoableForbiddenException` (403) or `VetoableException` (422) and the group answers with Vetoable's problem JSON; `VetoablePackageHttp.Problem(http, status, detail)` builds the same answer by hand. `VetoablePackageHttp.IfMatch(http, version)` checks `If-Match: "v{n}"` against a row's version (412 on a mismatch, 400 when malformed; a request without the header is not checked, so refuse it yourself if your endpoint must have one) and `ETag(http, version)` writes the header; `VetoableETag` has the tag's shape.
- **Two exceptions with "conflict" in the name.** `VetoableConflictException` is for a package's endpoint to throw (409); Vetoable never throws it. What Vetoable throws when somebody else changed a suggestion between your read and your write is `ConcurrencyConflictException` (and `VersionMismatchException` when you passed the version you saw): that is the one a host catches around its own calls to `ChangeSetService`, and the answer to it is to read again.
- `MapVetoable()` maps the endpoints under `/vetoable/lessons/...` in a group the core guards: a signed-in person is required (an agent's token is not one), a write needs the console's request header, the staff policy applies, and what the endpoint throws becomes a problem in Vetoable's words. Where the endpoint needs a right, it asks `CanAsync`; `If-Match` on its own rows is the package's to do.
- A console section is a same-origin module (a path on this site) that defines a custom element. `/meta` lists it, in `extensions`, **only for people who have its right**; the console shows it in the nav (`main` beside the Inbox, `admin` under the line), imports the module once and shows the element. A module from another site is refused. The server checks rights on every request: the nav is only a view.
- **A script inside the package.** Instead of `Script` (a path the host must serve), a section can say `ScriptAssembly` and `ScriptResource`: an embedded `.js` resource (at most 1 MiB). The core serves it with the console's own files at `/vetoable/ui/ext/<id>/<hash>/module.js` (immutable) and `/vetoable/ui/ext/<id>/module.js` (revalidated), for anyone, as the core's bundle is: it is code, not data, and every window still reads its data through the API as the person. `/meta` gives that path as `script`. Only a registered section's id selects the bytes; a request names no file.
- No core window is patched. What a card must show (the Trial badge, the lessons used, a rule approval) is core data shown by the core's windows.
- **The card slot.** The card answer carries `instructions`: the `{source, id, version}` of the added instructions the run used, never their text. A console section may say `CardSource` (its source id, normally its package id) and `CardElement` (a custom element the same module defines). A card whose instructions include that source shows that element, inside the card, with the attribute `change-id` and the property `refs`; the element says "Used 1 lesson" however it likes and shows only what the server already sent. **With no such section installed**, More details says one neutral line, "Made with 2 added instructions (lessons).", naming the source and never the ids or the text; with no instructions the card shows nothing.

## What a package already stands on

These exist and are enough; they are part of the extension surface and are not removed without a new seam version:

- `IVetoableEventHandler`: events, at least once, in order per change set.
- `IApplyClaims`, the optional interface of a store that lets one runner at a time apply a suggestion ([ADR 0032](adr/0032-one-apply-runner.md)); `ApplyClaimsContractTests` is what a store must keep. A store that wraps another one forwards it (see "Wrapping the store" below).
- `OutboxMessage.ChangeSetId` on effects raised during an apply.
- `VetoableExecutionContext`: `Mode`, `ActingAs`, `ChangeSetId` and `ApprovedBy` ([reference](reference/execution-context.md)).
- `ChangeSetService.PreviewAsync`: the checked dry run, with nothing stored.
- `ChangeSetPageQuery` with `ActionName`, `AnyRecord`, the window and `ExcludeTrial`.
- `ISensitiveValues`: masking reasons.
- `VetoableBuilder.AddActions<T>()`: ordinary `[AgentAction]` methods from any assembly.
- `IAgentConversationStore` with its open `Kind`.
- `IChangeSetStore`, decorated (see "Wrapping the store" below), and the limits of questions, `AgentChatOptions.Questions` ([reference](reference/question-limits.md)).

## Wrapping the store

The adapter's store (`EfChangeSetStore<TContext>`) is internal: you cannot write `new EfChangeSetStore<AppDbContext>(...)`.
To put your own code around the store (count writes, add a trace, refuse something), decorate the `IChangeSetStore`
registration that `AddVetoable` made, after `AddVetoable`:

<!-- snippet: tests/Vetoable.Blazor.Tests/StoreDecoratorTests.cs#decorate-store -->
```csharp
var made = services.Last(d => d.ServiceType == typeof(IChangeSetStore));
services.Replace(ServiceDescriptor.Singleton<IChangeSetStore>(sp => wrap(
    made.ImplementationInstance as IChangeSetStore
    ?? (IChangeSetStore)(made.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, made.ImplementationType!)))));
```

`wrap` is your own function from the adapter's store to yours, for example `inner => new MyStore(inner)`. These are the lines
of `StoreDecoratorTests`, in a test project that sees no internals of Vetoable, and those tests prove what follows.

- **Forward everything the inner store answers, not only `IChangeSetStore`'s methods.** The core asks the registered store
  whether it is also an `IAuditChainHeads`, an `IStoredCopies`, an `IInstructionIndex` and an `IApplyClaims`. A decorator that implements only
  `IChangeSetStore` is not refused; the checks are skipped without a word: the audit verification no longer sees a chain
  whose last entries, or the whole chain, were removed (heads), nor a column that no longer says what the stored suggestion
  says (copies), and a list filtered by instruction is paged in memory. So implement these and hand each call to the
  inner store when it is one (answer "no head" and "no problems" when it is not).
- **`IApplyClaims` is the one whose loss is said out loud.** Without it two applies of one suggestion can overlap again and an
  action's method can run twice at apply ([ADR 0032](adr/0032-one-apply-runner.md)). With background work on, Vetoable warns
  at startup (the log and `/health`) and the settings page says "One runner applies a suggestion at a time: No". Forward all
  four of its methods to the inner store.
- **Forward `SourceId` too.** It is a default member of the interface, so a decorator that does not write it gets a value of
  its own per instance, and the events stream then treats your store as another audit log than the adapter's.
- **Forward the methods that have a default** (`CountSuggestionsAsync`), or the review record is counted page by page.
- **Not everything passes through it.** The stored questions and their audit entries (the adapter's question store) and a
  package's own audit entries (`IVetoableAuditLog.AppendAsync`) are written by the adapter directly, in the transaction they
  belong to. A decorator sees every suggestion and every decision, not those.
- A decorator is as trusted as the store: one that drops or changes a write breaks what Vetoable promises.

## A complete example

<!-- example: samples/Examples/Package -->

The Lessons package of this page inside a small app. It is the app in
[`samples/Examples/Package`](../samples/Examples/Package), and CI runs it with the commands below. The package is the file
`Lessons.cs`, quoted piece by piece above; a real package is a library of its own. The app is the rest: a shop with one
action of its own, `stock.add`, and the built-in assistant. People are signed in by the README's trial sign-in
(`TrialSignIn.cs`, [README](../README.md), Development only): whoever names themselves in the header `X-Trial-User` is that
person, with the role `staff`. A real app uses its own sign-in.

| Person | What the host says |
|---|---|
| Priya | staff; asks the assistant |
| Marcus, Nora | approvers, and the two who hold `lessons.manage` |
| Sam | an approver of the app's own actions, without `lessons.manage` |
| Jordan | the auditor |

`Shop.cs`, the app's `DbContext` and its action:

<!-- snippet: samples/Examples/Package/Shop.cs -->
```csharp
using Microsoft.EntityFrameworkCore;
using Vetoable;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Stock { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>Your own business code. The attribute makes the method something the assistant may suggest, never do.</summary>
public sealed class StockService(ShopContext db)
{
    [AgentAction("stock.add", Label = "Restock", Description = "Add units to the stock of a product")]
    public async Task Add(int productId, int quantity, CancellationToken ct = default)
    {
        if (quantity is < 1 or > 1000) throw new BusinessRuleException("A restock is 1 to 1000 units.");   // your rule: the assistant gets these words
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Stock += quantity;
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file. The package is one line, `AddLessons()`; `MapVetoable()` maps its endpoints with the core's:

<!-- snippet: samples/Examples/Package/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Vetoable.Agent;
using Vetoable.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<StockService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<StockService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

builder.Services.AddSingleton<IChatClient, StandInModel>();   // your model goes here
builder.Services.AddVetoableAgent();

builder.Services.AddLessons();   // the package: everything in Lessons.cs, in one call

builder.Services.AddAuthentication();   // always: app.UseAuthentication() needs it in every environment
if (builder.Environment.IsDevelopment())   // the trial sign-in itself: never in production
    builder.Services.AddAuthentication("trial").AddScheme<AuthenticationSchemeOptions, TrialSignIn>("trial", null);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment())
    app.MapGet("/trial/{name}", (string name, HttpContext http) =>
    {
        http.Response.Cookies.Append("trial-user", name);   // then open /vetoable in the same browser
        return Results.Redirect("/vetoable");
    });
app.MapVetoable();          // the API, under /vetoable/, with the package's endpoints under /vetoable/lessons/
app.MapVetoableConsole();   // the page people use: /vetoable

app.MapGet("/products", (ShopContext db) => db.Products.AsNoTracking().ToListAsync());   // the app's own page: what is in the database now

using (var scope = app.Services.CreateScope())   // makes the app's tables and two products, once; the package's tables are made when the host starts
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Stock = 5 }, new Product { Name = "Lamp", Stock = 2 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`. The host says who holds the package's right; until it does, nobody has it:

<!-- snippet: samples/Examples/Package/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": {
    "Approvers": ["marcus", "nora", "sam"],
    "Auditors": ["jordan"],
    "Rights": { "lessons.manage": ["marcus", "nora"] }
  }
}
```

The stand-in for a model (`StandInModel.cs`) understands "add N to product P". It is not a model: it repeats the guidance it
was given for `stock.add`, so you can see that the text of a lesson arrived.

Run it from a clone of the repository:

```bash
cd samples/Examples/Package
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`LESSON=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

**The package is installed.** In a second terminal, `/meta` tells Marcus that the package is there, that the right is his,
and which console section it brings. Priya gets the same package, without the right and without the section:

```bash
curl -s http://localhost:5178/vetoable/meta -H "X-Trial-User: marcus"
# ... "rights":{"lessons.manage":true, ... "seam":1,"seamLevel":3,"packages":[{"id":"lessons","name":"Lessons","version":"1.0.0","features":["lessons"],"rights":["lessons.manage"]}],
# "extensions":[{"id":"lessons","title":"Lessons","group":"admin","script":"/vetoable/ui/ext/lessons/<hash>/module.js","element":"lessons-page","right":"lessons.manage","cardSource":"lessons","cardElement":"lessons-used"}]}
curl -s http://localhost:5178/vetoable/meta -H "X-Trial-User: priya"
# ... "rights":{"lessons.manage":false, ... "packages":[{"id":"lessons", ... "extensions":[]}
curl -s -o /dev/null -w '%{http_code}\n' http://localhost:5178/vetoable/ui/ext/lessons/module.js
# 200
```

The last command is the section's script, `lessons.js`, served by the core from the package's assembly. What the script
does in a browser is not run by CI.

**A package action is a suggestion like any other, decided by the named right.** Priya does not hold `lessons.manage`, so
she cannot suggest a lesson. Marcus can; the table `vetoable.lessons_Lessons` was made when the app started:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"lessons.add","arguments":{"action":"stock.add","text":"Restock in boxes of 10."}}'
# {"title":"Forbidden","status":403,"detail":"priya may not propose lessons.add.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: marcus" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"lessons.add","arguments":{"action":"stock.add","text":"Restock in boxes of 10."}}'
# {"id":"<id>","action":"lessons.add","status":"Pending","author":"marcus","initiator":"Human","requiredApprovals":1,"approvals":0, ...
# ... "entity":"Lesson" ... "field":"Action","before":null,"after":"stock.add" ... "label":"About" ...
# ... "field":"Edition" ... "isTechnical":true ... "field":"MadeUnder","before":null,"after":"(set when applied)" ... "entityLabel":"Lesson" ...
LESSON=<the "id" in the answer above>
```

The diff shows the package's row in people's words (`[Label]`), its counter folded (`[Technical]`), and "(set when
applied)" for the field the action fills from `VetoableExecutionContext.ChangeSetId` (`[VariesPerRun]`).

Sam approves the app's own actions, but the host's list of approvers is not asked about a package action: without the
named right the suggestion does not exist for him. Marcus asked for it, so he cannot approve it. Nora holds the right:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$LESSON/approve -H "X-Trial-User: sam" -H "X-Vetoable-Request: 1"
# ... "status":404,"detail":"There is no such change, or you may not see it." ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$LESSON/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# {"title":"Forbidden","status":403,"detail":"The author may not decide on own ChangeSet.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$LESSON/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":1 ... "field":"MadeUnder","before":null,"after":"<the id of this suggestion>" ...
```

**The package's own endpoint** lists the lessons for the people who hold the right. It is inside the core's guards:
without a sign-in it answers 401, before the package's code runs.

```bash
curl -s http://localhost:5178/vetoable/lessons/list -H "X-Trial-User: marcus"
# [{"id":1,"action":"stock.add","text":"Restock in boxes of 10.","off":false,"edition":1}]
curl -s http://localhost:5178/vetoable/lessons/list -H "X-Trial-User: priya"
# {"title":"Forbidden","status":403,"detail":"Lessons are for the people who manage them.","code":"forbidden", ...
curl -s -o /dev/null -w '%{http_code}\n' http://localhost:5178/vetoable/lessons/list
# 401
```

**The assistant gets the lesson, and the suggestion records that it did.** Priya asks for a restock. The stand-in model
repeats its guidance; the suggestion carries the source, id and version of the lesson, never its text:

```bash
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations -H "X-Trial-User: priya" -H "X-Vetoable-Request: 1"
# {"id":"<conversation>","audience":"staff","agent":"agent:assistant", ...
CHAT=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations/$CHAT/messages -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"clientMessageId":"1","text":"add 20 to product 1"}'
# ... "name":"stock_add" ... "kind":"change-ref" ... "changeSetId":"<id>" ...
# ... "text":"I suggested it. A person has to approve it before anything changes. Guidance I was given: Restock in boxes of 10." ...
RESTOCK=<the "changeSetId" in the answer above>
curl -s http://localhost:5178/vetoable/changesets/$RESTOCK -H "X-Trial-User: marcus"
# ... "action":"stock.add","status":"Pending","author":"priya via agent:assistant" ... "instructions":[{"source":"lessons","id":"lesson-1","version":1}] ...
```

**The package changes its own row and writes its own audit entry.** Marcus switches the lesson off through the package's
endpoint. A write needs the header `X-Vetoable-Request`, as every write of the console does; `If-Match` names the row as he
saw it, and a second try with the same value is refused:

```bash
curl -s -X POST http://localhost:5178/vetoable/lessons/1/off -H "X-Trial-User: marcus" -H 'If-Match: "v1"'
# {"title":"Forbidden","status":403,"detail":"Send the header X-Vetoable-Request: 1 with every write that is not authenticated by a Bearer token.", ...
curl -s -X POST http://localhost:5178/vetoable/lessons/1/off -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1" -H 'If-Match: "v1"'
# {"id":1,"off":true,"edition":2}
curl -s -X POST http://localhost:5178/vetoable/lessons/1/off -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1" -H 'If-Match: "v1"'
# {"title":"Precondition Failed","status":412,"detail":"This changed since you saw it (version 1, now 2); nothing was done.","code":"version-mismatch", ...
curl -s -X POST http://localhost:5178/vetoable/lessons/9/off -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# {"title":"Not Found","status":404,"detail":"There is no such lesson.","code":"not-found", ...
```

The entry is in the history of the suggestion that made the lesson, after the core's own entries, with the package's
sentence. Jordan, the auditor, checks the whole log: the package's entry is hashed and verified like every other.

```bash
curl -s "http://localhost:5178/vetoable/audit?changeSet=$LESSON" -H "X-Trial-User: marcus"
# ... "event":"Proposed","actor":"marcus" ... "event":"Approved","actor":"nora" ... "event":"Applied","actor":"nora" ...
# ... "event":"lessons.LessonSwitchedOff","actor":"marcus" ... "sentence":"The lesson this suggestion added was switched off.","package":"Lessons" ...
curl -s http://localhost:5178/vetoable/audit/verify -H "X-Trial-User: jordan"
# {"intact":true,"checked":5,"firstBroken":null,"problems":[],"entries":[]}
```

With the lesson off, the next run of the assistant gets no guidance and its suggestion names no instruction:

```bash
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations/$CHAT/messages -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"clientMessageId":"2","text":"add 30 to product 2"}'
# ... "changeSetId":"<id>" ... "text":"I suggested it. A person has to approve it before anything changes. I was given no guidance." ...
LATER=<the "changeSetId" in the answer above>
curl -s http://localhost:5178/vetoable/changesets/$LATER -H "X-Trial-User: marcus"
# ... "action":"stock.add","status":"Pending" ... "instructions":[] ...
```

What CI proves about this page beyond the commands, with the public API only (`samples/Examples.Tests`): a database stamped
with the package's schema version 1 gets the step's column at the next start; `VetoableSeam.Require` stops a package built
for another version with a plain message; saying the action both ways is one action, listed by `IActionCatalog.List()`;
and every id this page calls reserved is refused as a package id. What each bullet of the sections above says in detail
(the seat belt for a step's SQL, the limits of contributed text, the people-only rule for package actions, the card slot)
is proved by the core's own tests, which see internals.

## Coming

Designed in the ADR for core 0.2, not built yet: a way to approve by a written rule (the core decides when one is allowed and checks it again at apply); a handler that only previews; service principals; an idempotency key for proposals; proposal limits counted from the store; and health notes from a package.
