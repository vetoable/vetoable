# @vetoable/react

Thin React components over Vetoable's windows. Each one renders its custom element, passes props as attributes and turns the
element's events into callbacks. No logic of its own.

```bash
npm install @vetoable/react@preview @vetoable/elements@preview
```

Vetoable is in preview: the version is `0.1.0-preview.1`, published under the `preview` tag.

```tsx
import { VetoableBell } from '@vetoable/react';

export const Header = () => <VetoableBell href="/vetoable" />;
```

Needs React 18 or later and `@vetoable/elements`.

Vetoable is change control for AI agents in .NET apps. Docs and source: https://github.com/vetoable/vetoable

MIT license.
