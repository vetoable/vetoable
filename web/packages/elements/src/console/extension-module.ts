// A package's module (ADR 0026 point 10): imported once, from this origin only, and it must define the custom element it names. The console's
// section and a card's extension slot share it, so a module is never loaded twice.
import type { MetaExtension } from '@vetoable/client';

const loads = new Map<string, Promise<boolean>>();

/** True when the module loaded and its element is defined; false (never throws) when the module is another site's, missing or wrong. */
export function loadExtensionModule(x: Pick<MetaExtension, 'script' | 'element'>): Promise<boolean> {
  const key = `${x.script}|${x.element}`;
  let load = loads.get(key);
  if (!load) {
    load = (async () => {
      try {
        const url = new URL(x.script, location.href);
        if (url.origin !== location.origin || !/^[a-z][a-z0-9]*(-[a-z0-9]+)+$/.test(x.element)) return false;
        await import(/* @vite-ignore */ url.href);
        return customElements.get(x.element) !== undefined;
      } catch {
        return false;
      }
    })();
    loads.set(key, load);
  }
  return load;
}
