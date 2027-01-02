# Vetoable docs: every page

Vetoable is change control for AI agents in .NET applications on EF Core: an assistant or a person suggests a change, the
app dry-runs it through its own code, people see a diff and approve, Vetoable applies exactly what was approved, keeps a
log, and lets people take an applied change back. It needs .NET 10 or later and EF Core 10 or 11 and is a preview, not for production yet.

Start with the [README](../README.md): prerequisites, install, the first approved change in about ten minutes.

## Questions, each answered with a complete example that CI runs

| Page | What it answers |
|---|---|
| [Human approval for AI agent database writes in .NET](questions/human-approval-for-ai-agent-database-writes-in-dotnet.md) | How an assistant suggests a change to data and a person approves it before anything is written. |
| [Dry run / preview an EF Core change before SaveChanges is committed](questions/dry-run-preview-ef-core-change-before-savechanges.md) | How to see what a method would write, row by row, with nothing stored. |
| [Audit log and undo for changes made by an AI agent](questions/audit-log-and-undo-for-ai-agent-changes.md) | Who asked, who approved, what was applied; how to check and export the log; how to take a change back. |
| [MCP server for an EF Core app with approval](questions/mcp-server-for-ef-core-app-with-approval.md) | How any agent over MCP gets tools that only suggest, and where people approve. |
| [Two-person approval (maker-checker) for data changes in ASP.NET Core](questions/two-person-approval-maker-checker-aspnet-core.md) | How a change needs two different people, and the asker never approves their own. |

## Recipes

| Page | What it covers |
|---|---|
| [Actions that send email, call another service or enqueue background jobs](recipes/side-effects.md) | What the dry run takes back and what it cannot; planning effects with the outbox; skipping something in the dry run. |
| [Recipe: keep your outbox](recipes/app-outbox.md) | An app that already has its own outbox (eShop, MassTransit) keeps it under Vetoable. |

## Configure

| Page | What it covers |
|---|---|
| [Who can do what](who-can-do-what.md) | Who is staff, who asks, who approves, who reads the log: from your roles, groups or users table. |
| [Glossary](glossary.md) | The words people see (suggestion, approve, take back) next to the words in the API and in C#. |
| [What is in the free core and what is planned for Pro](free-core-and-pro.md) | What is in the MIT core today, and what a later paid package is planned to hold. |

## Reference

| Page | What it covers |
|---|---|
| [`vetoable.json` reference](reference/vetoable-json.md) | Descriptions, hidden and sensitive fields, actions, assistant profiles, hosts an action may read. |
| [`VetoableExecutionContext`](reference/execution-context.md) | What an action can ask about its run: dry run or apply, for whom, which suggestion. |
| [Limits of questions about a suggestion](reference/question-limits.md) | The caps on asking the assistant about a suggestion, and where the host sets them. |
| [The windows](reference/windows.md) | The console, the inbox, the bell and the assistant in your own pages; React and Blazor wrappers. |
| [Extending Vetoable](extending.md) | The public extension points for a package: rights, tables, audit entries, actions, endpoints, console sections. |

## Limits and trust

| Page | What it covers |
|---|---|
| [Limits: what is caught and what is not](limits.md) | The network guard, the command guard, shapes that cannot be shown, what the log's check finds and what it cannot. |
| [Compatibility](compatibility.md) | Which kinds of app Vetoable was really tried with, and the verdict for each. |
| [Supply chain](supply-chain.md) | How to trust a package: what each one carries and what you can check. |
| [OpenSSF Best Practices](openssf-best-practices.md) | Draft answers for the OpenSSF badge, with the evidence in the repository. |
| [Shape matrix](architecture/shape-matrix.md) | Every way data can change or leak during a run, and the decision for each. |

## For maintainers

| Page | What it covers |
|---|---|
| [Publication day checklist](release/publish-checklist.md) | The owner's steps to publish a version. |

## Decisions (ADRs)

Why Vetoable works the way it does. Each is a short record of one decision.

| ADR | Decision |
|---|---|
| [0001](adr/0001-changeset-core.md) | The suggestion (a change set) and the states it moves through. |
| [0002](adr/0002-deterministic-replay.md) | The apply replays the dry run's time and ids, and the diff is complete. |
| [0003](adr/0003-allow-lists-and-one-exit.md) | Allow-lists instead of deny-lists, and one way out to the assistant. |
| [0004](adr/0004-relational-diff-transaction-boundary.md) | The diff of relational data, and the transaction as the boundary of a run. |
| [0005](adr/0005-lifecycle-and-events.md) | Retries, expiry, events and the delivery of effects. |
| [0006](adr/0006-row-scope.md) | Row scope: an assistant never reads or changes a row its person could not. |
| [0007](adr/0007-agent-loop.md) | The built-in assistant's loop. |
| [0008](adr/0008-events-to-chat-and-triggers.md) | Events of a suggestion reach people and assistants; triggers. |
| [0009](adr/0009-undo.md) | Taking a change back is a new suggestion. |
| [0010](adr/0010-approvals-api-for-people.md) | The approvals API and pages for people. |
| [0011](adr/0011-one-line.md) | One line in, one line out: the app's own code is not touched. |
| [0012](adr/0012-no-http-in-a-run.md) | No HTTP call leaves a run. |
| [0013](adr/0013-agent-framework-approval-bridge.md) | A bridge to Microsoft Agent Framework approval requests. |
| [0015](adr/0015-http-api-contract.md) | The HTTP API is a written contract. |
| [0016](adr/0016-data-for-the-windows.md) | The data the windows need lives in the library. |
| [0017](adr/0017-shared-events-stream.md) | One live stream of everything a person may see. |
| [0018](adr/0018-nothing-leaves-a-run.md) | Nothing leaves a run: the network guard. |
| [0019](adr/0019-what-the-eshop-trial-changed.md) | What a trial on a real shop app changed. |
| [0020](adr/0020-agent-results-and-proposal-limits.md) | Large tool results, the history window and the assistant's limits. |
| [0021](adr/0021-values-that-differ-every-run.md) | Values that differ on every run. |
| [0022](adr/0022-names-before-v0-1.md) | The names in the API and the words people see. |
| [0023](adr/0023-ask-about-a-suggestion.md) | Asking the assistant about a suggestion. |
| [0024](adr/0024-the-agent-learns-from-reviews.md) | The review record, and learning from people's reviews. |
| [0025](adr/0025-vetoable-upgrades-its-own-tables.md) | Vetoable upgrades its own tables. |
| [0026](adr/0026-free-core-and-pro.md) | Free core and Pro, and the extension points between them. |
| [0027](adr/0027-owned-types-and-shapes-we-cannot-show.md) | Owned types are fields of their owner; shapes that cannot be shown. |
| [0028](adr/0028-fields-the-app-stamps-on-every-save.md) | Fields the app stamps on every save. |
| [0029](adr/0029-evidence-formats-version-2.md) | The formats of the evidence: fingerprint, log chain, approvals. |
| [0030](adr/0030-settings-in-one-place.md) | Every setting in force, in one read-only place. |
| [0031](adr/0031-packages-that-need-no-adapter.md) | Packages that need no data adapter do not depend on one. |
| [0032](adr/0032-one-apply-runner.md) | One runner applies a suggestion at a time; a direct side effect repeats only after a failure. |
| [0033](adr/0033-read-only-for-assistants.md) | Read-only for assistants holds for every suggestion of an assistant, not only for direct edits. |
| [0034](adr/0034-neutral-evidence-package.md) | `Vetoable.Evidence` (netstandard2.0): the diff model, fingerprint, audit chain, value text and the tables' write side, shared with adapters on .NET Framework and EF6. |

Also in the repository: [`llms.txt`](../llms.txt), a plain-text map of these pages for coding assistants; the
[JSON schema](../schema/vetoable.schema.json) of `vetoable.json`; the [OpenAPI document](../openapi/vetoable.json) of the HTTP
API; and the runnable examples under [`samples/Examples`](../samples/Examples).
