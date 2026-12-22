// One factory for every wrapper: render the tag, props → attributes, the tag's events → callbacks. Nothing else - the
// windows do the work (design §3: React gets thin typed wrappers). Works on React 18 and 19: attributes are written by
// name, events are listened to through a ref (React 18 cannot bind custom events itself).
import { createElement, useEffect, useLayoutEffect, useRef, type ReactElement, type ReactNode } from 'react';

/** A callback for a window's event: its detail, and the event itself (call preventDefault() on a cancelable one). */
export type Handler<D> = (detail: D, event: CustomEvent<D>) => void;

/** Props every window takes. */
export interface CommonProps {
  /** light or dark; without it the page's color-scheme decides. */
  theme?: 'light' | 'dark';
  /** The level of the window's own heading (default 2). */
  headingLevel?: number;
  /** This window's API base URL, when not the page's (<VetoableRoot> or Vetoable.configure). */
  baseUrl?: string;
  className?: string;
  id?: string;
  onError?: Handler<ErrorDetail>;
}

export interface ErrorDetail {
  code: string;
  status?: number;
  traceId?: string | null;
}

type AttrValue = string | number | boolean | null | undefined;

/** true → present and empty, false/absent → no attribute, anything else → its text. */
const attrValue = (v: AttrValue): string | null => (v === undefined || v === null || v === false ? null : v === true ? '' : String(v));

const COMMON_ATTRS = { theme: 'theme', headingLevel: 'heading-level', baseUrl: 'base-url', id: 'id' } as const;
const COMMON_EVENTS = { onError: 'vetoable-error' } as const;

/** Builds a wrapper for `tag`: `attrs` maps props to attribute names, `events` maps on* props to event names. */
export function wrap<P extends CommonProps>(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  events: Readonly<Record<string, string>>,
): (props: P & { children?: ReactNode }) => ReactElement {
  const allAttrs: Record<string, string> = { ...COMMON_ATTRS, ...attrs };
  const allEvents: Record<string, string> = { ...COMMON_EVENTS, ...events };
  function Component(props: P & { children?: ReactNode }): ReactElement {
    const ref = useRef<HTMLElement>(null);
    // The latest callbacks, read at event time: a new callback each render does not re-subscribe.
    const latest = useRef(props);
    latest.current = props;
    useEffect(() => {
      const el = ref.current;
      if (!el) return;
      const off: (() => void)[] = [];
      for (const [prop, name] of Object.entries(allEvents)) {
        const listener = (e: Event) => {
          const handler = (latest.current as unknown as Record<string, unknown>)[prop];
          if (typeof handler === 'function') (handler as Handler<unknown>)((e as CustomEvent).detail, e as CustomEvent);
        };
        el.addEventListener(name, listener);
        off.push(() => el.removeEventListener(name, listener));
      }
      return () => off.forEach((f) => f());
    }, []);
    // Single-word attributes are written here, not as JSX props: React 19 would set them as properties instead, and `key`
    // is React's own and would never reach the element. A layout effect runs before the window's first render.
    useLayoutEffect(() => {
      const el = ref.current;
      if (!el) return;
      for (const [prop, attr] of Object.entries(allAttrs)) {
        if (attr.includes('-')) continue;
        const v = attrValue((props as unknown as Record<string, AttrValue>)[prop]);
        if (v === null) el.removeAttribute(attr);
        else if (el.getAttribute(attr) !== v) el.setAttribute(attr, v);
      }
    });
    // Attributes with a dash are attributes in React 18 and 19 alike, and are there when the window connects (the chat's
    // conversation, the audit's change, the base URL are read then).
    const domProps: Record<string, unknown> = { ref };
    for (const [prop, attr] of Object.entries(allAttrs)) {
      if (!attr.includes('-')) continue;
      const v = attrValue((props as unknown as Record<string, AttrValue>)[prop]);
      if (v !== null) domProps[attr] = v;
    }
    if (props.className) domProps.class = props.className;
    return createElement(tag, domProps, props.children);
  }
  Component.displayName = tag.replace(/(^|-)(\w)/g, (_, __, c: string) => c.toUpperCase());
  return Component;
}
