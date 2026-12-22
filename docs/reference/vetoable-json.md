# vetoable.json reference

`vetoable.json` tells Vetoable what it cannot read from your code: what your data means, what agents may see, which of your
methods agents may propose, and who each agent is allowed to be. It is optional. Without it, Vetoable works from your EF Core
model and attributes alone.

- **Machine-readable spec:** [`schema/vetoable.schema.json`](../../schema/vetoable.schema.json). Add
  `"$schema": "https://vetoable.dev/schema/vetoable.schema.json"` at the top and Visual Studio, Rider and VS Code complete
  property names and underline mistakes as you type. A test keeps the schema and the parser identical.
- **Where it is read from:** the app's folder (`AppContext.BaseDirectory`) first, then the working directory. Startup logs which
  file it used, or that there is none. Mark it `CopyToOutputDirectory` in your project, or name the file in code with
  `AddVetoable<T>(v => v.UseJsonFile(path))`.
- **Suggestions are a separate file:** `vetoable init` writes `vetoable.suggested.json` next to it: the whole file as it would
  be with its suggestions kept. Vetoable never reads that file. Nothing in it is on until you copy it into `vetoable.json` (or
  rename the file, when you have no `vetoable.json` yet).
- **Strict:** comments (`//`) and trailing commas are allowed; an unknown property is an error. A misspelled rule must never be
  silently ignored, so startup stops and names the file, the line, the key and the key you probably meant:
  `vetoable.json, line 14: "readOnyl" under "entities.Invoice" is not a key Vetoable knows. Did you mean "readOnly"? A misspelled key is an error, so that a rule is never ignored silently.`
- **One place per fact:** everything here can also be said with attributes (`[Describe]`, `[Sensitive]`, `[AgentReadOnly]`,
  `[AgentAction]`, `[RequiresApproval]`). Saying the same thing in both places is fine; saying it differently stops startup with
  both values named.

## Top level

| Property | Type | Meaning |
|---|---|---|
| `$schema` | string | For your editor. Vetoable ignores it. |
| `entities` | object | Your entity types by class name. See [entities](#entities). |
| `actions` | object | Methods agents may propose, by action name. See [actions](#actions). |
| `agents` | object | Agent profiles by agent id. See [agents](#agents). |
| `httpRead` | string[] | Hosts an action may read from over HTTP during a dry run. See [httpRead](#httpread). |

## entities

Keys are entity class names as in your `DbContext` (`"Customer"`, not the table name). An entity you do not list is still visible
to agents (as far as the user's rights and the agent's profile allow), with names only.

| Property | Type | Meaning |
|---|---|---|
| `description` | string | What it is, in plain words. Agents read it; approvers see it. |
| `hidden` | bool | Agents never see this entity: not in the model, not in queries. `false` shows an entity Vetoable hid by itself (see below). |
| `readOnly` | bool | Read-only for agents: they may read it, and an agent's suggestion that would create, change or delete one of its rows is refused, whatever action it runs: when it is made, and again when it is applied (the entity may have been declared read-only meanwhile). The same for a row of a link table with this entity at one end. A person's own suggestion is not affected. Same as `[AgentReadOnly]` on the class. See ADR 0033. |
| `displayField` | string | The string field that names a record for people (`"Name"`): cards say "Restock · Adventurer GPS Watch", not "Catalog item 99". Without it, the first string property named `DisplayName`, `Name` or `Title`; without one, label and key. |
| `eventType` | string | In an event-log or outbox table: the field that holds the event's type. A row a change inserts reads "Will notify: ProductPriceChanged" (eShop's `IntegrationEventLogEntry` and MassTransit's `OutboxMessage` are known without it). |
| `fields` | object | Properties by name, see below. |
| `source` | string | Written by `vetoable init` to say where a suggestion came from. Ignored. |

### fields

Keys are property names. For a field of an owned type or a single-level complex type, the key is its **path under the owner**:
`"ShipToAddress.Street"` under `"Order"` is `Order.ShipToAddress.Street`. An attribute on the property of the owned class
(`[Sensitive]` on `Address.Street`) covers every path that class is used under. A field of a collection of owned rows (`OwnsMany`) or of
a JSON column is not shown (writing one is refused). See ADR 0027.

| Property | Type | Meaning |
|---|---|---|
| `description` | string | What the value means. |
| `hidden` | bool | Agents never see this field. |
| `sensitive` | bool | Agents see that the field exists, but its value is always `***` in every result, and it cannot be used to filter or sort. The value never reaches the model. |
| `readOnly` | bool | Agents may read it and are told it is read-only; it can never be a direct edit, for agents and people. Unlike a read-only entity, an action of your app that writes the field is not stopped (these are the fields your app sets itself, `CreatedAt` and the like): to keep an agent away from it, keep that action out of the agent's profile. |
| `type` | `"money"` | An amount: approvers see it in its currency, not as a bare number. Same as `[Money]` on the property. |
| `currency` | ISO 4217 (`"USD"`) | The currency of a money field; without it, the app's (`VetoableOptions.Currency`). Same as `[Money(Currency = "USD")]`. |
| `directEdit` | bool | `vetoable.update_fields` may change this field, for agents and people. Same as `[DirectEdit]` on the property. Off by default: without any such field the action does not exist. See [direct edits](#direct-edits). |
| `volatile` | bool | A value new on every run on rows a change inserts (a Guid, a date, a transaction id): shown as "(set when applied)" and left out of the fingerprint, so the apply is not Stale. Only values that mean nothing to people: never a key, a foreign key or a column behind a navigation; in event-log and outbox tables a Guid, a date or a string named `...TransactionId`, elsewhere only a Guid. See ADR 0021. |
| `stamped` | `"time"`, `"person"`, `"token"` | The app or its framework writes this field on every save (`LastModified`, `LastModifiedBy`, `ConcurrencyStamp`, a constructor that takes `DateTime.Now`): approvers see "(set when applied)", it is left out of the fingerprint, and Vetoable checks that what is written is a time near the clock, a person of the change, or a token (only a property EF Core knows as a concurrency token). On updated rows and inserted rows. Same as `[Stamped(StampKind.Time)]` on the property. Never a key, a foreign key, money or a direct edit. `vetoable init` suggests the usual names. See ADR 0028. |
| `volatileJson` | string[] | In a JSON string field of an inserted row: the paths that are new on every run (`["$.Id", "$.CreationDate"]`); the rest of the payload stays fingerprinted. |
| `source` | string | Written by `vetoable init`. Ignored. |

Errors at startup: an entity or field name that does not exist in the model
(`vetoable.json names field 'Customer.Asignee', which the entity does not have.`); a `displayField` that is not a string
field of the entity; `directEdit` on a field that is hidden, read-only, a key or not shown.

**Hidden without asking.** The app's own event-log and outbox tables are hidden from agents: entity types from MassTransit,
DotNetCore.CAP, NServiceBus, Wolverine and eShop's `IntegrationEventLogEF`, and entities whose class or table name is exactly
`EventLog`, `EventLogEntry`, `IntegrationEventLog(Entry)`, `IntegrationEvent(s)`, `Outbox`, `OutboxMessage(s)`,
`OutboxState(s)`, `OutboxRecord(s)`, `OutboxEntry`, `Inbox`, `InboxState(s)`, `InboxMessage(s)`, `DomainEvent(s)`, or ends in
`_outgoing_envelopes` / `_incoming_envelopes`. Startup lists what it hid and why; `"hidden": false` shows one again. People
still see every row a change writes there.

**Values Vetoable cannot show.** A column of a type outside plain values - pgvector's `Vector`, `tsvector`, `inet`, `point`, a
spatial type - is left out of what agents see, and people see `(not shown: type Vector)` in a change. Startup logs one line per
such field. Nothing to configure; to show the value, map it to a simple type with a `ValueConverter`.

### Direct edits

`vetoable.update_fields` changes fields of one record without any of your methods. It skips your business rules and events: a
price changed this way sends no "price changed" message. So it edits only fields marked `directEdit`:

<!-- vetoable-json: direct-edits -->
```jsonc
"entities": {
  "CatalogItem": { "fields": { "RestockThreshold": { "directEdit": true }, "Price": { "directEdit": true, "type": "money" } } }
}
```

- Agents and people through the API are limited the same way; an agent profile still decides which agents may use it.
- A change that writes a money field gets the category `Money` (two approvals by default).
- If one of your actions refers to the same entity (`[RefersTo<CatalogItem>]`), startup notes that the field is edited both
  ways, and the log warns the first time such an action changes a direct-edit field. Neither blocks anything.
- It takes an optional `reason`, shown to approvers as the change's summary.
- A profile that lists `vetoable.update_fields` while no field is marked gets a startup warning: that agent has no field edit.

## actions

Keys are action names, the way approvers and the audit log see them: lowercase with dots, such as `"refunds.issue"`. Agents call
them as tools with dots replaced by underscores (`refunds_issue`).

| Property | Type | Meaning |
|---|---|---|
| `method` | string | A public method of your app: `"Namespace.Type.Method"`. Required unless the method already has `[AgentAction]`. |
| `description` | string | What it does, for agents and approvers. |
| `label` | string | The action in people's words, short (`"Refund"`): it starts the title approvers see ("Refund $86.40 · Order 10249"). Without it, the description. Same as `[AgentAction(Label = "Refund")]`. |
| `arguments` | object | Facts about the method's parameters, by name: `{ "amount": { "type": "money", "currency": "USD" } }`. A money argument is in the title. Same as `[Money]` on the parameter. |
| `requiresApproval` | int ≥ 1 | How many people must approve. The strictest of this, the approval policy and 1 applies. |
| `category` | `Ordinary` \| `Money` \| `DecisionAboutPerson` | `Money` and `DecisionAboutPerson` need two approvals by default. |
| `undo` | string | Another action that takes this one back, for effects the database cannot reverse (an email that was sent). |

### arguments

Keys are the names of the method's parameters.

| Property | Type | Meaning |
|---|---|---|
| `type` | `"money"` | The argument is an amount: it is in the title approvers see. Same as `[Money]` on the parameter. |
| `currency` | ISO 4217 (`"USD"`) | Its currency; without it, the app's. |

The method runs in **every dry run**, inside a transaction that is rolled back. So it must change data only through your
`DbContext` and send emails, webhooks and messages only through `IVetoableOutbox`; those go out once, after the change is applied.
Vetoable owns the transaction: a method that calls `Database.BeginTransaction()` itself is refused with that reason (analyzer
VET011 points at it). Open your own only when `Database.CurrentTransaction == null`, so the same code still works outside
Vetoable.

**The reason for people.** A parameter named `reason` (`string? reason = null`) is the change's summary on the approver's card
("Customer asked for it by phone"); without one, the first text argument. The agent, or the screen that proposes, fills it like
any argument.
Outgoing HTTP is blocked during a dry run (see `httpRead`). Its parameters become the tool's arguments; a `CancellationToken`
parameter is passed by Vetoable.

A person's data in an effect - a recipient, a name - goes in with `outbox.Field(customer, c => c.Email)`, never as the value:
`outbox.Enqueue("email", $"Tell {outbox.Field(customer, c => c.ContactName)}: ...", payload)`. The effect keeps a reference;
the handler gets the value at delivery, and an approver sees it only if they may read that field (a sensitive field: the ids
in `Vetoable:SensitiveReaders` or the policy `vetoable:sensitive`), else ***. A value copied into an effect is protected only
by a safety net that masks known sensitive values in what people read (ADR 0016 §14 lists what it misses). People never see
an effect's payload.

Errors at startup: the type or method does not exist, names more than one overload, or belongs to Vetoable or the framework;
`undo` names an action that does not exist; `arguments` names a parameter the method does not have; a `currency` on something
that is not money. A fact said both by an attribute and here must say the same, else startup stops: say it in one place.

## agents

Keys are agent ids as they appear in tokens and in the audit log (`"agent:assistant"`). A profile is the **most** an agent may do;
it always acts with the rights of the person it works for, never more.

| Property | Type | Meaning |
|---|---|---|
| `actions` | string[] | Actions it may propose. Built in: `vetoable.update_fields` (field edits, only if a field has `directEdit`). Taking a change back (`vetoable.revert`) is for people only: listing it here is accepted and changes nothing, an assistant is never offered it and a request to propose it is refused. |
| `entities` | string[] | Entities it may see. Leave it out to allow every entity the person may read. |
| `name` | string | Its name for people (`"Northwind Assistant"`): approvers read "Asked by Priya · via ✦ Northwind Assistant". Without it, a name made from the id (`"Assistant"`). |

If you declare **no** profile and use the default authorizer, every agent may propose every action except take back (`vetoable.revert`), for a signed-in
person. As soon as you declare **one** profile, an agent without a profile may do nothing.

## httpRead

Host names (no scheme, no path) an action may **read** from during a dry run, for example an exchange-rate service:
`"httpRead": ["rates.example.com"]`. Any other outgoing HTTP call during a dry run fails with an explanation. A write to another
system is never made from a dry run; plan it through `IVetoableOutbox`.

## Example: three processes in one company

<!-- vetoable-json: three-processes -->
```jsonc
{
  "$schema": "https://vetoable.dev/schema/vetoable.schema.json",
  "entities": {
    "Customer": {
      "description": "A company that buys from us",
      "fields": {
        "Email":       { "sensitive": true },
        "Phone":       { "sensitive": true },
        "CreditLimit": { "description": "How much the customer may owe us", "readOnly": true }
      }
    },
    "Order":   { "fields": { "Refunded": { "description": "Refunded so far, never more than Total" }, "Total": { "type": "money", "currency": "USD" } } },
    "Product": { "displayField": "Title", "fields": { "ReorderLevel": { "directEdit": true } } }, // what agent:purchasing may edit directly
    "Invoice": { "readOnly": true },
    "Payroll": { "hidden": true }
  },
  "actions": {
    // support: refunds
    "refunds.issue": {
      "method": "Shop.Billing.RefundService.IssueRefund",
      "description": "Refund a customer for an order (money leaves the company)",
      "label": "Refund",
      "arguments": { "amount": { "type": "money", "currency": "USD" } },
      "category": "Money"
    },
    // risk: credit limits
    "credit.raise": {
      "method": "Shop.Risk.CreditService.RaiseCreditLimit",
      "description": "Raise a customer's credit limit, at most double in one step",
      "requiresApproval": 2
    },
    // purchasing: prices
    "prices.change": {
      "method": "Shop.Catalog.PriceService.ChangePrice",
      "description": "Change the list price of a product"
    }
  },
  "agents": {
    "agent:support":    { "name": "Support assistant", "actions": ["refunds.issue"], "entities": ["Customer", "Order", "Refund"] },
    "agent:risk":       { "actions": ["credit.raise"],  "entities": ["Customer", "Invoice"] },
    "agent:purchasing": { "actions": ["prices.change", "vetoable.update_fields"], "entities": ["Product", "Supplier"] }
  },
  "httpRead": ["rates.example.com"]
}
```

The support agent cannot touch credit limits, even if a customer's message tricks it: `credit.raise` is not in its profile, and
`Invoice` is not among the entities it can see. `CreditLimit` is read-only, so no agent and no person can change it as a
direct edit; the one way to change it is `credit.raise`, your method with your rule, and two approvals.

CI starts an app with exactly this file (its entities, and the three methods where the file names them) and checks what this
page says about it; the tables above are compared with the schema, property by property.

## Preview: approval rules

Approval rules (who approves which change, how many, under which conditions) will be an `approvals` section. It is not in
v0.1 and not in the schema yet. In v0.1, how many approve is `requiresApproval` or `category` on the action (`Money` → two);
who approves is your app's answer ([Who can do what](../who-can-do-what.md)).

## Nothing leaves a run (ADR 0018)

While Vetoable makes a draft or applies a change, the action's code cannot reach the network. Every connection and every
name lookup, except opening its own database, is stopped before it happens, and the draft ends with an error:
"Refund tried to reach smtp.example.com during a change. Send it through the outbox (outbox.Enqueue), which delivers only
after approval." That covers `HttpClient`, `SmtpClient`, MailKit, gRPC, RabbitMQ, Service Bus, Redis, raw sockets, localhost
and sidecars. Reads an action needs over HTTP are declared with `httpRead`.

Not caught in v0.1: work the action hands off its own flow (a background queue, a hosted service,
`ExecutionContext.SuppressFlow`, `ThreadPool.UnsafeQueueUserWorkItem`, timers without context); native network libraries
(librdkafka in Confluent.Kafka); UDP without connect; named pipes; files; starting processes. Send outside only through the
outbox; analyzer VET010 points at the places that do not.

If it happens, the action's thread stays stopped until the application restarts, and locks it held are not released. After
4 such cases Vetoable refuses every draft until the application is restarted.

