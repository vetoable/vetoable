# `VetoableExecutionContext`: what an action can ask about its run

Vetoable runs an action's method in a dry run and again at apply, and your own pages may call the same method with no
Vetoable around it. `VetoableExecutionContext` (namespace `Vetoable.EntityFrameworkCore`) tells the method which of the
three it is in, and for whom. It is supported public API for the app's own actions and for [packages](../extending.md).

`AddVetoable<TContext>()` registers it, one per scope. Take it in the constructor of the action's class, next to your
`DbContext`. It is the same object you get as `IVetoableOutbox`.

| Member | In a dry run | At apply | Outside Vetoable |
|---|---|---|---|
| `Mode` | `ExecutionMode.DryRun` | `ExecutionMode.Apply` | `ExecutionMode.Normal` |
| `ActingAs` | the one who asked (`.Subject` is the person behind an assistant) | the same one, never an approver | `null` |
| `ChangeSetId` | `null`: the suggestion does not exist yet | the suggestion's id | `null` |
| `ApprovedBy` | empty | the ids of the people whose approvals were counted | empty |

All four are read-only for your code.

## `Mode`

A dry run is what happens when a suggestion is made (by a person, the built-in assistant or an MCP tool) and when code asks
for a preview (`ChangeSetService.PreviewAsync`): the method runs inside a transaction that is rolled back. At apply the
method runs again and its rows are kept only if they are exactly the approved ones. `Normal` is every other call: your own
page or job, in an ordinary scope, where your own `SaveChanges` saves.

The one good use is to skip, in the dry run, something outside the database that the guards do not see:

<!-- snippet: samples/Examples/SideEffects/Shop.cs#mode -->
```csharp
// Last resort, for something the guards do not see and that cannot wait for a handler: skip it in the dry run.
// At apply this line runs before the commit, so it also happens when the suggestion ends out of date.
if (run.Mode != ExecutionMode.DryRun)
    await File.AppendAllTextAsync("price-changes.txt", $"{product.Name}: {price}{Environment.NewLine}", ct);
```

The rules, each of them a test (`ExecutionModeTests`):

- `Mode` is set before the action's class is made, so a constructor reads the same value as the method.
- At apply the method runs before Vetoable knows whether the result is kept. When the data moved while the suggestion
  waited, it ends out of date and its rows are rolled back, but the method has run in `Apply` mode.
- A write through another database connection is not part of the dry run's transaction. Without the check on `Mode` a job
  queued that way stays queued after the dry run.

And two that follow from how a run works:

- The two runs must write the same rows. If the method writes one thing in `DryRun` and another in `Apply`, the suggestion
  ends out of date and nothing is applied. Use `Mode` for what is outside the database, never to choose what is saved.
- A method can run more than once in the same mode: a preview and a suggestion are two dry runs, and an apply that did
  not finish is run again (it failed for a passing reason and is tried again, the request was cancelled, the app stopped in
  the middle, or the method was still running when its claim ran out). Something done directly at apply can therefore
  happen twice after such a failure. It does not happen twice otherwise: one runner applies a suggestion at a time, and a
  second request or the background apply that comes meanwhile runs nothing
  ([ADR 0032](../adr/0032-one-apply-runner.md)).

For email, calls to other services and jobs, plan an effect instead and let a handler deliver it after the commit:
[Actions that send email, call another service or enqueue background jobs](../recipes/side-effects.md).

## `ActingAs`, `ChangeSetId`, `ApprovedBy`

- `ActingAs` is the one the change is made for: the person who asked, also when an assistant asked for them
  (`run.ActingAs?.Subject.Id` is that person's id). It is the same in the dry run and at apply. Use it where a row records
  who made the change ([Limits](../limits.md#interceptors-and-entities-that-stamp-time-or-user)).
- `ChangeSetId` and `ApprovedBy` exist only at apply. A value that exists only at apply must not reach a row of the diff, or
  the two runs write different rows and the suggestion ends out of date. How to record them anyway:
  [Extending Vetoable](../extending.md#actions-of-a-package).
