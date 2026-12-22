// @vetoable/react: Vetoable's windows for React (docs/reference/windows.md). Importing it registers the tags
// (@vetoable/elements). Each component is its tag: props are its attributes, on* props are its events.
import '@vetoable/elements';
import { Fragment, createElement, useLayoutEffect, useRef, useState, type ReactElement, type ReactNode } from 'react';
import { wrap, type CommonProps, type Handler } from './wrap.js';

export type { CommonProps, ErrorDetail, Handler } from './wrap.js';

/** vetoable-open: a change to open (the badge adds the record). Cancelable: preventDefault() to navigate instead. */
export interface OpenDetail {
  changeId: string | null;
  entity?: string;
  key?: string;
}
export interface OpenRunDetail {
  runId: string;
}
export interface DecidedDetail {
  changeId: string;
  action: 'approve' | 'reject' | 'withdraw' | 'apply' | 'revert';
  status: string;
  version: number;
  /** On take back: the new change that takes this one back. */
  newChangeId?: string;
}
export interface ConversationDetail {
  conversationId: string;
}
export interface MessageSentDetail {
  conversationId: string;
  clientMessageId: string;
}

type ListProps = CommonProps & {
  /** Comma-separated server statuses (not with waiting-for-me). */
  status?: string;
  limit?: number;
  /** inline: the chosen change opens next to the list; none: only onOpen. */
  detail?: 'inline' | 'none';
  selected?: string;
  onOpen?: Handler<OpenDetail>;
};
const LIST_ATTRS = { view: 'view', status: 'status', limit: 'limit', detail: 'detail', selected: 'selected' };

export const VetoableChanges = wrap<ListProps & { view?: 'all' | 'waiting-for-me' | 'mine' }>('vetoable-changes', LIST_ATTRS, { onOpen: 'vetoable-open' });
export const VetoableInbox = wrap<ListProps>('vetoable-inbox', LIST_ATTRS, { onOpen: 'vetoable-open' });

export const VetoableChange = wrap<
  CommonProps & { changeId: string; compact?: boolean; onDecided?: Handler<DecidedDetail>; onOpenRun?: Handler<OpenRunDetail> }
>('vetoable-change', { changeId: 'change-id', compact: 'compact' }, { onDecided: 'vetoable-decided', onOpenRun: 'vetoable-open-run' });

/** <vetoable-bell href>: what waits for this person, for a header (ADR 0016 §21). */
export const VetoableBell = wrap<CommonProps & { href?: string; onOpen?: Handler<OpenDetail> }>('vetoable-bell', { href: 'href' }, { onOpen: 'vetoable-open' });

export const VetoableRecordBadge = wrap<CommonProps & { entity: string; recordKey: string | number; onOpen?: Handler<OpenDetail> }>(
  'vetoable-record-badge',
  { entity: 'entity', recordKey: 'key' },
  { onOpen: 'vetoable-open' },
);

export const VetoableRecordHistory = wrap<CommonProps & { entity: string; recordKey: string | number; limit?: number; onOpen?: Handler<OpenDetail> }>(
  'vetoable-record-history',
  { entity: 'entity', recordKey: 'key', limit: 'limit' },
  { onOpen: 'vetoable-open' },
);

export const VetoableAudit = wrap<CommonProps & { changeSet?: string; limit?: number; onOpen?: Handler<OpenDetail> }>(
  'vetoable-audit',
  { changeSet: 'change-set', limit: 'limit' },
  { onOpen: 'vetoable-open' },
);

export const VetoableAgentRuns = wrap<
  CommonProps & {
    mine?: boolean;
    agent?: string;
    changeSet?: string;
    limit?: number;
    detail?: 'inline' | 'none';
    selected?: string;
    onOpenRun?: Handler<OpenRunDetail>;
    onOpen?: Handler<OpenDetail>;
  }
>(
  'vetoable-agent-runs',
  { mine: 'mine', agent: 'agent', changeSet: 'change-set', limit: 'limit', detail: 'detail', selected: 'selected' },
  { onOpenRun: 'vetoable-open-run', onOpen: 'vetoable-open' },
);

export const VetoableAgentRun = wrap<CommonProps & { runId: string; onOpen?: Handler<OpenDetail> }>('vetoable-agent-run', { runId: 'run-id' }, { onOpen: 'vetoable-open' });

export const VetoableAgents = wrap<CommonProps & { agent?: string; forWhom?: string }>('vetoable-agents', { agent: 'agent', forWhom: 'for' }, {});

export const VetoableChat = wrap<
  CommonProps & {
    conversationId?: string;
    onConversation?: Handler<ConversationDetail>;
    onMessageSent?: Handler<MessageSentDetail>;
    onOpen?: Handler<OpenDetail>;
    onDecided?: Handler<DecidedDetail>;
  }
>(
  'vetoable-chat',
  { conversationId: 'conversation-id' },
  {
    onConversation: 'vetoable-conversation',
    onMessageSent: 'vetoable-message-sent',
    onOpen: 'vetoable-open',
    onDecided: 'vetoable-decided',
  },
);

/** The client the windows inside use (token sign-in): a VetoableClient from @vetoable/client, set as a property. */
export interface ClientLike {
  readonly baseUrl: string;
}

const clientIds = new WeakMap<object, number>();
let nextClientId = 1;
const idOf = (client: ClientLike | undefined) => {
  if (!client) return 0;
  let id = clientIds.get(client);
  if (!id) clientIds.set(client, (id = nextClientId++));
  return id;
};

/**
 * <vetoable-root>: one configuration for the windows inside it - a base URL, or a client made by the app (token sign-in).
 * The windows inside take their client when they connect, so they render only once the client is set, and connect again
 * (a remount) when the app gives a different client.
 */
export function VetoableRoot(props: { baseUrl?: string; client?: ClientLike; children?: ReactNode }): ReactElement {
  const ref = useRef<HTMLElement & { client?: ClientLike | null }>(null);
  const [bound, setBound] = useState(0);
  const wanted = idOf(props.client);
  useLayoutEffect(() => {
    if (ref.current) ref.current.client = props.client ?? null;
    setBound(wanted);
  }, [props.client, wanted]);
  const ready = bound === wanted;
  return createElement(
    'vetoable-root',
    { ref, ...(props.baseUrl ? { 'base-url': props.baseUrl } : {}) },
    ready ? createElement(Fragment, { key: wanted }, props.children) : null,
  );
}
