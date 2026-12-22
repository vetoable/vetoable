import axe from 'axe-core';
import { expect, vi } from 'vitest';
import { VetoableClient } from '@vetoable/client';
import '../src/index.js';
import type { VetoableRoot } from '../src/base.js';
import { fakeServer, wireChange, type WireChange } from '../../client/test/fixtures.js';

export * from '../../client/test/fixtures.js';

/** Mounts `html` inside a <vetoable-root> whose client talks to a fake server of these changes. */
export async function mount<T extends HTMLElement>(markup: string, changes: WireChange[], opts: { width?: number; meta?: boolean; wrap?: (inner: typeof fetch) => typeof fetch } = {}) {
  const server = fakeServer(changes, { meta: opts.meta });
  const client = new VetoableClient({ fetch: opts.wrap ? opts.wrap(server.fetch) : server.fetch, pollMs: 3_600_000 });
  const root = document.createElement('vetoable-root') as VetoableRoot;
  root.client = client;
  const box = document.createElement('div');
  box.style.width = `${opts.width ?? 900}px`;
  box.innerHTML = markup;
  root.append(box);
  document.body.append(root);
  const el = box.firstElementChild as T;
  return { el, server, client, root, box };
}

/** The shadow root of an element, or of a nested one: q(el, 'vetoable-change', '.card'). */
export function shadow(el: Element): ShadowRoot {
  const s = el.shadowRoot;
  if (!s) throw new Error(`${el.localName} has no shadow root`);
  return s;
}

export function $(el: Element, selector: string): HTMLElement | null {
  return shadow(el).querySelector<HTMLElement>(selector);
}

export function $$(el: Element, selector: string): HTMLElement[] {
  return [...shadow(el).querySelectorAll<HTMLElement>(selector)];
}

/** What a person reads: the text, without the shortcut keys shown in buttons (kbd, decoration for keyboard users). */
export const text = (el: Element | null | undefined) => {
  if (!el) return '';
  const copy = el.cloneNode(true) as Element;
  for (const k of copy.querySelectorAll('kbd')) k.remove();
  return (copy.textContent ?? '').replace(/\s+/g, ' ').trim();
};

export async function until(fn: () => unknown, timeout = 2000) {
  await vi.waitFor(() => expect(fn()).toBeTruthy(), { timeout });
}

/** axe-core over the element (it follows shadow roots). Only violations that matter for WCAG 2.2 AA. */
export async function a11y(el: Element) {
  const r = await axe.run(el, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'] } });
  return r.violations.map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target.join(' ')).join(', ')})`);
}

/** A refund as the server is being extended to send it: labels, types, the action in words. */
export function typedRefund(over: Parameters<typeof wireChange>[0] = {}): WireChange {
  return wireChange({
    actionLabel: 'Refund',
    title: '', // no server title: the window composes its own (the server's wins when sent)
    reason: null,
    changes: [
      {
        entity: 'Refund',
        key: '+1',
        kind: 'Added',
        fields: [
          { field: 'Amount', before: null, after: '86.4', ref: null, type: 'money', currency: 'USD' } as never,
          { field: 'Reason', before: null, after: 'Napkins never arrived', ref: null, type: 'text' } as never,
        ],
      },
      {
        entity: 'Order',
        key: '10249',
        kind: 'Modified',
        fields: [
          { field: 'Refunded', label: 'Refunded so far', before: '0', after: '86.4', ref: null, type: 'money', currency: 'USD' } as never,
          { field: 'ShippedOn', label: 'Shipped on', before: '2026-11-02', after: '2026-11-02', ref: null, type: 'date' } as never,
        ],
      },
    ],
    ...over,
  });
}


/** All text a person can read in an element, through every shadow root. */
export function deepText(n: Node): string {
  let out = '';
  if (n instanceof Element && n.shadowRoot) out += deepText(n.shadowRoot);
  for (const c of n.childNodes) out += c.nodeType === Node.TEXT_NODE ? (c.textContent ?? '') : deepText(c);
  return out;
}
