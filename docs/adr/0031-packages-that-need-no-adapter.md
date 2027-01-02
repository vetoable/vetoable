# ADR 0031: Packages that need no data adapter do not depend on one

Status: accepted (2026-12-20) as the owner's decision, before the first publication (0.1.0-preview.1). Spec first: this ADR, then the move. No behaviour changes: nine public types change assembly and namespace. `VetoableSeam.Breaking` and `VetoableSeam.Additive` are **not** raised ([ADR 0026](0026-free-core-and-pro.md) point 33). Amended by [ADR 0034](0034-neutral-evidence-package.md): `Vetoable.Evidence` (netstandard2.0) is on the neutral list, below `Vetoable.Abstractions`.

## Context

`Vetoable.EntityFrameworkCore` is the EF Core adapter: the dry run in a transaction, the diff from the change tracker, the stores, the tables. After the launch there will be other adapters (EF6 first). A package that does not talk to a database must then work with any of them.

Before this ADR `Vetoable.Mcp` referenced `Vetoable.EntityFrameworkCore`, and `Vetoable.Agent`, `Vetoable.AspNetCore` and `Vetoable.Blazor` got the adapter through it. The reason was a few types that say nothing about a data store but lived in the adapter's project and namespace. Where a published type lives is hard to change later: a move is a breaking change for every app that names it. So the boundary is set now.

## Decision

### 1. The rule

A package is **neutral** or it **needs the adapter**; every project under `src/` and every packed package is on one of the two lists.

- Neutral: `Vetoable.Abstractions`, `Vetoable.Core`, `Vetoable.Mcp` (and `Vetoable.Cli`, `Vetoable.Analyzers`, which reference no Vetoable project). A neutral package does not depend on `Vetoable.EntityFrameworkCore` or on any package with `EntityFramework` in its id (EF Core, a provider, EF6), itself, through another project, or through somebody else's package. No public type of a neutral package is in an adapter's namespace.
- Needs the adapter, for now: `Vetoable.Agent`, `Vetoable.AspNetCore`, `Vetoable.Blazor` (§4). Each of the first two says so in its own project file; it does not get the adapter through another package.
- A type that says nothing about a data store lives in `Vetoable.Abstractions` (contracts, attributes, records) or `Vetoable.Core` (the engine that needs no store), in the namespace `Vetoable`. The adapter keeps what reads or writes through EF Core.
- New public API follows the repository's spec-first rule: the ADR that says where a type lives comes with the change that adds it.

### 2. What moved

All to `Vetoable.Core`, namespace `Vetoable`, from `Vetoable.EntityFrameworkCore` (assembly and namespace) unless said otherwise:

| Type | Why it is neutral |
|---|---|
| `ActionRegistry` (with `ActionRegistry.RegisteredAction`) | finds `[AgentAction]` methods, hashes their signatures, calls them with JSON arguments |
| `VetoableJson` (with `JsonEntity`, `JsonField`, `JsonAction`, `JsonArgument`, `JsonAgent`) | `vetoable.json` as an object; the registry's constructor takes it |
| `VetoableDefaults` (its namespace was `Microsoft.Extensions.DependencyInjection`) | reads service registrations only |
| `DefaultVetoableAuthorizer`, `VetoableAccessLists` | the default rights, from the `Vetoable:` lists of the configuration |
| `BuiltInActionNames` | two constants; gains `Contains(actionName)` |
| `VetoableHealth` | what the startup checks found, as sentences |
| `VetoableBackgroundOptions`, `Delivery` | four numbers, and "are there effect handlers without background delivery". `Delivery` is internal (§6): only the adapter and `Vetoable.AspNetCore` ask it |

Why moved and not put behind an interface: every adapter needs exactly these, and an interface would leave the one implementation in the EF Core package, where the next adapter would copy it or depend on EF Core. `IActionCatalog` (in `Vetoable.Abstractions`) stays the contract for code that only reads the list of actions; `ActionRegistry` implements it as before.

`VetoableDefaults` is plumbing between an adapter and `Vetoable.Mcp`, not something an app uses: it is in `Vetoable` and marked `[EditorBrowsable(Never)]`, so it does not show in completion (least of all in `Microsoft.Extensions.DependencyInjection`, which every app imports).

**What an adapter's registration owes `Vetoable.Mcp`.** `WithVetoableTools()` lists the tools at registration, before the container exists. It reads three registered *instances*: the `ActionRegistry` of the app's own actions (required; without it the call fails and says to register Vetoable first), the `AgentProfiles`, and `VetoableDefaults` when the adapter brings a default profile. An adapter that registers these three is served by `Vetoable.Mcp` unchanged.

**Internals that cross a package boundary.** Members did not change. Three kinds of `internal` members of `Vetoable.Core` are read from another package through `InternalsVisibleTo`: `VetoableJson.Merge`, `Flag` and `Money` (by the adapter, when it merges attributes with the file); the writing side of `VetoableHealth` (`Warn`, `Note`, `Advise`, `CanaryRan`, by the adapter) and its `ForPeople` (by `Vetoable.AspNetCore`, for the settings page); `DefaultVetoableAuthorizer.Lists` and `VetoableAccessLists.Of` (by `Vetoable.AspNetCore`, for the settings page). Another adapter will need the first two kinds: making them public is decided with that adapter. Until then §3 keeps the packages that share internals at one version.

### 3. What it costs

- `Vetoable.Core` now depends on `Microsoft.Extensions.DependencyInjection.Abstractions` (the registry creates the action's service with `ActivatorUtilities`; `VetoableDefaults` reads an `IServiceCollection`) and `Microsoft.Extensions.Configuration.Abstractions` (the default authorizer reads its lists), both 10.0.0, the lower bound of the framework packages we already publish. `Vetoable.Abstractions` still has none.
- **Sibling packages are pinned to one version.** In the packed `.nuspec` a Vetoable package depends on another Vetoable package at exactly its own version (`[0.1.0-preview.1]`, not "0.1.0-preview.1 or later"; `src/Directory.Build.targets`). The packages read each other's internals, so core 0.1.1 with adapter 0.1.0 in one app is not a mix we test or support. **What the pin catches, and what it does not.** Tried with two packed versions: at restore NuGet refuses two packages the project names that ask for different versions of a third (`NU1107`: `Vetoable.EntityFrameworkCore` 0.1.0 and `Vetoable.Mcp` 0.1.1 both bring `Vetoable.Core`; `Vetoable.AspNetCore` 0.1.0 and `Vetoable.Agent` 0.1.1) and a direct reference to a version lower than a package asks for (`NU1605`, a downgrade). A direct reference to a **higher** version is only a warning, because the nearest reference wins: an app that names `Vetoable.Core` 0.1.1 beside `Vetoable.AspNetCore` 0.1.0 gets `NU1608`, the restore succeeds, and the app runs the mix (the text of `NU1107` itself suggests that direct reference). The pin therefore narrows the mistake and does not rule it out; the rule for an app is in the README: reference one version of all Vetoable packages (an app that treats `NU1608` as an error gets it enforced). The cost: an app updates all Vetoable packages together, and a package built on Vetoable is rebuilt for every core version (it already is: the seam check).
- Code that names one of the moved types from a namespace outside `Vetoable.*` needs `using Vetoable;`. Code in a `Vetoable.*` namespace (the packages, their tests, a package built on the core) compiles unchanged. Nothing was published yet, so no type forward is left behind (a forward cannot follow a namespace change anyway).
- Code that asked "is this the adapter's assembly?" with `typeof(ActionRegistry).Assembly` was wrong after the move. There was one such place in the product: the settings page marks Vetoable's own actions (`vetoable.revert`, `vetoable.update_fields`) as `fixed`. It now asks `BuiltInActionNames.Contains(name)`, which no later move can break. `SettingsEndpointTests` fails without it.
- The tag `efcore` is on the packages that need the adapter only.
- Install instructions do not change: an app installs `Vetoable.EntityFrameworkCore` and `Vetoable.AspNetCore` as before.

### 4. What still needs the adapter, and why it was not forced

**`Vetoable.Agent`.** It holds an EF Core store of its own: `EfAgentConversationStore<TContext>`, the rows `AgentConversationRow` and `AgentChangeSetLink`, `AddVetoableAgent(this ModelBuilder)` and `AddVetoableAgentStore<TContext>()`, and it marks its tables with the adapter's `VetoableModelBuilderExtensions.InternalAnnotation`. They are in the namespace `Vetoable.Agent`, so moving them later changes an assembly, not a namespace. The loop, the tools, the chat and the in-memory store need no adapter. Making the package neutral means moving that store out (into the adapter, or into a small package of its own): a new package boundary and a change to how an app switches the store on. Not cheap, and not needed for the first preview.

**`Vetoable.AspNetCore`.** It references `Vetoable.Agent`, so it cannot be neutral before the agent is. Besides that, it uses these types of the adapter, all of which stay in `Vetoable.EntityFrameworkCore`:

- read by the settings page ([ADR 0030](0030-settings-in-one-place.md)): `VetoableSetup`, `SetupEntity`, `SetupField`, `SetupMark` (internal, read through `InternalsVisibleTo`) and `DatabaseDeclarations`. `DatabaseDeclarations` is partly about the database (declared triggers, the weak-guard switch) and internal since §6, like `RowScopes` and `VolatileColumns` below, so where it lives can change when the second adapter shows which part is common, and no app notices;
- built from EF Core's model or holding LINQ expressions over the app's entities: `RowScopes`, `RowScopeKind`, `StampedColumns`, `VolatileColumns`. These need interfaces in the core that the adapter implements (as `IRowScopeCheck` already is), and those belong to the design of the second adapter, when it is known what that adapter can answer.

**`Vetoable.Blazor`** references `Vetoable.AspNetCore` and nothing of the adapter itself.

### 5. The graph after this ADR

Sibling Vetoable dependencies are exact (`[version]`).

```
Vetoable.Abstractions        (no dependency)
Vetoable.Core                -> Abstractions, Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Configuration.Abstractions
Vetoable.Mcp                 -> Core, ModelContextProtocol
Vetoable.EntityFrameworkCore -> Core, Microsoft.EntityFrameworkCore.Relational, DI and Hosting abstractions
Vetoable.Agent               -> Mcp, EntityFrameworkCore, Microsoft.Extensions.AI.Abstractions
Vetoable.AspNetCore          -> Mcp, Agent, EntityFrameworkCore, ModelContextProtocol.AspNetCore
Vetoable.Blazor              -> AspNetCore
Vetoable.Cli                 (a tool; no dependency)
```

### 6. The public surface before the first publication

After 0.1.0-preview.1 a public name cannot change without breaking an app, and making a type public later breaks nobody. So before the first publication every public type of the seven libraries was read once against one question: does a host app, the author of an adapter or a store, a documented extension point ([extending](../extending.md), [ADR 0026](0026-free-core-and-pro.md)) or a package built on the core need to name it?

**No, and it is plumbing: internal.**

- `Vetoable.Core` (namespace `Vetoable`, which an app imports, so a short name there can clash with the app's own type): `Delivery`, `RaceRetry`, `TransientFailures`, `TrialRule`, `CanonicalText`, `ApprovalEvidence`, `AuditPayload`, `StatusReasons`, and the review record's reader (`ReviewRecord`, `ReviewRecordQuery`, `ReviewRow`, `ReviewRejection`; the record is read over HTTP). The formats that `CanonicalText` and `AuditPayload` write stay specified in [ADR 0029](0029-evidence-formats-version-2.md) and pinned by its known-answer vectors; the C# helpers are not the contract. The write delay of `InMemoryChangeSetStore`, a hook for our own tests, left its public constructor.
- The adapter: its implementations of the core's contracts (`EfChangeSetStore`, `EfActionRunner`, `EfQuery`, `EfQuestionStore`, `EfCurrentValues`, `EfSensitiveValues`, `EfRowScopeCheck`, `RevertPlanner`, `DirectEditWatch`): an app gets them from `AddVetoable` and names the interfaces. What the builder's methods fill (`RowScopes`, `VolatileColumns`, `DatabaseDeclarations`, with `VetoableBuilder.RowScopes` and `.Database`): an app declares through the builder's methods. The startup and tool paths (`VetoableInit`, `VetoableUpgrade`, `VetoableDesignTime`; the CLI starts the app with an environment variable and names none of them). And `SemanticModelBuilder`, `ModelValidation`, `LogTables`, `DisplayFields`, `DirectEdits`, `RunPhase`, `VetoableValues`, `BuiltInActions<TContext>`, `RevertActions<TContext>`. The classes of the tables stay public, to be read: the README's Upgrading section says on what terms.
- `Vetoable.Agent`: `ToolResultCap`, `HistoryWindow`, `NoChatLimits`, and what only the HTTP endpoints use: `ChatProjection`, `QuestionGate`, `AgentRunSteps`, `ExplainAgent` with its request and result. The limits of questions are cost caps a host must be able to set, so they are public: `AgentChatOptions.Questions`, an `AgentQuestionLimits` ([reference](../reference/question-limits.md)); replacing a registration is not a way to set them.
- `Vetoable.AspNetCore`: the records and helpers that are only the shape of an HTTP answer or request and that no public method takes or returns (`Meta` and its parts, `Conversation`, `ChatTurn`, `AgentRun`, `AgentSees` and its parts, `AuditPage`, the `Question*`, `Record*`, `ReviewRecord*`, `Settings*` and `Stream*` records, `ProposeRequest` and the other request bodies, `PersonCard`, `ChangeSetList`, `PeopleNames`, `AuditNames`, `VetoableStaff`), and on the `*Endpoints` classes the helpers and tuning numbers the endpoints share among themselves (`SeesAsync`, `IsAdminAsync`, `IsOperatorAsync`, `IsFor`, `IsAuditorAsync`, `MayViewAsync`, `GapWait`, `StepPage`, `SummaryPage`, `ReasonsPerAction`, `MaySeeChecks`, `MaxListed`). The HTTP contract is the JSON and `openapi/vetoable.json`, as before. The card that `PeopleView` returns in process (`PersonChangeSet` and everything it holds) stays public.

**Needed, with a name that common libraries already use: renamed.** `SystemClock` is `VetoableSystemClock` (an adapter registers it as the default `IVetoableClock`).

**The words of the domain keep their short names.** `Decision`, `Principal`, `Diff`, `Question`, `Approval`, `AuditEntry`, `OutboxMessage` and the rest of [ADR 0022](0022-names-before-v0-1.md)'s vocabulary are what the product is about; an app that has a type of the same name gets `CS0104` and resolves it with one `using` alias (the README says how). **The rule from here on:** a new public type in the namespace `Vetoable` takes the `Vetoable` prefix when the bare noun is a common one.

**Everything else is unchanged**, the extension points and `VetoableSeam` first of all. Neither seam number is raised: no contract of ADR 0026 changed.

**Who reads whose internals.** One grant to a product assembly was added, on purpose: `Vetoable.Agent` → `Vetoable.AspNetCore` (the endpoints are the only reader of the types above). With the ones that existed (`Vetoable.Core` → the adapter, `Vetoable.Agent` and `Vetoable.AspNetCore`; the adapter → `Vetoable.AspNetCore`) and one added on 2026-12-20 (`Vetoable.Mcp` → `Vetoable.AspNetCore`: `UseTokenIdentity` tells `WithVetoableTools` what it needs registered, so the app is not asked for `AddHttpContextAccessor()`) that is the whole list between product assemblies; §3's one-version rule is what makes it safe. Test assemblies gained grants too (`Vetoable.Core` → `Vetoable.Matrix.Tests`; `Vetoable.Agent` → `Vetoable.Agent.Tests`, `Vetoable.AspNetCore.Tests`; the adapter → `Vetoable.Mcp.Tests`). The assemblies are not strong-named, so a grant is a statement of intent and not a lock: internal means "not API", not "secret".

**The surface is pinned.** `tests/PublicSurface/<package>.txt` lists, for each package, the assemblies it grants its internals to and every public type with its public and protected members: signatures with generic constraints and nullable annotations, constants with their values (a constant is copied into the code that reads it), and the attributes that are part of the contract (`[Obsolete]`, `[EditorBrowsable]`, `[Flags]`, `[Experimental]`, and the `AttributeUsage` of our own attributes). On CI the lists are never rewritten: the switch that updates them fails there. `PublicSurfaceTests` (in `Vetoable.Blazor.Tests`, the project that references all seven) compares the built assemblies with the lists and fails with the lines that differ, so a name becomes public, changes or goes away, and a grant is added, only together with its line in a list, in a pull request where a reviewer sees it.

## How it is kept

- `PublicSurfaceTests`: the public types and members of each library are the committed lists (§6).

- `NeutralPackagesTests` (in `Vetoable.Mcp.Tests`): every project under `src/` is on one of the two lists; no neutral project reaches the adapter or a package with `EntityFramework` in its id through its project references; nothing in the **restored closure** of a neutral project (`obj/project.assets.json`: what somebody else's package brings is there too) is such a package; the built assemblies of `Abstractions`, `Core` and `Mcp` reference none and have no public type in an adapter's namespace; `Agent` and `AspNetCore` name the adapter themselves; the moved types are in `Vetoable.Core`, namespace `Vetoable`.
- The pack job (`.github/scripts/check-package-contents.py`), on what is really published: every packed package is on one of the two lists; the `.nuspec` of a neutral one does not depend on `Vetoable.EntityFrameworkCore` or on a package with `EntityFramework` in its id, directly or through another Vetoable package of the same pack; every dependency on a Vetoable package is exactly the package's own version.

## Consequences

- An adapter for another data layer references `Vetoable.Core`, registers what §2 names, and can be used with `Vetoable.Mcp` without EF Core in the app.
- `Vetoable.Agent` and `Vetoable.AspNetCore` still bring EF Core. To move either off the adapter, start from §4; the test's second list is where the change is declared.
- The nightly mutation run measures `Vetoable.Core` and `Vetoable.EntityFrameworkCore` separately: the moved types now count in the core's score, and the tests of `VetoableJson`'s rules moved to `Vetoable.Core.Tests` with them.
