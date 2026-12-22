// @vetoable/react: each wrapper renders its tag, writes its props as attributes and turns the tag's events into
// callbacks - and does nothing else.
import { act, createElement, type ReactElement } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  VetoableAgentRun,
  VetoableAgentRuns,
  VetoableAgents,
  VetoableAudit,
  VetoableChange,
  VetoableChanges,
  VetoableChat,
  VetoableBell,
  VetoableInbox,
  VetoableRecordBadge,
  VetoableRecordHistory,
  VetoableRoot,
} from '../src/index.js';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root | null = null;
let box: HTMLElement | null = null;

async function render(el: ReactElement): Promise<HTMLElement> {
  box = document.createElement('div');
  document.body.append(box);
  root = createRoot(box);
  await act(async () => root!.render(el));
  return box;
}

afterEach(async () => {
  await act(async () => root?.unmount());
  root = null;
  box?.remove();
});

function fire(el: Element, name: string, detail: unknown, cancelable = false): CustomEvent {
  const e = new CustomEvent(name, { detail, bubbles: true, composed: true, cancelable });
  el.dispatchEvent(e);
  return e;
}

describe('@vetoable/react', () => {
  it.each([
    [VetoableInbox, {}, 'vetoable-inbox'],
    [VetoableChanges, { view: 'mine', status: 'Applied,Rejected', limit: 5, detail: 'none' }, 'vetoable-changes'],
    [VetoableChange, { changeId: 'c1', compact: true }, 'vetoable-change'],
    [VetoableRecordBadge, { entity: 'Order', recordKey: 10249 }, 'vetoable-record-badge'],
    [VetoableRecordHistory, { entity: 'Order', recordKey: 'a\\,b,c', limit: 3 }, 'vetoable-record-history'],
    [VetoableAudit, { changeSet: 'c1', limit: 50 }, 'vetoable-audit'],
    [VetoableAgentRuns, { mine: true, agent: 'agent:assistant', changeSet: 'c1' }, 'vetoable-agent-runs'],
    [VetoableAgentRun, { runId: 'chat:sam:1' }, 'vetoable-agent-run'],
    [VetoableAgents, { agent: '*', forWhom: 'priya' }, 'vetoable-agents'],
    [VetoableChat, { conversationId: 'c_1' }, 'vetoable-chat'],
    [VetoableBell, { href: '/admin/approvals' }, 'vetoable-bell'],
  ] as const)('%o renders its tag with its attributes', async (C, props, tag) => {
    const box = await render(createElement(C as never, { ...props, theme: 'dark', headingLevel: 3, baseUrl: '/api/v', className: 'mine', id: 'w' }));
    const el = box.querySelector(tag)!;
    expect(el, tag).not.toBeNull();
    expect(customElements.get(tag), `${tag} is registered by importing the package`).toBeDefined();
    expect([el.getAttribute('theme'), el.getAttribute('heading-level'), el.getAttribute('base-url'), el.getAttribute('class'), el.id]).toEqual(['dark', '3', '/api/v', 'mine', 'w']);
    const expected: Record<string, Record<string, string>> = {
      'vetoable-changes': { view: 'mine', status: 'Applied,Rejected', limit: '5', detail: 'none' },
      'vetoable-change': { 'change-id': 'c1', compact: '' },
      'vetoable-record-badge': { entity: 'Order', key: '10249' },
      'vetoable-record-history': { entity: 'Order', key: 'a\\,b,c', limit: '3' },
      'vetoable-audit': { 'change-set': 'c1', limit: '50' },
      'vetoable-agent-runs': { mine: '', agent: 'agent:assistant', 'change-set': 'c1' },
      'vetoable-agent-run': { 'run-id': 'chat:sam:1' },
      'vetoable-agents': { agent: '*', for: 'priya' },
      'vetoable-chat': { 'conversation-id': 'c_1' },
    };
    for (const [attr, value] of Object.entries(expected[tag] ?? {})) expect(el.getAttribute(attr), `${tag} ${attr}`).toBe(value);
  });

  it('false and absent props write no attribute', async () => {
    const box = await render(createElement(VetoableChange, { changeId: 'c1', compact: false }));
    const el = box.querySelector('vetoable-change')!;
    expect(el.hasAttribute('compact')).toBe(false);
    expect(el.hasAttribute('theme')).toBe(false);
  });

  it('events become callbacks with their detail and the event (a cancelable one can be prevented)', async () => {
    const onDecided = vi.fn();
    const onError = vi.fn();
    const onOpenRun = vi.fn();
    const box = await render(createElement(VetoableChange, { changeId: 'c1', onDecided, onError, onOpenRun }));
    const el = box.querySelector('vetoable-change')!;
    fire(el, 'vetoable-decided', { changeId: 'c1', action: 'approve', status: 'approved', version: 2 });
    fire(el, 'vetoable-error', { code: 'forbidden', status: 403, traceId: 't' });
    expect(onDecided).toHaveBeenCalledWith({ changeId: 'c1', action: 'approve', status: 'approved', version: 2 }, expect.any(CustomEvent));
    expect(onError).toHaveBeenCalledWith({ code: 'forbidden', status: 403, traceId: 't' }, expect.any(CustomEvent));
    const prevented = vi.fn((_d: unknown, e: CustomEvent) => e.preventDefault());
    const open = await render(createElement(VetoableInbox, { onOpen: prevented }));
    const e = fire(open.querySelector('vetoable-inbox')!, 'vetoable-open', { changeId: 'c9' }, true);
    expect(prevented).toHaveBeenCalledWith({ changeId: 'c9' }, e);
    expect(e.defaultPrevented).toBe(true);
    expect(onOpenRun).not.toHaveBeenCalled();
  });

  it('the latest callback is used, props update the attributes, and unmounting stops the callbacks', async () => {
    const first = vi.fn();
    const second = vi.fn();
    const box = await render(createElement(VetoableChat, { conversationId: 'a', onConversation: first }));
    await act(async () => root!.render(createElement(VetoableChat, { conversationId: 'b', onConversation: second })));
    const el = box.querySelector('vetoable-chat')!;
    expect(el.getAttribute('conversation-id')).toBe('b');
    fire(el, 'vetoable-conversation', { conversationId: 'b' });
    expect(first).not.toHaveBeenCalled();
    expect(second).toHaveBeenCalledTimes(1);
    await act(async () => root!.unmount());
    fire(el, 'vetoable-conversation', { conversationId: 'c' });
    expect(second).toHaveBeenCalledTimes(1);
    root = null;
  });

  it('the chat forwards every event it has, including those of its cards', async () => {
    const calls: string[] = [];
    const on = (name: string) => (d: unknown) => calls.push(`${name} ${JSON.stringify(d)}`);
    const box = await render(
      createElement(VetoableChat, {
        onMessageSent: on('sent'),
        onOpen: on('open'),
        onDecided: on('decided'),
      }),
    );
    const el = box.querySelector('vetoable-chat')!;
    fire(el, 'vetoable-message-sent', { conversationId: 'c', clientMessageId: 'k' });
    fire(el, 'vetoable-open', { changeId: 'x' });
    fire(el, 'vetoable-decided', { changeId: 'x', action: 'reject', status: 'rejected', version: 3 });
    expect(calls.map((c) => c.split(' ')[0])).toEqual(['sent', 'open', 'decided']);
  });

  it('end to end: the window under React loads its change, and a person’s click decides it (onDecided)', async () => {
    const { VetoableClient } = await import('@vetoable/client');
    const { fakeServer, wireChange, ID } = await import('../../client/test/fixtures.js');
    const { userEvent } = await import('vitest/browser');
    const server = fakeServer([wireChange()]);
    const client = new VetoableClient({ fetch: server.fetch });
    const onDecided = vi.fn();
    const box = await render(createElement(VetoableRoot, { client }, createElement(VetoableChange, { changeId: ID, onDecided })));
    const card = box.querySelector('vetoable-change')!;
    await vi.waitFor(() => expect(card.shadowRoot?.querySelector('[data-action=approve]')).toBeTruthy());
    expect(card.shadowRoot!.querySelector('[part=title]')!.textContent?.trim()).toBe('Refund $49.90 · Order 10249');
    await userEvent.click(card.shadowRoot!.querySelector('[data-action=approve]')!);
    await vi.waitFor(() => expect(onDecided).toHaveBeenCalledWith(expect.objectContaining({ changeId: ID, action: 'approve', status: 'approved' }), expect.any(CustomEvent)));
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(1);
  });

  it('a record badge gets its key (React keeps `key` for itself; the wrapper writes it)', async () => {
    const box = await render(createElement(VetoableRecordBadge, { entity: 'Order', recordKey: 10249 }));
    await act(async () => root!.render(createElement(VetoableRecordBadge, { entity: 'Order', recordKey: 10250 })));
    expect(box.querySelector('vetoable-record-badge')!.getAttribute('key')).toBe('10250');
  });

  it('<VetoableRoot> passes a base URL and a client made by the app, as a property (never in the DOM)', async () => {
    const { VetoableClient } = await import('@vetoable/client');
    const { fakeServer } = await import('../../client/test/fixtures.js');
    const client = new VetoableClient({ baseUrl: '/other', fetch: fakeServer([]).fetch });
    const box = await render(createElement(VetoableRoot, { baseUrl: '/other', client }, createElement(VetoableInbox, { detail: 'none' })));
    const rootEl = box.querySelector('vetoable-root') as HTMLElement & { client?: unknown };
    expect(rootEl.getAttribute('base-url')).toBe('/other');
    expect(rootEl.client).toBe(client);
    expect(rootEl.outerHTML).not.toContain('client');
    expect(rootEl.querySelector('vetoable-inbox')).not.toBeNull();
  });
});
