# @vetoable/elements

Vetoable's embeddable windows as custom elements (Lit): `<vetoable-inbox>`, `<vetoable-change>`, `<vetoable-bell>`,
`<vetoable-assistant>`, `<vetoable-audit>` and more. One module, no framework needed.

```html
<script type="module" src="/node_modules/@vetoable/elements/dist/vetoable-elements.js"></script>
<vetoable-bell href="/vetoable"></vetoable-bell>
```

In a .NET app the `Vetoable.AspNetCore` package already serves this same bundle (`VetoableUi.ScriptTag()`), so you only need
this npm package to bundle the windows yourself. For React there is `@vetoable/react`.

Vetoable is change control for AI agents in .NET apps. Docs and source: https://github.com/vetoable/vetoable

MIT license.
