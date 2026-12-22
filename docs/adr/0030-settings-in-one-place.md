# ADR 0030: Every setting in force, in one place (step 1: read-only)

Status: accepted (2026-12-19) as the owner's decision. Spec first: this ADR and `openapi/vetoable.json`, then the code. It adds one endpoint, one closed right and one console section to the free core. It is additive and for hosts ([ADR 0026](0026-free-core-and-pro.md) point 32): `VetoableSeam.Additive` is not raised, because no package builds on it; `settings` becomes a reserved package id.

## Context

What Vetoable does in an app is decided in six places: code (`AddVetoable(v => ...)`, `MapVetoableConsole(o => ...)`, the agent's and background options), attributes on the app's classes, `vetoable.json`, the configuration (`Vetoable:Approvers` and the other lists), the app's authorization policies, and Vetoable's own defaults and fixed numbers. Nobody can see them together. An owner who asks "who can approve a refund, and how many approvals does it need?" has to read code. What the startup checks found (`VetoableHealth`: warnings, notes, advice) is only in the log.

## Decision

### 1. One read: `GET /vetoable/settings`

Mapped by `MapVetoable()` with the rest (`MapVetoableSettings()` on its own); `/meta` reports the feature `settings` and `can.viewSettings`. It reads what is in force in this process and returns it. It changes nothing and stores nothing: no table, no schema step.

### 2. A closed right of its own

`IVetoableAuthorizer.CanViewSettingsAsync(person, ct)`, with the shape of its siblings ([ADR 0016](0016-data-for-the-windows.md) §3): default **false**, only a person acting alone (never an agent, never a person through an agent, never a customer). The built-in authorizers read the ids in `Vetoable:SettingsViewers`; the ASP.NET Core one asks the policy `vetoable:settings` first when the host defines it. In both built-in authorizers **a person who may administer (`CanAdministerAsync`) may also view settings**. A host's own authorizer that does not override the member answers false. Without the right the endpoint answers as the other Admin endpoints do: 401 for nobody or an agent's token, 403 for a signed-in person without the right (and for a person who is not staff). 
**What the right reveals.** Said plainly: a holder of this right reads a map of the system. The page names every entity of the app and every field that carries a mark (hidden, sensitive, read-only, stamped), **including entities and fields this person may not read** as data; it shows who is on each access list (the approvers, the auditors, the sensitive readers, the admins), which policies decide what, which hosts an action may read over HTTP, and whether a guard is weak in this setup. None of it is a value of the app's data, and all of it helps someone who wants to get around the controls. That is why the right is closed by default, is given by name, never comes through an agent, and is not implied by any right but administering.

### 3. The answer is for people

Not a dump of option classes. `attention` first (what the startup checks found: `warning`, `advice`, `note`, and `degraded`), then groups in a fixed order, each with items and, where a group is about many things of one kind, sections (one per action, per entity, per agent profile, per console):

| Group id | Title | Holds |
|---|---|---|
| `approvals` | Who approves | who may approve and suggest (a list, a policy, or the app's own code); the approval policy; self-approval in Development; applying after the last approval; per action: approvals needed, kind, expiry, its own policy or right |
| `visibility` | Who can see what | per entity: the row rule (the app's rule, every row said in code, nothing declared); whether every entity must have one; who reads what; the closed rights and their lists or policies; whether an agent is told why a suggestion was rejected |
| `agents` | Agents | profiles (what each may suggest and read), run limits, proposal limits and windows, question limits, the agent ids of the staff chat, the customer chat and MCP |
| `cards` | Data shown on cards | per entity and field: hidden, read-only for agents, sensitive, direct edit, stamped, technical; the currency |
| `guards` | Guards | hosts an action may read over HTTP, declared triggers, `AcceptWeakGuard`, what the startup check of the guards found |
| `background` | Background work | on or off, attempts, lease, interval, batch, apply attempts, how long one instance holds an apply ([ADR 0032](0032-one-apply-runner.md)), the fixed waits between tries |
| `console` | Console and API | per console: title, read-only, how opening the page is decided, anonymous or not; what is mapped; the limits of the live stream; page sizes |
| `versions` | Versions | library, API and schema versions, `UpgradeTables`, the seam numbers, installed packages, which `vetoable.json` was loaded, the environment |

Every item carries:

- `id`: stable, so a later step can name the setting it changes;
- `label` and `value`: plain words; a list also comes as `values`, capped at 20, with `more` (how many were left out: "and 7 more");
  a person on an access list is shown by the name the host gives (`IVetoablePeople`) with the id beside it, "Nora Lind (nora)", else by the id alone; names are looked up only for the entries shown, never more than 20;
- `source`: where the value comes from: `code`, `attribute`, `vetoable.json`, `appsettings` (the configuration), `policy`, `default`, `fixed`;
- `protects`: true only when changing it could let something be applied with less approval or be seen more widely (approvers and every other right, self-approval, row scope, expiry, the approval policy, an agent's profile, guards, hidden and sensitive fields, who opens the console). The limits of an agent's run, of its suggestions, of questions and of open streams are about cost and availability: they are not marked.

Where the app's policy decides a closed right and the configuration also holds that right's list, one more line says the list is ignored while the policy exists.

Self-approval in Development and applying after the last approval are options of the whole app, so they are shown once, with the group, not repeated under every action.

There is no way to edit anything in the answer or the page.

### 4. What is never returned

Only Vetoable's own settings. No connection string, key, token or model API key; nothing of the configuration but the `Vetoable:` lists named above; no policy's requirements (only that a policy with that name decides); nobody's claims. A delegate or lambda (a row scope, `AuthorizeWith`, `Partition`, a custom `IApprovalPolicy` or `IVetoableAuthorizer`) is shown as "set in code" and **never invoked for the page**. Free text a host gave an agent (`Instructions`) is shown as "set in code", not as text. User ids (and names) in the access lists are shown: only a holder of the settings right reads the page. "Needs attention" gets each finding as the page may say it: where the log's text holds an address an action tried to reach or the place of a file, the page gets a fixed sentence without it, and a test fails when a finding of Vetoable's own carries an exception's type name or a file path. A host or a package can add a warning of its own (`VetoableHealth.WarnOnce`): its words are its own. A test plants a secret-looking connection string and API key in a fully configured host and finds neither in the JSON.

### 5. The console

A new Admin section, "Settings", at `#/admin/settings` (`<vetoable-settings>`), shown only when the feature is mapped and `can.viewSettings`. "Needs attention" on top; "Needs attention" is always open; each group is folded until a person opens it (the filter opens the groups that hold a match); a filter box; a setting that protects approvals carries a quiet label ("protects approvals") and the page says once that such settings are changed in the app's code or configuration.

### 6. How the server knows

Most of it is already a singleton (`VetoableOptions`, `AgentProfiles`, `DatabaseDeclarations`, `RowScopes`, `VetoableHealth`, the background, agent and tool options). Three things were not kept and now are, for reading only: which kind of row rule an entity has (`RowScopes` records it when it is declared, so the page never calls the rule), what the model's declarations are and where each was said (`VetoableSetup`, built once from the EF model, attributes and `vetoable.json`), and the options of `MapVetoableConsole` and `MapVetoableEvents` (endpoint metadata, as `/meta` already reads features: an immutable copy of the values taken at mapping, never the options object or the host's rule, so nothing that reads metadata can reach what the console decides with).

## Limits (written, tested where they can be)

- It shows this process. Another instance started with other code or configuration shows its own.
- A custom `IApprovalPolicy` or `IVetoableAuthorizer` is named, not explained: the page cannot say what code decides.
- The access lists are the configuration's values now; the default authorizer read `Vetoable:Approvers` when it was made (a restart applies a change, as before).
- Of the loaded `vetoable.json` only the file's name is shown; where it lies is in the startup log.

## Next (not in this step)

- Changing any setting from the console.
- Storing settings in the database.
- The rights `settings.manage`, `settings.propose`, `settings.approve`.

The answer is shaped for that step: an item has an `id`, and `editable` and `changedBy` can be added to an item without breaking a reader of this one.
