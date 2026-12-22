# Compatibility

What has been run, not what should work. Every row below was tried against a real application, on **18 December 2026** with Vetoable **0.1.0-compat.1** (built from `main`
at 741e066 plus the fixes of the first trial's pull request), or on **19 December 2026** with **0.1.0-compat.4** (the same plus
[ADR 0027](adr/0027-owned-types-and-shapes-we-cannot-show.md) and [ADR 0028](adr/0028-fields-the-app-stamps-on-every-save.md));
the row says which. A shape that is not in the table has not been tried.

| App shape | Tried with | Verdict |
|---|---|---|
| One project, one `DbContext` | `samples/QuickStart`, `samples/CleanShop`, the test suite (SQLite, PostgreSQL, SQL Server) | tried, works |
| Several projects (web host, Application, Infrastructure) | Clean Architecture template 11.0.0 | tried, works with a note: add `Vetoable.EntityFrameworkCore` to the project that registers the `DbContext`, `Vetoable.AspNetCore` to the host; `vetoable init --project <host>` follows project references |
| Clean Architecture with MediatR handlers (`IRequestHandler<,>`) | Clean Architecture template 11.0.0, `todo.update`, `todo.create`, `todo.detail` | tried, works with a note: declare the handler's `Handle` in `vetoable.json` (`"method": "Namespace.Handler.Handle"`); the one argument is the request, written as JSON (`{"request": {"id": 1, "done": true}}`) |
| Services over repositories and specifications (Ardalis.Specification) | eShopOnWeb (NimblePros fork) | tried, works with a note: the action is a small method that calls the entity's own rules and the repository |
| Mediator (source-generated) notifications raised inside `SaveChanges` | eShopOnWeb, Clean Architecture template | tried, works |
| Identity `DbContext` next to the app's own | eShopOnWeb (`AppIdentityDbContext`), Clean Architecture (one context inherits `IdentityDbContext`) | tried, works with a note: `AddVetoable<T>()` takes the one context the actions change; people and roles are read from the Identity tables through an `IVetoableUserDirectory` |
| Two `DbContext`s registered in two files and two environments | eShopOnWeb | tried, works with a note: `vetoable init` stops ("Several files register DbContexts") and says where to put the line by hand |
| Migrations (`Database.Migrate()`) | eShopOnWeb (SQL Server) | tried, works: Vetoable's tables are created in the `vetoable` schema, the app's migrations are not touched |
| `EnsureCreated` / `EnsureDeleted` at every start | Clean Architecture template (development) | tried, works with a note: the database, and with it the audit log, is deleted at every development start by the template's own initialiser |
| Cookie sign-in (ASP.NET Core Identity) | eShopOnWeb | tried, works: the console and the API use the app's cookie |
| Bearer-token API only (no cookie) | Clean Architecture template, `-cf None` | tried, works with a note: the API works with the token; the console page is opened by a browser, which cannot send one, so give the app the Identity cookie next to the token (a policy scheme that picks one per request) |
| `SaveChanges` interceptor that stamps time or user | Clean Architecture template (`AuditableEntityInterceptor`, stock, unchanged), 19 Dec | tried, works with a note: declare the stamped fields (`"stamped": "time"` / `"person"`; `vetoable init` suggests them); an approved change applies instead of ending Stale ([Limits](limits.md#interceptors-and-entities-that-stamp-time-or-user)) |
| An entity that takes `DateTime.Now` in its constructor | eShopOnWeb (`Order.OrderDate`), 19 Dec, EF Core 11, SQL Server | tried, works with a note: declare `OrderDate` as `"stamped": "time"`; no interceptor needed |
| Owned types (`OwnsOne`, in the owner's table or in a table of its own) | eShopOnWeb (`Order.ShipToAddress`, `OrderItem.ItemOrdered`), 19 Dec | tried, works: fields of their owner by path (`ShipToAddress.Street`); `[Sensitive]` masks them on the card and in every answer, take back of the order works ([Limits](limits.md#owned-types-and-shapes-vetoable-cannot-show)) |
| `OwnsMany`, owned JSON, complex collections | test models on three providers; Identity passkeys | tried: not shown, the app starts, an action that writes one is refused ([Limits](limits.md#owned-types-and-shapes-vetoable-cannot-show)) |
| Direct senders (HTTP, SMTP) in code the action reaches | eShopOnWeb, a probe sender | tried, works: refused with a plain message; a sender that only logs is not a network call and is not stopped |
| PostgreSQL | Clean Architecture template, Npgsql | tried, works |
| SQL Server | eShopOnWeb, `mcr.microsoft.com/mssql/server:2022-latest` | tried, works |
| SQLite | the test suite only | tried (tests), works |
| .NET 10 / EF Core 10 | Clean Architecture template 11.0.0 (net10.0) | tried, works |
| .NET 11 / EF Core 11 | eShopOnWeb (net11.0, EF Core 11.0.0) | tried, works with Vetoable 0.1.0-compat.1; versions before the fix of `GetTableColumnMappings` fail with `MissingMethodException` on the first change |
| EF Core in-memory provider | not tried | not tried |
| Blazor / React windows | not tried | not tried |
| MCP and the built-in assistant | not tried here (no model key); the HTTP API was driven directly | not tried |
| Blazor Web App (interactive server), ASP.NET Core Identity with passkeys on (the .NET 10 template's default, `SchemaVersion = Version3`), EF Core, SQLite, 19 Dec | HTTP API as signed-in users: suggest, approve, apply (the windows and the console were not opened again) | tried, works with `AddVetoable` alone: the app starts and says "IdentityUserPasskey<string>.Data (owned JSON): Vetoable cannot show changes to this shape ..."; add `.AddRoles<IdentityRole>()` to use roles as approvers, and find the person by the Identity key in the directory (`FindByIdAsync`) |
| `dotnet new webapi` with `AddIdentityApiEndpoints` (Identity schema version 3), SQLite, 19 Dec | starts with the one line `AddVetoable<T>()` | tried, works |
| ABP Framework 10.7 `app-nolayers` (MVC, EF Core, PostgreSQL, multi-tenancy), first tried 18 Dec on `741e066` plus two local patches, re-run on 21 December 2026 on the final code | HTTP API as ABP-permission-mapped users, ABP audit log alongside, soft delete, tenant | works with notes, re-run on 21 December 2026 on the final code: it works after the app declares `ConcurrencyStamp` and its audit columns as stamped ([Limits](limits.md#interceptors-and-entities-that-stamp-time-or-user)); needs `AddVetoable()` in `OnModelCreating`, a scoped DbContext and a unit-of-work bridge for ABP repositories; the passkey stop and take back of a soft delete are addressed by ADR 0027 and 0028; **one tenant per deployment** ([Limits](limits.md#tenants-and-frameworks)) |
