# @vetoable/client

The data client behind Vetoable's windows: typed requests to the `/vetoable/*` API of your app, one shared event stream,
a cache by id and version, and the guard that keeps a click from being sent twice.

```bash
npm install @vetoable/client@preview
```

Vetoable is in preview: the version is `0.1.0-preview.1`, published under the `preview` tag.

```ts
import { getClient } from '@vetoable/client';

const vetoable = getClient('/vetoable'); // one shared client per base URL
```

Most people never use this package directly: `<vetoable-inbox>` and the other windows from `@vetoable/elements` are built on it.
The API it talks to is served by the `Vetoable.AspNetCore` NuGet package.

Vetoable is change control for AI agents in .NET apps: a dry run through your own business code, a business diff,
approvals bound to that diff, audit and undo. Docs and source: https://github.com/vetoable/vetoable

MIT license.
